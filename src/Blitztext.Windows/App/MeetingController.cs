using System.Windows;
using Blitztext.Core.AI;
using Blitztext.Core.Meeting;
using Blitztext.Core.Text;
using Blitztext.Speech;
using Blitztext.Windows.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Blitztext.Windows.App;

/// <summary>
/// Meetings on this PC: records the microphone and, for online meetings, the PC sound; then
/// transcribes with Parakeet, tells the people apart, removes the echo of the speakers from the
/// microphone and, with a model server on this PC, writes summary, decisions and to-dos.
/// Meetings never go to a provider on the internet. Ported from the macOS app.
/// </summary>
public sealed partial class MeetingController : ObservableObject
{
    public abstract record MeetingPhase
    {
        public sealed record Idle : MeetingPhase;
        public sealed record Recording : MeetingPhase;
        public sealed record Processing(string Message) : MeetingPhase;
        public sealed record Showing(Guid Id) : MeetingPhase;
        public sealed record Failed(string Message, Guid? MeetingId) : MeetingPhase;

        public static readonly MeetingPhase IdlePhase = new Idle();
    }

    /// <summary>Longer recordings stop by themselves: the audio is held in memory until then.</summary>
    public static readonly TimeSpan MaximumLength = TimeSpan.FromHours(3);

    public const string PrivacyNote =
        "Aufnahme, Transkript und Auswertung bleiben auf diesem PC, verschlüsselt für dein Windows-Konto. Zusammengefasst wird nur mit einem Modell-Server auf diesem PC (z. B. Ollama), nie bei einem Anbieter im Internet. Sag den anderen, dass du aufnimmst.";

    public const string NoLocalModelNote =
        "Für die Zusammenfassung braucht Blitztext einen Modell-Server auf diesem PC (Einstellungen, Modelle: Eigene Adresse mit localhost, z. B. Ollama). Meetings gehen nie an einen Anbieter im Internet.";

    private readonly AppState _app;
    private readonly MeetingRecorder _recorder = new();
    private readonly SpeakerDiarizer _diarizer;
    private CancellationTokenSource? _processing;
    private CancellationTokenSource? _ticker;
    private Guid? _recordingId;
    private DateTimeOffset _recordingStarted;

    public MeetingStore Store { get; }

    [ObservableProperty] private MeetingPhase _phase = MeetingPhase.IdlePhase;
    [ObservableProperty] private bool _includeSystemAudio = true;
    [ObservableProperty] private string? _notice;
    /// <summary>Bumped every second while recording and on store changes, for the page.</summary>
    [ObservableProperty] private int _revision;

    public MeetingController(AppState app)
    {
        _app = app;
        Store = new MeetingStore(AppPaths.MeetingsDirectory, new DpapiProtector());
        Store.Changed += (_, _) => Revision++;
        _diarizer = new SpeakerDiarizer(app.Models);
        _recorder.Failed += message => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (!_recorder.IsRecording) return;
            Notice = "Die Aufnahme wurde unterbrochen (" + message + "). Ausgewertet wird, was bis dahin aufgenommen wurde.";
            Stop();
        });
    }

    public bool IsRecording => Phase is MeetingPhase.Recording;
    public bool IsProcessing => Phase is MeetingPhase.Processing;
    public TimeSpan Elapsed => _recorder.Elapsed;
    public float Level => _recorder.Level;
    public bool RecordsSystemAudio => _recorder.IncludesSystemAudio;

    partial void OnPhaseChanged(MeetingPhase value)
    {
        OnPropertyChanged(nameof(IsRecording));
        OnPropertyChanged(nameof(IsProcessing));
    }

    // MARK: Recording

    public void Start()
    {
        if (IsRecording || IsProcessing) return;
        if (!LocalModelCatalog.ParakeetModels.Any(_app.Models.IsInstalled))
        {
            Phase = new MeetingPhase.Failed("Meetings brauchen das Sprachmodell Parakeet Ultra oder Parakeet v3. Bitte in den Einstellungen unter Modelle laden.", null);
            return;
        }
        Notice = null;
        try
        {
            _recorder.Start(_app.Settings.MicrophoneDeviceId, IncludeSystemAudio);
        }
        catch (Exception ex)
        {
            Log.Error("Meeting recording could not start: " + ex);
            _recorder.Discard();
            Phase = new MeetingPhase.Failed("Die Aufnahme konnte nicht starten: " + ex.Message, null);
            return;
        }
        _recordingStarted = DateTimeOffset.Now;
        _recordingId = Guid.NewGuid();
        Phase = new MeetingPhase.Recording();
        // The speaker models download while the meeting runs, so the evaluation need not wait.
        _ = EnsureSpeakerModelsAsync(CancellationToken.None).ContinueWith(_ => { }, TaskScheduler.Default);
        StartTicker();
    }

    private void StartTicker()
    {
        _ticker?.Cancel();
        var cancel = new CancellationTokenSource();
        _ticker = cancel;
        _ = Tick(cancel.Token);
        async Task Tick(CancellationToken token)
        {
            while (!token.IsCancellationRequested && IsRecording)
            {
                try { await Task.Delay(1000, token); } catch (OperationCanceledException) { return; }
                Revision++;
                if (_recorder.Elapsed >= MaximumLength)
                {
                    Notice = "Nach drei Stunden endet die Aufnahme von selbst.";
                    Stop();
                }
            }
        }
    }

    public void Stop()
    {
        if (!IsRecording || _recordingId is not { } id) return;
        _ticker?.Cancel();
        var (microphone, system, seconds) = _recorder.Stop();
        _recordingId = null;
        var record = new MeetingRecord
        {
            Id = id,
            CreatedAt = _recordingStarted,
            Title = MeetingRecord.TitleFor(_recordingStarted),
            Duration = seconds,
            Status = MeetingStatus.Pending,
        };
        try
        {
            // Kept encrypted until the transcript is saved, so an interrupted evaluation can be retried.
            Store.SaveAudio(id, "mic", microphone);
            if (system is not null && HasSound(system)) Store.SaveAudio(id, "system", system);
            Store.Upsert(record);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            Log.Error("Meeting audio could not be saved: " + ex.Message);
            Notice = "Die Aufnahme ließ sich nicht sichern und wird nur jetzt ausgewertet.";
            _ = ProcessAsync(record, microphone, system is not null && HasSound(system) ? system : null);
            return;
        }
        Process(id);
    }

    public void Discard()
    {
        _ticker?.Cancel();
        _recorder.Discard();
        _recordingId = null;
        Phase = MeetingPhase.IdlePhase;
    }

    private static bool HasSound(float[] samples) => HallucinationFilter.LongestVoicedRun(samples) >= HallucinationFilter.MinimumVoicedSeconds;

    // MARK: Audio file

    public async void EvaluateFile(string path)
    {
        if (IsRecording || IsProcessing) return;
        Notice = null;
        Phase = new MeetingPhase.Processing("Wird umgewandelt ...");
        try
        {
            var clip = await Task.Run(() => AudioFileDecoder.Decode(path));
            var now = DateTimeOffset.Now;
            var record = new MeetingRecord
            {
                CreatedAt = now,
                Title = MeetingRecord.TitleForFile(path, now),
                Duration = clip.Duration,
                Status = MeetingStatus.Pending,
            };
            Store.SaveAudio(record.Id, "mic", clip.Samples);
            Store.Upsert(record);
            Process(record.Id);
        }
        catch (Exception ex)
        {
            Phase = new MeetingPhase.Failed("Die Datei ließ sich nicht lesen: " + ex.Message, null);
        }
    }

    // MARK: Evaluation

    /// <summary>Evaluates a stored meeting whose audio is still there, e.g. after a failure.</summary>
    public void Process(Guid id)
    {
        if (Store.Meeting(id) is not { } record) return;
        var microphone = Store.LoadAudio(id, "mic");
        if (microphone is null)
        {
            Phase = new MeetingPhase.Failed("Die Aufnahme dieses Meetings ist nicht mehr da.", id);
            return;
        }
        _ = ProcessAsync(record, microphone, Store.LoadAudio(id, "system"));
    }

    private async Task ProcessAsync(MeetingRecord record, float[] microphone, float[]? system)
    {
        _processing?.Cancel();
        var cancel = new CancellationTokenSource();
        _processing = cancel;
        var token = cancel.Token;
        var postProcessor = _app.PostProcessor;
        Phase = new MeetingPhase.Processing("Wird transkribiert ...");
        try
        {
            var words = await _app.Transcription.TranscribeWordsAsync(microphone, token);
            List<TimedWord>? systemWords = null;
            if (system is not null)
            {
                Phase = new MeetingPhase.Processing("Ton des PCs wird transkribiert ...");
                systemWords = await _app.Transcription.TranscribeWordsAsync(system, token);
                if (systemWords.Count == 0) systemWords = null;
            }

            Phase = new MeetingPhase.Processing("Stimmen werden erkannt ...");
            List<SpeakerTurn> turns;
            try
            {
                await EnsureSpeakerModelsAsync(token);
                turns = await _diarizer.TurnsAsync(systemWords is not null ? system! : microphone, token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Error("Speaker detection failed: " + ex.Message);
                Phase = new MeetingPhase.Failed(
                    "Die Stimmen ließen sich nicht erkennen. Beim ersten Meeting lädt Blitztext dafür zwei kleine Modelle (34 MB) und braucht Internet. (" + ex.Message + ")",
                    record.Id);
                return;
            }

            List<SpeakerAlignment.Paragraph> paragraphs;
            if (systemWords is not null)
            {
                // The microphone is "Ich", without what it heard from the speakers.
                var own = SpeakerAlignment.Paragraphs(EchoFilter.RemoveEcho(words, systemWords), [])
                    .Select(p => p with { Speaker = 0 }).ToList();
                var others = SpeakerAlignment.Paragraphs(systemWords, turns, own.Select(p => p.Start));
                paragraphs = others.Concat(own).OrderBy(p => p.Start).ToList();
            }
            else
            {
                paragraphs = SpeakerAlignment.Paragraphs(words, turns);
            }
            var transcribed = await Task.Run(() => paragraphs
                .Select(p => (p, Text: TranscriptionQualityService.CleanedTranscript(postProcessor.Process(p.Text))))
                .Where(x => x.Text.Length > 0)
                .Select(x => MeetingTurn.New(x.p.Speaker, x.p.Start, x.Text))
                .ToList(), token);
            if (transcribed.Count == 0)
            {
                Phase = new MeetingPhase.Failed("In der Aufnahme wurde keine Sprache erkannt.", record.Id);
                return;
            }
            record = record with { Turns = transcribed };

            record = await SummarizeAsync(record, token);
            record = record with { Status = MeetingStatus.Done };
            // The audio goes only once the transcript is safely on disk.
            if (Store.Upsert(record)) Store.DeleteAudio(record.Id);
            else Notice = "Das Meeting ließ sich nicht sichern. Die Aufnahme bleibt auf diesem PC erhalten.";
            Phase = new MeetingPhase.Showing(record.Id);
        }
        catch (OperationCanceledException)
        {
            Phase = MeetingPhase.IdlePhase;
        }
        catch (Exception ex)
        {
            Log.Error("Meeting evaluation failed: " + ex);
            Phase = new MeetingPhase.Failed(ex.Message, Store.Meeting(record.Id) is null ? null : record.Id);
        }
    }

    public void CancelProcessing()
    {
        _processing?.Cancel();
        Phase = MeetingPhase.IdlePhase;
    }

    private async Task EnsureSpeakerModelsAsync(CancellationToken token)
    {
        foreach (var model in LocalModelCatalog.SpeakerModels)
        {
            if (!_app.Models.IsInstalled(model)) await _app.Installer.InstallAsync(model, null, token);
        }
    }

    /// <summary>
    /// Only a model server on this PC (Ollama, LM Studio). Says which one wrote the summary, or
    /// why there is none.
    /// </summary>
    private async Task<MeetingRecord> SummarizeAsync(MeetingRecord record, CancellationToken token)
    {
        if (_app.Rewriter.ProviderOnThisPc is not { } config || !_app.ApiKeys.IsConfigured(config))
        {
            return record with { Summary = null, SummaryNote = NoLocalModelNote };
        }
        Phase = new MeetingPhase.Processing($"Wird zusammengefasst ({config.EffectiveModel}, lokal) ...");
        try
        {
            var summary = await MeetingSummarizer.SummarizeAsync(
                record.TranscriptText(OwnName),
                (instruction, text, ct) => _app.AiClient.CompleteAsync(instruction, text, config, ct),
                _app.UsesSwissSpelling,
                cancellationToken: token);
            return record with { Summary = summary, SummaryNote = $"Zusammengefasst mit {config.EffectiveModel} auf diesem PC." };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // An earlier summary stays.
            return record with { SummaryNote = $"{config.EffectiveModel} auf diesem PC konnte nicht zusammenfassen ({ex.Message})." };
        }
    }

    /// <summary>The first name of the Windows account, so a summary can assign the tasks the person at this PC took on.</summary>
    private static string? OwnName
    {
        get
        {
            var name = Environment.UserName.Split([' ', '.'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            return string.IsNullOrWhiteSpace(name) ? null : char.ToUpperInvariant(name[0]) + name[1..];
        }
    }

    public async void Resummarize(Guid id)
    {
        if (Store.Meeting(id) is not { } record || IsProcessing) return;
        var cancel = new CancellationTokenSource();
        _processing = cancel;
        var updated = await SummarizeAsync(record, cancel.Token);
        if (cancel.IsCancellationRequested) return;
        Store.Upsert(updated);
        Phase = new MeetingPhase.Showing(id);
    }

    // MARK: Results

    public void Show(Guid id)
    {
        if (IsRecording || IsProcessing) return;
        Notice = null;
        Phase = new MeetingPhase.Showing(id);
    }

    public void Close()
    {
        if (IsRecording || IsProcessing) return;
        Notice = null;
        Phase = MeetingPhase.IdlePhase;
    }

    public void RenameSpeaker(Guid id, int speaker, string name)
    {
        if (Store.Meeting(id) is not { } record) return;
        var names = new Dictionary<int, string>(record.SpeakerNames);
        if (string.IsNullOrWhiteSpace(name)) names.Remove(speaker);
        else names[speaker] = name.Trim();
        Store.Upsert(record with { SpeakerNames = names });
    }

    public void RenameMeeting(Guid id, string title)
    {
        if (Store.Meeting(id) is not { } record || string.IsNullOrWhiteSpace(title)) return;
        Store.Upsert(record with { Title = title.Trim() });
    }

    public const string ReassignedNote = "Die Zusammenfassung stammt von vor der Änderung der Personen.";

    public void Reassign(Guid id, Guid turnId, int speaker)
    {
        if (Store.Meeting(id)?.Reassigning(turnId, speaker) is not { } updated) return;
        if (updated.Summary is not null && updated.SummaryNote?.Contains(ReassignedNote) != true)
        {
            updated = updated with { SummaryNote = AIStepFailedException.AppendingSentence(updated.SummaryNote ?? "", ReassignedNote) };
        }
        Store.Upsert(updated);
    }

    public void Delete(Guid id)
    {
        Store.Delete(id);
        if (Phase is MeetingPhase.Showing { Id: var shown } && shown == id) Phase = MeetingPhase.IdlePhase;
        if (Phase is MeetingPhase.Failed { MeetingId: var failed } && failed == id) Phase = MeetingPhase.IdlePhase;
    }

    /// <summary>Gives the PC its microphone back, e.g. when Blitztext quits mid-meeting. The recording is lost.</summary>
    public void Shutdown()
    {
        _processing?.Cancel();
        _recorder.Discard();
        _diarizer.Dispose();
    }
}
