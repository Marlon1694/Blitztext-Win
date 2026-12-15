using System.Globalization;
using System.Text;

namespace Blitztext.Core.Meeting;

/// <summary>
/// A meeting as a Markdown file: title, evaluation, then the transcript with the time of every
/// turn. Plain values only, so it can be checked without the store. Ported from the macOS app.
/// </summary>
public static class MeetingMarkdown
{
    public sealed record Turn(double Start, string Name, string Text);

    public sealed record Document(string Title, string Overview, string? Summary, string? LiveNotes, IReadOnlyList<Turn> Turns)
    {
        private bool HasSummary => !string.IsNullOrWhiteSpace(Summary);
        private bool HasLiveNotes => LiveNotes is { } notes && MeetingMarkdown.HasNotes(notes);

        /// <summary>The note in the save dialog: the file is not encrypted, and it names what it contains.</summary>
        public string UnencryptedNotice
        {
            get
            {
                var contents = new List<string>();
                if (HasSummary) contents.Add("Auswertung");
                if (HasLiveNotes) contents.Add("Live-Notizen");
                if (Turns.Count > 0) contents.Add("Transkript");
                return contents.Count switch
                {
                    0 => "Die Datei ist nicht verschlüsselt.",
                    1 => $"Die Datei ist nicht verschlüsselt und enthält {contents[0]}.",
                    _ => $"Die Datei ist nicht verschlüsselt und enthält {string.Join(", ", contents.SkipLast(1))} und {contents[^1]}.",
                };
            }
        }

        public string Markdown
        {
            get
            {
                var parts = new List<string> { "# " + EscapedTitle(Title), Escaped(Overview) };
                if (HasSummary) parts.AddRange(["## Auswertung", SectionHeadings(Summary!.Trim())]);
                if (HasLiveNotes) parts.AddRange(["## Live-Notizen", SectionHeadings(LiveNotes!)]);
                if (Turns.Count > 0)
                {
                    parts.Add("## Transkript");
                    parts.AddRange(Turns.Select(turn => $"### [{Clock(turn.Start)}] {EscapedTitle(turn.Name)}\n" + Escaped(turn.Text)));
                }
                return string.Join("\n\n", parts.Where(p => p.Length > 0)) + "\n";
            }
        }
    }

    public static readonly string[] SectionNames =
    [
        "Zusammenfassung", "Entscheidungen", "To-dos", "Themen", "Offene Fragen",
        "Summary", "Decisions", "Topics", "Open questions",
    ];

    private static readonly HashSet<string> Placeholders = ["- noch keine", "- keine", "- none yet", "- none"];

    /// <summary>"4:05" or "1:02:05".</summary>
    public static string Clock(double seconds)
    {
        var total = Math.Max(0, (int)seconds);
        var hours = total / 3600;
        var minutes = total % 3600 / 60;
        var rest = total % 60;
        return hours > 0
            ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", hours, minutes, rest)
            : string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", minutes, rest);
    }

    /// <summary>"42 Min., 2 Personen".</summary>
    public static string Overview(double duration, int people)
    {
        var minutes = (int)Math.Round(duration / 60, MidpointRounding.AwayFromZero);
        var length = minutes < 1 ? "unter 1 Min." : $"{minutes} Min.";
        return $"{length}, " + (people == 1 ? "1 Person" : $"{people} Personen");
    }

    /// <summary>Turns a line that holds only a section name into a level-3 heading.</summary>
    public static string SectionHeadings(string text)
    {
        var lines = new List<string>();
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (SectionName(line) is not { } name)
            {
                lines.Add(line);
                continue;
            }
            if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
            lines.Add("### " + name);
        }
        return string.Join("\n", lines);
    }

    /// <summary>False when the notes have no point beyond "- Noch keine".</summary>
    public static bool HasNotes(string notes) =>
        notes.Replace("\r\n", "\n").Split('\n').Any(line =>
        {
            var trimmed = line.Trim();
            return trimmed.Length > 0 && SectionName(trimmed) is null && !Placeholders.Contains(PlaceholderKey(trimmed));
        });

    private static string PlaceholderKey(string line)
    {
        var key = line.ToLowerInvariant();
        if (key.Length > 0 && "–—*•".Contains(key[0])) key = "-" + key[1..];
        return key.Trim('.', '!', ' ', '\t');
    }

    /// <summary>A file name from the title: no path separators or control characters, no leading dot, short enough.</summary>
    public static string FileName(string title)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat([':', '/', '\\', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var builder = new StringBuilder();
        foreach (var c in title)
        {
            if (char.IsControl(c)) continue;
            builder.Append(invalid.Contains(c) ? '-' : c);
        }
        var name = builder.ToString().Trim();
        while (name.StartsWith('.')) name = name[1..].TrimStart();
        while (Encoding.UTF8.GetByteCount(name) > 200) name = name[..^1];
        name = name.Trim().TrimEnd('.');
        return (name.Length == 0 ? "Meeting" : name) + ".md";
    }

    /// <summary>Spoken text stays text: Markdown at the start of a line, HTML and code get a backslash.</summary>
    public static string Escaped(string text) =>
        string.Join("\n", text.Replace("\r\n", "\n").Split('\n').Select(EscapedLine));

    /// <summary>The title after "# ": one line, HTML and code stay text, a closing "#" run stays text.</summary>
    public static string EscapedTitle(string title)
    {
        var line = string.Join(" ", title.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
        var text = InlineEscaped(line);
        if (text.EndsWith('#'))
        {
            var hashes = text.Reverse().TakeWhile(c => c == '#').Count();
            text = text.Insert(text.Length - hashes, "\\");
        }
        return text;
    }

    private static string InlineEscaped(string line) =>
        line.Replace("\\", "\\\\").Replace("<", "\\<").Replace("`", "\\`");

    private static string EscapedLine(string line)
    {
        var inline = InlineEscaped(line);
        var text = inline.TrimStart(' ', '\t');
        if (text.Length == 0) return "";
        var first = text[0];
        var marks = text.Where(c => c != ' ' && c != '\t').ToList();
        var rule = marks.All(c => "-=_*".Contains(c)) && (marks.Contains('-') || marks.Contains('=') || marks.Count >= 3);
        if ("#>".Contains(first) || text.StartsWith("~~~", StringComparison.Ordinal) || rule) return "\\" + text;
        if ("-*+".Contains(first) && (text.Length == 1 || text[1] is ' ' or '\t')) return "\\" + text;
        var digits = new string(text.TakeWhile(char.IsAsciiDigit).ToArray());
        if (digits.Length is > 0 and <= 9)
        {
            var rest = text[digits.Length..];
            if (rest.Length > 0 && ".)".Contains(rest[0]) && (rest.Length == 1 || rest[1] is ' ' or '\t'))
            {
                return digits + "\\" + rest;
            }
        }
        return text;
    }

    private static string? SectionName(string line)
    {
        var key = line.Trim(' ', '\t');
        key = key.TrimStart('#');
        key = key.Trim(' ', '*', '_', ':');
        if (key.Length == 0) return null;
        return SectionNames.FirstOrDefault(name => string.Equals(name, key, StringComparison.OrdinalIgnoreCase));
    }
}
