using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Blitztext.Core.History;

namespace Blitztext.Core.Meeting;

/// <summary>One part of a meeting transcript and the person who said it. Speaker 0 is the microphone in an online meeting.</summary>
public sealed record MeetingTurn(Guid Id, int Speaker, double Start, string Text)
{
    public static MeetingTurn New(int speaker, double start, string text) => new(Guid.NewGuid(), speaker, start, text);
}

public enum MeetingStatus
{
    /// <summary>Audio is kept until processing succeeds, so an interrupted meeting can be retried.</summary>
    Pending,
    Done,
}

public sealed record MeetingRecord
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;
    public string Title { get; init; } = "";
    public double Duration { get; init; }
    public MeetingStatus Status { get; init; } = MeetingStatus.Pending;
    public List<MeetingTurn> Turns { get; init; } = [];
    public Dictionary<int, string> SpeakerNames { get; init; } = [];
    public string? Summary { get; init; }
    /// <summary>Why the summary is missing, or which model wrote it.</summary>
    public string? SummaryNote { get; init; }
    public string? LiveNotes { get; init; }

    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    /// <summary>"Meeting am 17. Okt. 2026, 11:58".</summary>
    public static string TitleFor(DateTimeOffset date) => "Meeting am " + DateText(date);

    public static string DateText(DateTimeOffset date) =>
        date.ToString("d. MMM yyyy, HH:mm", German);

    /// <summary>"Interview Müller" for "Interview Müller.m4a"; the date title when the name is empty.</summary>
    public static string TitleForFile(string path, DateTimeOffset now)
    {
        var name = Path.GetFileNameWithoutExtension(path).Trim();
        return name.Length == 0 ? TitleFor(now) : name;
    }

    public string NameFor(int speaker)
    {
        var custom = SpeakerNames.TryGetValue(speaker, out var name) ? name.Trim() : "";
        if (custom.Length > 0) return custom;
        return speaker == 0 ? "Ich" : $"Person {speaker}";
    }

    [JsonIgnore]
    public IReadOnlyList<int> Speakers => Turns.Select(t => t.Speaker).Distinct().Order().ToList();

    /// <summary>The number for a person nobody was assigned to yet.</summary>
    [JsonIgnore]
    public int NextSpeaker => (Turns.Count == 0 ? 0 : Turns.Max(t => t.Speaker)) + 1;

    /// <summary>Gives one part to another person; names nobody speaks under any more go.</summary>
    public MeetingRecord? Reassigning(Guid turnId, int speaker)
    {
        var index = Turns.FindIndex(t => t.Id == turnId);
        if (index < 0 || Turns[index].Speaker == speaker) return null;
        var turns = Turns.ToList();
        turns[index] = turns[index] with { Speaker = speaker };
        var speaking = turns.Select(t => t.Speaker).ToHashSet();
        return this with { Turns = turns, SpeakerNames = SpeakerNames.Where(p => speaking.Contains(p.Key)).ToDictionary() };
    }

    /// <summary>"Name: text" per turn, for the summary and for copying.</summary>
    public string TranscriptText(string? ownName = null) =>
        string.Join("\n\n", Turns.Select(turn =>
        {
            var renamed = SpeakerNames.TryGetValue(turn.Speaker, out var custom) && custom.Trim().Length > 0;
            var name = turn.Speaker == 0 && !renamed ? ownName ?? NameFor(0) : NameFor(turn.Speaker);
            return $"{name}: {turn.Text}";
        }));

    [JsonIgnore]
    public string ShareText
    {
        get
        {
            var parts = new List<string> { Title };
            if (Summary is { } summary) parts.Add(summary);
            parts.Add("Transkript\n\n" + TranscriptText());
            return string.Join("\n\n", parts);
        }
    }

    [JsonIgnore]
    public string Overview => MeetingMarkdown.Overview(Duration, Speakers.Count);

    [JsonIgnore]
    public MeetingMarkdown.Document MarkdownDocument
    {
        get
        {
            var dated = Title == TitleFor(CreatedAt) ? Overview : DateText(CreatedAt) + " · " + Overview;
            return new MeetingMarkdown.Document(Title, dated, Summary, LiveNotes,
                Turns.Select(t => new MeetingMarkdown.Turn(t.Start, NameFor(t.Speaker), t.Text)).ToList());
        }
    }
}

/// <summary>
/// Meetings stay on this PC, in one file encrypted for the signed-in Windows user (DPAPI), like
/// the history. The recordings of meetings still being processed sit next to it, encrypted
/// too, and go once the transcript is saved.
/// </summary>
public sealed class MeetingStore(string directory, IDataProtector protector)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    private List<MeetingRecord>? _meetings;

    public event EventHandler? Changed;

    public string Directory => directory;
    private string FilePath => Path.Combine(directory, "meetings.dat");

    /// <summary>Newest first.</summary>
    public IReadOnlyList<MeetingRecord> Meetings => Load().OrderByDescending(m => m.CreatedAt).ToList();

    public MeetingRecord? Meeting(Guid id) => Load().FirstOrDefault(m => m.Id == id);

    public bool Upsert(MeetingRecord record)
    {
        var meetings = Load();
        var index = meetings.FindIndex(m => m.Id == record.Id);
        if (index >= 0) meetings[index] = record;
        else meetings.Add(record);
        var saved = Save(meetings);
        Changed?.Invoke(this, EventArgs.Empty);
        return saved;
    }

    public void Delete(Guid id)
    {
        var meetings = Load();
        meetings.RemoveAll(m => m.Id == id);
        Save(meetings);
        DeleteAudio(id);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        _meetings = [];
        try
        {
            if (System.IO.Directory.Exists(directory)) System.IO.Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // MARK: Audio of meetings still being processed

    private string AudioPath(Guid id, string track) => Path.Combine(directory, $"{id:N}-{track}.audio");

    /// <summary>Keeps a recording (16 kHz mono, stored as 16-bit) encrypted until the meeting is processed.</summary>
    public void SaveAudio(Guid id, string track, float[] samples)
    {
        System.IO.Directory.CreateDirectory(directory);
        var bytes = new byte[samples.Length * sizeof(short)];
        for (var index = 0; index < samples.Length; index++)
        {
            var value = (short)Math.Round(Math.Clamp(samples[index], -1f, 1f) * short.MaxValue);
            bytes[index * 2] = (byte)value;
            bytes[index * 2 + 1] = (byte)(value >> 8);
        }
        var path = AudioPath(id, track);
        File.WriteAllBytes(path + ".tmp", protector.Protect(bytes));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    public float[]? LoadAudio(Guid id, string track)
    {
        var path = AudioPath(id, track);
        if (!File.Exists(path)) return null;
        var bytes = protector.Unprotect(File.ReadAllBytes(path));
        if (bytes is null) return null;
        var samples = new float[bytes.Length / sizeof(short)];
        for (var index = 0; index < samples.Length; index++)
        {
            samples[index] = (short)(bytes[index * 2] | bytes[index * 2 + 1] << 8) / (float)short.MaxValue;
        }
        return samples;
    }

    public bool HasAudio(Guid id) => File.Exists(AudioPath(id, "mic")) || File.Exists(AudioPath(id, "system"));

    public void DeleteAudio(Guid id)
    {
        foreach (var track in new[] { "mic", "system" })
        {
            try { File.Delete(AudioPath(id, track)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private List<MeetingRecord> Load()
    {
        if (_meetings is not null) return _meetings;
        _meetings = [];
        try
        {
            if (File.Exists(FilePath) && protector.Unprotect(File.ReadAllBytes(FilePath)) is { } data)
            {
                _meetings = JsonSerializer.Deserialize<List<MeetingRecord>>(data, Options) ?? [];
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return _meetings;
    }

    private bool Save(List<MeetingRecord> meetings)
    {
        try
        {
            System.IO.Directory.CreateDirectory(directory);
            var data = protector.Protect(JsonSerializer.SerializeToUtf8Bytes(meetings, Options));
            File.WriteAllBytes(FilePath + ".tmp", data);
            File.Move(FilePath + ".tmp", FilePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
