namespace Blitztext.Core.Meeting;

/// <summary>
/// Removes from the microphone what it only heard from the PC's speakers. In an online meeting
/// without headphones the other side comes out of the speakers and into the microphone, so the
/// same words show up in both tracks at about the same time. Ported from the macOS app.
/// </summary>
public static class EchoFilter
{
    /// <summary>How far apart, after aligning both tracks, the same word may be and still count as echo.</summary>
    public const double Window = 0.6;
    /// <summary>The two tracks start a moment apart and the speakers add a little delay.</summary>
    public const double MaximumOffset = 2.0;
    public const int FragmentWords = 4;
    public const double EchoNearby = 20;

    public static List<TimedWord> RemoveEcho(IReadOnlyList<TimedWord> microphone, IReadOnlyList<TimedWord> system)
    {
        if (microphone.Count == 0 || system.Count == 0) return microphone.ToList();
        var timesByKey = new Dictionary<string, List<double>>();
        foreach (var word in system)
        {
            var key = Key(word.Text);
            if (key.Length == 0) continue;
            if (!timesByKey.TryGetValue(key, out var list)) timesByKey[key] = list = [];
            list.Add(word.Start);
        }
        foreach (var list in timesByKey.Values) list.Sort();

        var keys = microphone.Select(word => Key(word.Text)).ToArray();
        var offset = BestOffset(microphone, keys, timesByKey);
        var matches = microphone.Select((word, index) =>
            keys[index].Length > 0 && HasTime(word.Start - offset, TimesOf(timesByKey, keys[index]), Window)).ToArray();

        var echo = new bool[microphone.Count];
        // A single matching word is often coincidence ("ja", "und"); echo comes in runs.
        var significant = Enumerable.Range(0, microphone.Count).Where(i => keys[i].Length > 0).ToList();
        for (var position = 0; position < significant.Count; position++)
        {
            var index = significant[position];
            if (!matches[index]) continue;
            var previous = position > 0 && matches[significant[position - 1]];
            var next = position + 1 < significant.Count && matches[significant[position + 1]];
            echo[index] = previous || next;
        }
        // Words the microphone garbled inside a run of echo belong to it as well.
        var marked = (bool[])echo.Clone();
        for (var index = 0; index < microphone.Count; index++)
        {
            if (marked[index]) continue;
            var before = Enumerable.Range(Math.Max(0, index - 2), index - Math.Max(0, index - 2)).Any(i => marked[i]);
            var after = Enumerable.Range(index + 1, Math.Max(0, Math.Min(microphone.Count, index + 3) - index - 1)).Any(i => marked[i]);
            echo[index] = before && after;
        }
        RemoveFragments(echo, microphone, keys, matches, system, offset);
        return Enumerable.Range(0, microphone.Count).Where(i => !echo[i]).Select(i => microphone[i]).ToList();
    }

    /// <summary>
    /// What is left of a garbled echo: short scraps while the other side is talking. Dropped
    /// when they have at most <see cref="FragmentWords"/> words or when much of them also is in
    /// the system sound, and only where the microphone demonstrably picked up the speakers.
    /// </summary>
    private static void RemoveFragments(bool[] echo, IReadOnlyList<TimedWord> microphone, string[] keys, bool[] matches, IReadOnlyList<TimedWord> system, double offset)
    {
        var systemStarts = system.Select(w => w.Start).OrderBy(t => t).ToList();
        var echoStarts = Enumerable.Range(0, microphone.Count).Where(i => echo[i]).Select(i => microphone[i].Start).OrderBy(t => t).ToList();
        var segments = new List<List<int>>();
        for (var index = 0; index < microphone.Count; index++)
        {
            if (echo[index]) continue;
            if (segments.Count > 0 && microphone[index].Start - microphone[segments[^1][^1]].End <= 1.0) segments[^1].Add(index);
            else segments.Add([index]);
        }
        foreach (var segment in segments)
        {
            var first = segment[0];
            var last = segment[^1];
            var start = microphone[first].Start - offset;
            var end = microphone[last].End - offset;
            var othersTalking = HasTime((start + end) / 2, systemStarts, (end - start) / 2 + 0.5);
            if (!othersTalking) continue;
            var significant = segment.Where(i => keys[i].Length > 0).ToList();
            var matched = significant.Count(i => matches[i]);
            var middle = (microphone[first].Start + microphone[last].End) / 2;
            var span = (microphone[last].End - microphone[first].Start) / 2;
            var speakersAudible = matched >= 2 || HasTime(middle, echoStarts, span + EchoNearby);
            if (!speakersAudible) continue;
            var mostlyEcho = significant.Count > 0 && (double)matched / significant.Count >= 0.4;
            if (segment.Count <= FragmentWords || mostlyEcho)
            {
                foreach (var index in segment) echo[index] = true;
            }
        }
    }

    /// <summary>The shift between the tracks at which most microphone words find themselves in the system sound.</summary>
    private static double BestOffset(IReadOnlyList<TimedWord> microphone, string[] keys, Dictionary<string, List<double>> timesByKey)
    {
        var best = (Offset: 0.0, Count: 0);
        for (var step = (int)(-MaximumOffset * 10); step <= (int)(MaximumOffset * 10); step++)
        {
            var offset = step / 10.0;
            var count = 0;
            for (var index = 0; index < microphone.Count; index++)
            {
                if (HasTime(microphone[index].Start - offset, TimesOf(timesByKey, keys[index]), 0.3)) count++;
            }
            if (count > best.Count) best = (offset, count);
        }
        return best.Count >= 3 ? best.Offset : 0;
    }

    private static readonly List<double> NoTimes = [];

    private static List<double> TimesOf(Dictionary<string, List<double>> timesByKey, string key) =>
        key.Length > 0 && timesByKey.TryGetValue(key, out var list) ? list : NoTimes;

    /// <summary>Whether the sorted <paramref name="times"/> hold a value within <paramref name="tolerance"/> of <paramref name="time"/>.</summary>
    private static bool HasTime(double time, List<double> times, double tolerance)
    {
        int low = 0, high = times.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (times[middle] < time - tolerance) low = middle + 1;
            else high = middle;
        }
        return low < times.Count && times[low] <= time + tolerance;
    }

    /// <summary>"Kanal," and "kanal" are the same word; single letters say too little.</summary>
    private static string Key(string word)
    {
        var letters = new string(word.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        return letters.Length > 1 ? letters : "";
    }
}
