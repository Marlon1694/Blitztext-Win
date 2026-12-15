using Blitztext.Core.Workflows;

namespace Blitztext.Core.History;

/// <summary>A recording whose transcription failed, kept for another try.</summary>
public sealed record UnfinishedRecording(string Id, DateTimeOffset CreatedAt, WorkflowType Workflow, double Seconds, string Reason);

/// <summary>
/// Keeps recordings whose transcription failed (a model that would not load, too little memory),
/// so the dictation is not lost and can be tried again. Only on this PC, encrypted for the
/// signed-in Windows user, and deleted after <see cref="Retention"/>, after a successful retry
/// or when the user deletes it. Ported from the macOS app's unfinished recordings.
/// </summary>
public sealed class UnfinishedRecordingStore(string directory, IDataProtector protector, Func<DateTimeOffset>? now = null)
{
    public static readonly TimeSpan Retention = TimeSpan.FromHours(24);
    /// <summary>Most recordings kept; the oldest goes first.</summary>
    public const int MaximumCount = 5;
    private const int SampleRate = 16_000;
    private const string Extension = ".rec";

    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.UtcNow);

    public event EventHandler? Changed;

    /// <summary>Newest first; expired and unreadable files are removed on the way.</summary>
    public IReadOnlyList<UnfinishedRecording> Recordings
    {
        get
        {
            Prune();
            var result = new List<UnfinishedRecording>();
            if (!Directory.Exists(directory)) return result;
            foreach (var file in Directory.EnumerateFiles(directory, "*" + Extension))
            {
                if (ReadHeader(file) is { } recording) result.Add(recording);
            }
            return result.OrderByDescending(r => r.CreatedAt).ToList();
        }
    }

    public UnfinishedRecording? Latest => Recordings.FirstOrDefault();

    public UnfinishedRecording Add(float[] samples, WorkflowType workflow, string reason)
    {
        Directory.CreateDirectory(directory);
        var recording = new UnfinishedRecording(Guid.NewGuid().ToString("N"), _now(), workflow, samples.Length / (double)SampleRate, reason);
        using (var buffer = new MemoryStream())
        {
            using (var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(1); // format
                writer.Write(recording.CreatedAt.ToUnixTimeMilliseconds());
                writer.Write(workflow.Key);
                writer.Write(reason);
                writer.Write(samples.Length);
                foreach (var sample in samples) writer.Write(sample);
            }
            var path = PathOf(recording.Id);
            var temporary = path + ".tmp";
            File.WriteAllBytes(temporary, protector.Protect(buffer.ToArray()));
            File.Move(temporary, path, overwrite: true);
        }
        foreach (var old in Recordings.Skip(MaximumCount)) Delete(old.Id, notify: false);
        Changed?.Invoke(this, EventArgs.Empty);
        return recording;
    }

    /// <summary>The audio of a kept recording; null when it expired or cannot be read.</summary>
    public float[]? Samples(string id)
    {
        var data = Read(PathOf(id));
        if (data is null) return null;
        using var reader = new BinaryReader(new MemoryStream(data));
        try
        {
            ReadFields(reader, id);
            var count = reader.ReadInt32();
            var samples = new float[count];
            for (var index = 0; index < count; index++) samples[index] = reader.ReadSingle();
            return samples;
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException)
        {
            return null;
        }
    }

    public void Delete(string id) => Delete(id, notify: true);

    public void Clear()
    {
        if (Directory.Exists(directory))
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*" + Extension)) TryDelete(file);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Removes recordings older than <see cref="Retention"/>.</summary>
    public void Prune()
    {
        if (!Directory.Exists(directory)) return;
        foreach (var file in Directory.EnumerateFiles(directory, "*" + Extension).ToList())
        {
            if (ReadHeader(file) is not { } recording || _now() - recording.CreatedAt > Retention) TryDelete(file);
        }
    }

    private void Delete(string id, bool notify)
    {
        TryDelete(PathOf(id));
        if (notify) Changed?.Invoke(this, EventArgs.Empty);
    }

    private string PathOf(string id) =>
        Path.Combine(directory, new string(id.Where(char.IsAsciiLetterOrDigit).ToArray()) + Extension);

    private byte[]? Read(string path)
    {
        try
        {
            return File.Exists(path) ? protector.Unprotect(File.ReadAllBytes(path)) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private UnfinishedRecording? ReadHeader(string path)
    {
        var data = Read(path);
        if (data is null) return null;
        try
        {
            using var reader = new BinaryReader(new MemoryStream(data));
            var recording = ReadFields(reader, Path.GetFileNameWithoutExtension(path));
            var count = reader.ReadInt32();
            return recording with { Seconds = count / (double)SampleRate };
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException or FormatException)
        {
            return null;
        }
    }

    private static UnfinishedRecording ReadFields(BinaryReader reader, string id)
    {
        if (reader.ReadInt32() != 1) throw new FormatException("Unknown recording format");
        var created = DateTimeOffset.FromUnixTimeMilliseconds(reader.ReadInt64());
        var workflow = WorkflowTypes.FromKey(reader.ReadString()) ?? WorkflowType.TapTalk;
        var reason = reader.ReadString();
        return new UnfinishedRecording(id, created, workflow, 0, reason);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
