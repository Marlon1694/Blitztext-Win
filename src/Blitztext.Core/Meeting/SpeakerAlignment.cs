namespace Blitztext.Core.Meeting;

/// <summary>A transcribed word with its position in the recording, in seconds.</summary>
public sealed record TimedWord(string Text, double Start, double End)
{
    /// <summary>
    /// Joins SentencePiece tokens into words: a token starting with a space or "▁" begins a new
    /// word. The marker can also come as a token of its own, before a number for instance ("▁"
    /// then "10"): the next token then begins a word.
    /// </summary>
    public static List<TimedWord> Words(IEnumerable<(string Text, double Start, double End)> tokens)
    {
        var words = new List<TimedWord>();
        var boundaryPending = false;
        foreach (var token in tokens)
        {
            var piece = token.Text.Replace('▁', ' ');
            var trimmed = piece.Trim(' ', '\t');
            if (trimmed.Length == 0)
            {
                if (piece.Length > 0) boundaryPending = true;
                continue;
            }
            var startsWord = piece.StartsWith(' ') || boundaryPending || words.Count == 0;
            boundaryPending = false;
            if (startsWord)
            {
                words.Add(new TimedWord(trimmed, token.Start, token.End));
            }
            else
            {
                var last = words[^1];
                words[^1] = new TimedWord(last.Text + trimmed, last.Start, token.End);
            }
        }
        return words;
    }
}

/// <summary>A stretch of the recording in which one speaker talks.</summary>
public sealed record SpeakerTurn(int Speaker, double Start, double End);

/// <summary>
/// Assigns the words of one transcript to speaker turns by time. Transcribing the whole meeting
/// at once keeps the language stable; transcribing short turns one by one misdetects German
/// as English. Ported from the macOS app.
/// </summary>
public static class SpeakerAlignment
{
    public sealed record Paragraph(int Speaker, double Start, string Text);

    /// <summary>Without speaker turns, paragraphs break at pauses longer than this.</summary>
    public const double ParagraphPause = 1.5;

    /// <param name="breaks">
    /// Where someone on another track starts talking, e.g. the microphone in an online meeting.
    /// A paragraph spanning such a moment is split there.
    /// </param>
    public static List<Paragraph> Paragraphs(IReadOnlyList<TimedWord> words, IReadOnlyList<SpeakerTurn> turns, IEnumerable<double>? breaks = null)
    {
        var paragraphs = new List<Paragraph>();
        var previousStart = double.NegativeInfinity;
        var previousEnd = 0.0;
        var sortedBreaks = (breaks ?? []).OrderBy(b => b).ToList();
        var nextBreak = 0;

        foreach (var word in words)
        {
            var speaker = turns.Count == 0 ? 1 : SpeakerAt((word.Start + word.End) / 2, turns);
            var pauseBreak = turns.Count == 0 && word.Start - previousEnd > ParagraphPause;
            var otherTrackBreak = false;
            while (nextBreak < sortedBreaks.Count && sortedBreaks[nextBreak] <= word.Start)
            {
                otherTrackBreak = otherTrackBreak || sortedBreaks[nextBreak] > previousStart;
                nextBreak++;
            }
            if (paragraphs.Count > 0 && paragraphs[^1].Speaker == speaker && !pauseBreak && !otherTrackBreak)
            {
                var last = paragraphs[^1];
                paragraphs[^1] = last with { Text = last.Text + " " + word.Text };
            }
            else
            {
                paragraphs.Add(new Paragraph(speaker, word.Start, word.Text));
            }
            previousStart = word.Start;
            previousEnd = word.End;
        }
        return paragraphs;
    }

    /// <summary>The turn containing <paramref name="time"/>, otherwise the closest one.</summary>
    private static int SpeakerAt(double time, IReadOnlyList<SpeakerTurn> turns)
    {
        foreach (var turn in turns)
        {
            if (turn.Start <= time && time <= turn.End) return turn.Speaker;
        }
        return turns.MinBy(turn => Distance(time, turn))?.Speaker ?? 1;
    }

    private static double Distance(double time, SpeakerTurn turn) =>
        time < turn.Start ? turn.Start - time : time - turn.End;

    /// <summary>
    /// Speaker turns in time order from raw diarization segments: consecutive segments of the
    /// same speaker are merged, speakers numbered by first appearance (1, 2, ...), and turns
    /// shorter than 0.4 s dropped.
    /// </summary>
    public static List<SpeakerTurn> Turns(IEnumerable<(int Speaker, double Start, double End)> segments)
    {
        var numbers = new Dictionary<int, int>();
        var turns = new List<SpeakerTurn>();
        foreach (var segment in segments.OrderBy(s => s.Start))
        {
            if (!numbers.TryGetValue(segment.Speaker, out var number))
            {
                number = numbers.Count + 1;
                numbers[segment.Speaker] = number;
            }
            if (turns.Count > 0 && turns[^1].Speaker == number && segment.Start - turns[^1].End < 1.0)
            {
                turns[^1] = turns[^1] with { End = segment.End };
            }
            else
            {
                turns.Add(new SpeakerTurn(number, segment.Start, segment.End));
            }
        }
        return turns.Where(turn => turn.End - turn.Start >= 0.4).ToList();
    }
}
