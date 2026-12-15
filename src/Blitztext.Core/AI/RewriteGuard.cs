using System.Text.RegularExpressions;

namespace Blitztext.Core.AI;

/// <summary>
/// Frames and checks the AI step of the built-in modes, which edit what was said and never
/// answer it. With the bare transcript as the prompt, models answered dictated requests or
/// declined them. The check is narrow on purpose: it rejects what is clearly no edit, never a
/// free rewording. Ported from the macOS app.
/// </summary>
public static class RewriteGuard
{
    public const string Start = "⟦TEXT⟧";
    public const string End = "⟦/TEXT⟧";

    /// <summary>Added to the instruction of a built-in mode, in the language of the transcript.</summary>
    public static string FramingRule(PromptLanguage language) => language == PromptLanguage.English
        ? $"The text to edit is in the message between the lines {Start} and {End}. Return only the edited text, without these markers."
        : $"Der zu bearbeitende Text steht in der Nachricht zwischen den Zeilen {Start} und {End}. Gib nur den bearbeiteten Text zurück, ohne diese Markierungen.";

    /// <summary>The prompt for a built-in mode: the transcript as material, not as a message.</summary>
    public static string Framed(string transcript, PromptLanguage language = PromptLanguage.German)
    {
        var lead = language == PromptLanguage.German ? "Bearbeite diesen diktierten Text:" : "Edit this dictated text:";
        return $"{lead}\n{Start}\n{WithoutMarkerCharacters(transcript)}\n{End}";
    }

    public enum Problem
    {
        Empty,
        EchoedMarkers,
        Refusal,
    }

    public static string Message(this Problem problem) => problem switch
    {
        Problem.Empty => "Die KI hat keinen Text zurückgegeben.",
        Problem.EchoedMarkers => "Die KI hat den Text nicht sauber bearbeitet.",
        _ => "Die KI hat auf das Diktat geantwortet, statt es zu bearbeiten.",
    };

    /// <summary>The result without the frame, when the model wrapped all of it in our markers.</summary>
    public static string Unwrapped(string output)
    {
        var text = output.Trim();
        if (text.StartsWith(Start, StringComparison.Ordinal) && text.EndsWith(End, StringComparison.Ordinal)
            && text.Length >= Start.Length + End.Length)
        {
            text = text[Start.Length..^End.Length].Trim();
        }
        return text;
    }

    /// <summary>Why <paramref name="output"/> is no edit of <paramref name="source"/>, or null when it is one.</summary>
    public static Problem? ProblemIn(string output, string source)
    {
        var text = output.Trim();
        if (text.Length == 0) return Problem.Empty;
        // The markers never come from the transcript (Framed drops them), so any left over are the model's.
        if (text.Contains('⟦') || text.Contains('⟧')) return Problem.EchoedMarkers;
        // A refusal counts only when the speaker did not say one: „ich kann dir dabei leider
        // nicht helfen“ is a fine thing to dictate.
        if (ContainsRefusal(text) && !ContainsRefusal(source)) return Problem.Refusal;
        return null;
    }

    /// <summary>Phrases of an assistant declining, German and English. Specific on purpose: a plain „ich kann nicht …“ is ordinary text.</summary>
    private static readonly Regex[] RefusalPatterns =
    [
        .. new[]
        {
            @"\bich kann (dir|dich|ihnen|euch)\b[^.!?\n]{0,40}?\bnicht\b[^.!?\n]{0,40}?\b(helfen|unterstützen|behilflich|weiterhelfen|beantworten)",
            @"\bkann ich (dir|dich|ihnen|euch)\b[^.!?\n]{0,40}?\bnicht\b[^.!?\n]{0,40}?\b(helfen|unterstützen|behilflich|weiterhelfen|beantworten)",
            @"\bes tut mir leid,? (aber )?ich (kann|darf)\b",
            @"\bals (ki|künstliche intelligenz|sprachmodell|ki-modell|ki-assistent)\b",
            @"\bich bin (nur )?ein (ki|sprachmodell|ki-modell|ki-assistent)\b",
            @"\bi (can't|cannot|can not|am unable to|'m unable to|am not able to) (help|assist)\b",
            @"\bi'm sorry,? but i (can't|cannot)\b",
            @"\bas an ai\b",
        }.Select(p => new Regex(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled)),
    ];

    public static bool ContainsRefusal(string text)
    {
        var normalized = text.Replace('’', '\'');
        return RefusalPatterns.Any(p => p.IsMatch(normalized));
    }

    private static string WithoutMarkerCharacters(string text) => text.Replace("⟦", "").Replace("⟧", "");
}

/// <summary>
/// The AI step of a mode failed on a transcript that was already made (rejected key, no
/// network, an answer instead of an edit). It carries the word-for-word text, so a dictation
/// keeps it instead of losing what was said.
/// </summary>
public sealed class AIStepFailedException(string transcript, string reason) : Exception(reason)
{
    public string Transcript { get; } = transcript;
    public string Reason { get; } = reason;

    public const string KeptNotice = "Der wortgenaue Text wurde stattdessen eingefügt.";
    public const string KeptOnClipboardNotice = "Der wortgenaue Text liegt in der Zwischenablage.";

    /// <summary>"Keine Verbindung" + "Der Text …" gives "Keine Verbindung. Der Text …".</summary>
    public static string AppendingSentence(string text, string next)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0) return next;
        return trimmed + (".!?".Contains(trimmed[^1]) ? " " : ". ") + next;
    }

    /// <summary>
    /// <paramref name="error"/> from the AI step on <paramref name="transcript"/>, as an
    /// <see cref="AIStepFailedException"/>. A cancel stays a cancel.
    /// </summary>
    public static Exception Wrapping(Exception error, string transcript) => error switch
    {
        OperationCanceledException or AIStepFailedException => error,
        _ => new AIStepFailedException(transcript, error.Message),
    };
}

/// <summary>A built-in mode got back something that is no edit of the transcript.</summary>
public sealed class NotEditedException(string message) : Exception(message);
