using Blitztext.Core.AI;
using Blitztext.Core.History;
using Blitztext.Core.Text;
using Blitztext.Core.Workflows;
using Blitztext.Speech;
using Blitztext.Windows.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Blitztext.Windows.App;

/// <summary>What a dictation needs from the app, captured when it starts.</summary>
public sealed record DictationContext(
    string ModelId,
    Microphone Microphone,
    string MicrophoneId,
    TranscriptPostProcessor PostProcessor,
    LocalTranscriptionService Transcription,
    TextRewriter Rewriter,
    Func<WorkflowType, string, ModeInstruction?> Instruction,
    Func<string?> FieldContext,
    UnfinishedRecordingStore? UnfinishedRecordings = null);

/// <summary>What the AI step of a mode asks for. Built-in modes edit the transcript; own modes may write anything.</summary>
public sealed record ModeInstruction(string Text, RewritePurpose Purpose, string? StepMessage = null);

/// <summary>
/// One dictation in any mode: record, transcribe locally, clean up and, for the AI modes,
/// rewrite. The mode can change while recording (a further modifier, a website rule).
/// </summary>
public sealed partial class DictationWorkflow : ObservableObject
{
    public const string RecordingMessage = "Aufnahme läuft ...";
    public const string TranscribingMessage = "Wird transkribiert ...";
    public const string NothingRecognized = "Keine Aufnahme erkannt.";
    public const string MicrophoneLost = "Das Mikrofon wurde während der Aufnahme getrennt.";
    public const string MicrophoneLostWaiting = "Mikrofon getrennt. Taste loslassen, der Text bis hierhin wird eingefügt.";
    public const string EmptyAnswerReason = "Die KI hat keinen Text geliefert.";
    public const string KeptRecordingNotice = "Die Aufnahme bleibt 24 Stunden verschlüsselt auf diesem PC und kann erneut transkribiert werden.";
    public const string SilentMicrophone =
        "Das Mikrofon liefert keinen Ton. In Windows unter Einstellungen > Datenschutz und Sicherheit > Mikrofon den Zugriff für Desktop-Apps erlauben oder ein anderes Mikrofon wählen.";

    /// <summary>Recording goes on this long after the shortcut is released, so the last word is complete.</summary>
    public static readonly TimeSpan PostRoll = TimeSpan.FromMilliseconds(300);

    private readonly DictationContext _context;
    private readonly SynchronizationContext _ui;
    private MicrophoneRecording? _recording;
    private CancellationTokenSource? _processing;

    [ObservableProperty] private WorkflowType _type;
    [ObservableProperty] private WorkflowPhase _phase = WorkflowPhase.IdlePhase;

    /// <summary>The finished text, once per dictation.</summary>
    public event Action<string>? Output;
    /// <summary>The AI step failed; the word-for-word transcript is handed over instead of being lost.</summary>
    public event Action<string, AIStepFailedException>? TranscriptKept;
    /// <summary>The recording stopped (the shortcut was released); the field may have changed since the start.</summary>
    public event Action? RecordingStopped;
    public event Action<WorkflowPhase>? PhaseChanged;
    /// <summary>The microphone delivered its last audio, after the short tail behind the release.</summary>
    public event Action? CaptureEnded;

    public DictationWorkflow(WorkflowType type, DictationContext context)
    {
        _type = type;
        _context = context;
        _ui = SynchronizationContext.Current ?? new SynchronizationContext();
    }

    /// <summary>Press number of the shortcut that started this dictation; 0 when started by click.</summary>
    public long StartedByPress { get; init; }

    /// <summary>
    /// The shortcut is held for this dictation and its release ends it. Then a lost microphone does not
    /// end the dictation at once: pasting with the keys still down could turn into Win+Strg+V.
    /// </summary>
    public bool EndsOnRelease { get; init; }

    /// <summary>True once the mode was chosen explicitly (another modifier), so rules no longer apply.</summary>
    public bool ModeIsExplicit { get; private set; }

    public bool IsRecording => _recording?.IsRecording ?? false;
    public float AudioLevel => _recording?.AudioLevel ?? 0;

    partial void OnPhaseChanged(WorkflowPhase value) => PhaseChanged?.Invoke(value);

    /// <param name="requestedAt">When the shortcut was pressed, to measure how fast the microphone answers.</param>
    public void Start(long requestedAt)
    {
        // The recording first: the phase change asks IsRecording for the tray status.
        _recording = _context.Microphone.Start(_context.MicrophoneId, requestedAt, error => _ui.Post(_ => OnMicrophoneEnded(error), null));
        Phase = new WorkflowPhase.Running(RecordingMessage);
    }

    private void OnMicrophoneEnded(string? error)
    {
        // After the release the result covers it.
        if (Phase is not WorkflowPhase.Running { Message: RecordingMessage }) return;
        if (error is not null)
        {
            Phase = new WorkflowPhase.Error(error);
        }
        else if (IsRecording)
        {
            // The microphone went away mid-dictation: the audio so far is kept. The sound comes back now;
            // the text follows at the release, or right away when no key is held.
            CaptureEnded?.Invoke();
            if (EndsOnRelease) Phase = new WorkflowPhase.Running(MicrophoneLostWaiting);
            else Stop();
        }
    }

    /// <summary>Changes the mode while the dictation has not reached its AI step.</summary>
    public void Retarget(WorkflowType type, bool explicitChoice)
    {
        if (!Phase.IsActive || Phase is WorkflowPhase.Done or WorkflowPhase.Error) return;
        if (!explicitChoice && ModeIsExplicit) return;
        ModeIsExplicit |= explicitChoice;
        if (Type == type) return;
        Type = type;
        // Lets the tray icon and the pill show the new mode.
        PhaseChanged?.Invoke(Phase);
    }

    public void Stop()
    {
        if (IsRecording)
        {
            RecordingStopped?.Invoke();
            _ = ProcessAsync();
        }
        else
        {
            _processing?.Cancel();
            Phase = WorkflowPhase.IdlePhase;
        }
    }

    public void Reset()
    {
        _processing?.Cancel();
        _recording?.Cancel();
        Phase = WorkflowPhase.IdlePhase;
    }

    private async Task ProcessAsync()
    {
        var cancel = new CancellationTokenSource();
        _processing = cancel;
        var recording = _recording!;
        var stopping = recording.StopAsync(PostRoll);
        Phase = new WorkflowPhase.Running(TranscribingMessage);
        var clip = await stopping;
        CaptureEnded?.Invoke();
        var duration = recording.Duration;
        if (cancel.IsCancellationRequested) return;
        Log.Info($"Recorded {duration:F1} s; audio starts {Relative(recording.StartDelay)}"
            + (recording.SignalDelay is { } signal && signal - (recording.StartDelay ?? signal) > TimeSpan.FromMilliseconds(50)
                ? $", only digital silence until {Relative(signal)}" : "")
            + $", first sound {Relative(recording.SoundDelay)}"
            + (recording.OpenedDevice ? " (microphone opened for this recording)" : ""));

        if (recording.ErrorMessage is { } error)
        {
            Phase = new WorkflowPhase.Error(error);
            return;
        }
        if (recording.DeviceLost && (clip.Duration < TranscriptionQualityService.MinimumRecordingDuration || recording.WasSilent))
        {
            Phase = new WorkflowPhase.Error(MicrophoneLost);
            return;
        }
        if (TranscriptionQualityService.ShouldRejectRecording(duration))
        {
            Phase = new WorkflowPhase.Error(NothingRecognized);
            return;
        }
        if (recording.WasSilent && duration >= 1)
        {
            Phase = new WorkflowPhase.Error(SilentMicrophone);
            return;
        }
        // An accidental shortcut: a short recording without a stretch of speech long enough for a
        // word. The models would write "Thank you.", "Oh" or a French sentence on it.
        if (HallucinationFilter.IsAccidentalRecording(clip.Samples))
        {
            Log.Info("Short recording without speech; nothing to transcribe");
            Phase = new WorkflowPhase.Error(NothingRecognized);
            return;
        }

        await TranscribeAndFinishAsync(clip.Samples, duration, cancel);
    }

    /// <summary>Transcribes a recording kept after a failed transcription, in the mode of this workflow.</summary>
    public async Task RetryAsync(float[] samples)
    {
        var cancel = new CancellationTokenSource();
        _processing = cancel;
        Phase = new WorkflowPhase.Running(TranscribingMessage);
        await TranscribeAndFinishAsync(samples, samples.Length / 16_000.0, cancel, isRetry: true);
    }

    /// <summary>Set when the transcription of this dictation failed and its recording was kept.</summary>
    public UnfinishedRecording? KeptRecording { get; private set; }

    private async Task TranscribeAndFinishAsync(float[] samples, double duration, CancellationTokenSource cancel, bool isRetry = false)
    {
        string raw;
        try
        {
            raw = await _context.Transcription.TranscribeAsync(
                samples,
                _context.ModelId,
                onSlowPreparation: () => _ui.Post(_ =>
                {
                    if (!cancel.IsCancellationRequested) Phase = new WorkflowPhase.Running(LocalTranscriptionService.SlowPreparationMessage);
                }, null),
                cancellationToken: cancel.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (LocalTranscriptionException ex) when (ex.Message == LocalTranscriptionService.NoTextMessage)
        {
            // Noise or a short tap of the shortcut: the same quiet ending as an empty recording.
            if (!cancel.IsCancellationRequested) Phase = new WorkflowPhase.Error(NothingRecognized);
            return;
        }
        catch (Exception ex)
        {
            Log.Error($"Transcription failed: {ex.GetType().Name}: {ex.Message}");
            if (cancel.IsCancellationRequested) return;
            var message = ex.Message;
            // Someone spoke: the recording is kept for another try instead of being lost.
            if (!isRetry && _context.UnfinishedRecordings is { } store && samples.Length > 0)
            {
                try
                {
                    KeptRecording = store.Add(samples, Type, ex.Message);
                    message = AIStepFailedException.AppendingSentence(message, KeptRecordingNotice);
                }
                catch (Exception keep) when (keep is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
                {
                    Log.Error("Could not keep the recording: " + keep.Message);
                }
            }
            Phase = new WorkflowPhase.Error(message);
            return;
        }

        try
        {
            if (cancel.IsCancellationRequested) return;

            var cleaned = TranscriptionQualityService.CleanedTranscript(raw);
            if (TranscriptionQualityService.IsLikelyArtifact(cleaned, duration))
            {
                Phase = new WorkflowPhase.Error(NothingRecognized);
                return;
            }

            // The spell checker behind the term correction runs on a background thread.
            var processed = await Task.Run(() => _context.PostProcessor.Process(cleaned), cancel.Token);
            if (processed.Length == 0)
            {
                Phase = new WorkflowPhase.Error(NothingRecognized);
                return;
            }
            if (cancel.IsCancellationRequested) return;

            var type = Type;
            var result = processed;
            // An own mode without an instruction writes word for word.
            if (type.IsAiMode() && _context.Instruction(type, processed) is { } instruction)
            {
                Phase = new WorkflowPhase.Running(instruction.StepMessage ?? StepMessage(type));
                var language = PromptLanguages.Of(processed);
                var withContext = ModePrompts.WithFieldContext(instruction.Text, _context.FieldContext(), language);
                string rewritten;
                try
                {
                    rewritten = await _context.Rewriter.RewriteAsync(processed, withContext, cancel.Token, instruction.Purpose);
                }
                catch (Exception ex) when (!cancel.IsCancellationRequested && ex is not OperationCanceledException)
                {
                    throw AIStepFailedException.Wrapping(ex, processed);
                }
                result = TranscriptionQualityService.CleanedTranscript(rewritten);
                if (result == ModePrompts.NothingRecognizedMarker)
                {
                    Phase = new WorkflowPhase.Error(NothingRecognized);
                    return;
                }
                // An empty answer is a failed AI step, not "no speech": what was said is kept.
                if (result.Length == 0) throw new AIStepFailedException(processed, EmptyAnswerReason);
            }
            if (cancel.IsCancellationRequested) return;

            if (isRetry && KeptRecording is null) RetrySucceeded = true;
            Phase = new WorkflowPhase.Done(result);
            Output?.Invoke(result);
        }
        catch (OperationCanceledException)
        {
        }
        catch (AIStepFailedException failed)
        {
            Log.Error($"AI step of {Type.Key()} failed: {failed.Reason}");
            if (cancel.IsCancellationRequested) return;
            // The dictation is not lost: the word-for-word text goes to the clipboard and the history.
            TranscriptKept?.Invoke(failed.Transcript, failed);
            Phase = new WorkflowPhase.Error(AIStepFailedException.AppendingSentence(failed.Reason, AIStepFailedException.KeptOnClipboardNotice));
        }
        catch (Exception ex)
        {
            Log.Error($"{Type.Key()} failed: {ex.GetType().Name}: {ex.Message}");
            if (!cancel.IsCancellationRequested) Phase = new WorkflowPhase.Error(ex.Message);
        }
    }

    /// <summary>"120 ms after the shortcut", "380 ms before the shortcut" or "never".</summary>
    private static string Relative(TimeSpan? delay) => delay switch
    {
        null => "never",
        { } d when d >= TimeSpan.Zero => $"{d.TotalMilliseconds:F0} ms after the shortcut",
        { } d => $"{-d.TotalMilliseconds:F0} ms before the shortcut",
    };

    /// <summary>True after a kept recording was transcribed, so the caller can delete it.</summary>
    public bool RetrySucceeded { get; private set; }

    public static string StepMessage(WorkflowType type) => type.Kind switch
    {
        WorkflowKind.TextImprover => "Text wird verbessert ...",
        WorkflowKind.DampfAblassen => "Wird umformuliert ...",
        WorkflowKind.EmojiText => "Emojis werden eingefügt ...",
        WorkflowKind.Custom => "KI-Schritt läuft ...",
        _ => TranscribingMessage,
    };
}
