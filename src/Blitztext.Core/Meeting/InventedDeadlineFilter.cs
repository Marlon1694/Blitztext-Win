using System.Text.RegularExpressions;

namespace Blitztext.Core.Meeting;

/// <summary>
/// Removes deadlines a language model added to the to-dos of a meeting summary although the
/// transcript never mentions them ("(bis Freitag)" behind a to-do nobody gave a day). In doubt a
/// deadline stays: when one of its words was said, when it is only a number, or when the
/// transcript is not German. Ported from the macOS app.
/// </summary>
public static partial class InventedDeadlineFilter
{
    private static readonly HashSet<string> Fillers =
    [
        "bis", "zum", "zur", "am", "an", "im", "in", "der", "die", "das", "des", "dem", "den",
        "spätestens", "ca", "etwa", "frist", "termin",
    ];

    [GeneratedRegex(@"^(\s*(?:[-*•–]|\d+[.)])\s+.*?)\s*\(([^()]*)\)[\s.,;!]*$")]
    private static partial Regex BulletWithParenthesis();

    public static string Filtered(string summary, string transcript, bool transcriptIsGerman)
    {
        if (!transcriptIsGerman) return summary;
        var spoken = Words(transcript).ToHashSet();
        var inToDos = false;
        return string.Join("\n", summary.Split('\n').Select(line =>
        {
            if (Heading(line) is { } heading)
            {
                inToDos = heading is "to-dos" or "todos" or "to-do";
                return line;
            }
            return inToDos ? KeepingNamedDeadline(line, spoken) : line;
        }));
    }

    private static IEnumerable<string> Words(string text)
    {
        var current = new System.Text.StringBuilder();
        foreach (var c in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c)) current.Append(c);
            else if (current.Length > 0)
            {
                yield return current.ToString();
                current.Clear();
            }
        }
        if (current.Length > 0) yield return current.ToString();
    }

    private static string? Heading(string line)
    {
        var bare = line.Trim('#', '*', ':', ' ', '\t').ToLowerInvariant();
        return bare is "zusammenfassung" or "entscheidungen" or "to-dos" or "todos" or "to-do" ? bare : null;
    }

    private static string KeepingNamedDeadline(string line, HashSet<string> spoken)
    {
        var match = BulletWithParenthesis().Match(line);
        if (!match.Success) return line;
        // Numbers are not checked: a spoken "dreiundzwanzigsten" can come back as "23.".
        var deadlineWords = Words(match.Groups[2].Value)
            .Where(word => word.Length >= 2 && !Fillers.Contains(word) && !word.All(char.IsDigit))
            .ToList();
        if (deadlineWords.Count == 0) return line;
        // A prefix is enough to keep "Freitag" when someone said "freitags" or "Freitagabend".
        var wasSaid = deadlineWords.Any(word => spoken.Any(said => said.StartsWith(word, StringComparison.Ordinal)));
        return wasSaid ? line : match.Groups[1].Value;
    }
}
