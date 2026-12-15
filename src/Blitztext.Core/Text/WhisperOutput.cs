namespace Blitztext.Core.Text;

/// <summary>
/// What the Whisper engine does with Whisper's segments, kept apart from Whisper.net so the
/// tests reach it: dropping invented segments at the end and spotting the lowercase style.
/// Ported from the macOS app's WhisperOutput.
/// </summary>
public static class WhisperOutput
{
    /// <param name="Text">The segment's text.</param>
    /// <param name="Start">Seconds in the audio Whisper decoded.</param>
    /// <param name="End">Seconds in the audio Whisper decoded.</param>
    /// <param name="Window">The 30-second window the segment came from.</param>
    public sealed record Segment(string Text, double Start, double End, int Window);

    public static string Text(IEnumerable<Segment> segments) => string.Concat(segments.Select(segment => segment.Text));

    /// <summary>Speech is looked for this far beyond a segment's timestamps, which can be off a little.</summary>
    public const double TimestampSlack = 0.3;

    /// <summary>
    /// The segments without those at the end that hold no word of the recording
    /// (<see cref="HallucinationFilter.IsInventedSegment"/>). <paramref name="levels"/> are the
    /// 30 ms frame levels of the audio Whisper decoded.
    /// </summary>
    public static List<Segment> WithoutInventedEnding(IReadOnlyList<Segment> segments, IReadOnlyList<float> levels, float speechLevel, double frameSeconds = 0.03)
    {
        var kept = segments.ToList();
        while (kept.Count > 0)
        {
            var last = kept[^1];
            // A segment without text adds nothing and must not shield an invented one before it.
            if (last.Text.Trim().Length == 0)
            {
                kept.RemoveAt(kept.Count - 1);
                continue;
            }
            double? previousEnd = kept.Count > 1 ? kept[^2].End : null;
            var voiced = VoicedSeconds(last, previousEnd, levels, speechLevel, frameSeconds);
            if (!HallucinationFilter.IsInventedSegment(last.Text, voiced)) break;
            kept.RemoveAt(kept.Count - 1);
        }
        return kept;
    }

    /// <summary>
    /// Longest run of speech under a segment, <see cref="TimestampSlack"/> beyond its timestamps,
    /// but never before the end of the segment before it. Speech still going on where the
    /// segment before it ended belongs to that segment, for up to the slack, and does not count.
    /// </summary>
    public static double VoicedSeconds(Segment segment, double? previousEnd, IReadOnlyList<float> levels, float speechLevel, double frameSeconds)
    {
        var start = Math.Max(segment.Start - TimestampSlack, previousEnd ?? 0);
        var from = Math.Max(0, (int)Math.Floor(start / frameSeconds));
        var to = Math.Min(levels.Count, (int)Math.Ceiling((segment.End + TimestampSlack) / frameSeconds));
        if (previousEnd is { } end && end >= segment.Start - TimestampSlack)
        {
            var tail = Math.Min(to, from + (int)Math.Round(TimestampSlack / frameSeconds, MidpointRounding.AwayFromZero));
            while (from < tail && levels[from] > speechLevel) from++;
        }
        if (from >= to) return 0;
        var slice = new List<float>(to - from);
        for (var index = from; index < to; index++) slice.Add(levels[index]);
        return HallucinationFilter.VoicedRunMeter.LongestRunIn(slice, speechLevel) * frameSeconds;
    }

    /// <summary>Fewer words than this in lowercase are no sign of the lowercase style.</summary>
    public const int LowercaseStyleWords = 4;

    /// <summary>
    /// The first word with a capital letter when Whisper wrote the whole dictation in its
    /// lowercase style (no capital letter in at least four words, usually without punctuation).
    /// Decoding again with the first word capitalized brings back capitals and punctuation.
    /// Only for one window.
    /// </summary>
    public static string? CapitalizedStart(IReadOnlyList<Segment> segments)
    {
        if (segments.Count == 0 || segments.Select(segment => segment.Window).Distinct().Count() != 1) return null;
        return CapitalizedStart(Text(segments));
    }

    /// <summary>Null for text with any capital letter, mostly in a script without case, or with too few words.</summary>
    public static string? CapitalizedStart(string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var letters = text.Where(char.IsLetter).ToList();
        if (words.Length < LowercaseStyleWords) return null;
        if (text.Any(char.IsUpper)) return null;
        if (letters.Count(char.IsLower) * 2 < letters.Count) return null;
        var first = words[0];
        if (!char.IsLower(first[0])) return null;
        return " " + char.ToUpperInvariant(first[0]) + first[1..];
    }

    /// <summary>
    /// True when the decoding with a capitalized start can replace the first one: one window,
    /// out of the lowercase style (a capital after the first letter, or punctuation), and the
    /// same words. A lost "nicht" is worse than lost capitals.
    /// </summary>
    public static bool IsCasedRetry(IReadOnlyList<Segment> retry, IReadOnlyList<Segment> first)
    {
        if (retry.Count == 0 || retry.Select(segment => segment.Window).Distinct().Count() != 1) return false;
        return IsCasedRetry(Text(retry), Text(first));
    }

    public static bool IsCasedRetry(string retry, string first)
    {
        var trimmed = retry.TrimStart();
        var body = trimmed.Length > 0 ? trimmed[1..] : "";
        if (!body.Any(char.IsUpper) && !body.Any(c => ".?!,".Contains(c))) return false;
        return SameWords(retry, first);
    }

    /// <summary>Most letters the retry may miss compared to the first result.</summary>
    public const int MissingLettersAllowed = 3;

    /// <summary>
    /// True when two transcripts say the same, apart from case, punctuation, spaces and a few
    /// letters: letters and digits, lowercased, differ by at most one in 20 and the retry
    /// misses at most <see cref="MissingLettersAllowed"/> of them.
    /// </summary>
    public static bool SameWords(string retry, string first)
    {
        var a = Letters(first);
        var b = Letters(retry);
        if (b.Length + MissingLettersAllowed < a.Length) return false;
        return EditDistance(a, b) <= Math.Max(MissingLettersAllowed, a.Length / 20);
    }

    private static string Letters(string text) => new(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static int EditDistance(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        var current = new int[b.Length + 1];
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            }
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }
}
