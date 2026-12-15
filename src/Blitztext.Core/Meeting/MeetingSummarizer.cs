using Blitztext.Core.Text;

namespace Blitztext.Core.Meeting;

/// <summary>
/// Summary, decisions and to-dos for a meeting transcript. Long meetings are summarized in
/// parts first ("map") and the notes combined afterwards ("reduce"). The model is passed in:
/// on Windows only a model server on this PC, meetings never go to a provider on the internet.
/// Ported from the macOS app.
/// </summary>
public static class MeetingSummarizer
{
    public const string FinalInstruction = """
        Du erhältst das Transkript eines Meetings oder Notizen daraus. Wer spricht, ist mit Namen oder als „Person 1“, „Person 2“ markiert. Korrigiert sich jemand beim Sprechen, gilt nur die korrigierte Fassung.
        Schreibe auf Deutsch genau diese drei Abschnitte:

        Zusammenfassung
        Drei bis fünf klare Sätze: worum es ging und was herauskam.

        Entscheidungen
        Spiegelstriche mit „- “. Nur Festlegungen, auf die sich die Runde geeinigt hat, keine Aufgaben. Gab es keine, schreibe „- Keine“.

        To-dos
        Spiegelstriche im Format „- Wer: Was“. „Wer“ ist der Name oder „Person 1“, „Person 2“ wie im Transkript. Sagt jemand „mache ich“ oder „übernehme ich“, ist diese Person zuständig. Nur wenn wirklich niemand genannt ist, schreibe „Offen“. Nennt das Transkript für eine Aufgabe eine Frist, hänge sie in Klammern an, mit den Worten aus dem Transkript. Nennt es keine, lass die Klammer weg. Gab es keine Aufgaben, schreibe „- Keine“.

        Erfinde nichts dazu, vor allem keine Termine, Fristen, Namen oder Zahlen. Keine weiteren Abschnitte, keine Einleitung.
        """;

    public const string EnglishFinalInstruction = """
        You receive the transcript of a meeting or notes taken from it. Speakers are marked by name or as "Person 1", "Person 2". When someone corrects themselves while speaking, only the corrected version counts.
        Write exactly these three sections in English:

        Summary
        Three to five clear sentences: what it was about and what came out of it.

        Decisions
        Bullet points starting with "- ". Only what the group agreed on, no tasks. If there were none, write "- None".

        To-dos
        Bullet points in the format "- Who: What". "Who" is the name or "Person 1", "Person 2" as in the transcript. Whoever says "I'll do it" or "I'll take that" is responsible. Only if really nobody is named, write "Open". If the transcript names a deadline for a task, add it in brackets, in the words of the transcript. If it names none, leave the brackets out. If there were no tasks, write "- None".

        Do not invent anything, above all no dates, deadlines, names or numbers. No other sections, no introduction.
        """;

    public const string PartInstruction = """
        Du erhältst einen Ausschnitt aus dem Transkript eines Meetings. Wer spricht, ist markiert. Korrigiert sich jemand beim Sprechen, gilt nur die korrigierte Fassung.
        Halte in knappen Stichpunkten fest: besprochene Themen, getroffene Entscheidungen und genannte Aufgaben mit der zuständigen Person.
        Behalte Namen, Zahlen, Termine und Fristen, die im Ausschnitt stehen. Erfinde nichts dazu. Nur die Stichpunkte, keine Einleitung.
        """;

    public const string EnglishPartInstruction = """
        You receive an excerpt from the transcript of a meeting. Speakers are marked. When someone corrects themselves while speaking, only the corrected version counts.
        Note in short bullet points: topics discussed, decisions made and tasks named with the person responsible.
        Keep names, numbers, dates and deadlines that are in the excerpt. Do not invent anything. Only the bullet points, no introduction.
        """;

    /// <summary>Characters per request for a model on this PC: about 11,000 tokens of German.</summary>
    public const int LocalCharacterLimit = 40_000;

    /// <param name="complete">Sends instruction and text to the model and returns its answer.</param>
    public static async Task<string> SummarizeAsync(
        string transcript,
        Func<string, string, CancellationToken, Task<string>> complete,
        bool swissSpelling,
        int characterLimit = LocalCharacterLimit,
        CancellationToken cancellationToken = default)
    {
        var isGerman = IsGermanMeeting(transcript);
        var swiss = isGerman && swissSpelling;
        var limit = characterLimit - (swiss ? SwissSpelling.ModelInstruction.Length : 0);
        var partRules = isGerman ? SwissSpelling.AddingRules(PartInstruction, swiss) : EnglishPartInstruction;
        var finalRules = isGerman ? SwissSpelling.AddingRules(FinalInstruction, swiss) : EnglishFinalInstruction;
        var material = transcript;
        var round = 0;
        while (material.Length > limit && round < 3)
        {
            var notes = new List<string>();
            foreach (var part in Chunks(material, limit))
            {
                notes.Add(await complete(partRules, part, cancellationToken));
            }
            material = string.Join("\n\n", notes);
            round++;
        }
        var summary = await complete(finalRules, material, cancellationToken);
        var filtered = InventedDeadlineFilter.Filtered(Cleaned(summary), transcript, isGerman);
        return swiss ? SwissSpelling.Apply(filtered) : filtered;
    }

    /// <summary>German unless the transcript is clearly in another language.</summary>
    public static bool IsGermanMeeting(string transcript) => !LanguageGuess.IsClearlyNotGerman(transcript);

    /// <summary>Small models sometimes echo parts of the instruction or leave placeholder bullets.</summary>
    public static string Cleaned(string summary)
    {
        string[] echoes =
        [
            "Erfinde nichts dazu", "Keine weiteren Abschnitte", "Spiegelstriche im Format", "Drei bis fünf klare Sätze", "lass die Klammer weg",
            "Spiegelstriche mit „- “:",
            "Do not invent anything", "No other sections", "Bullet points in the format", "Three to five clear sentences", "leave the brackets out",
            "Bullet points starting with \"- \":",
        ];
        string[] placeholders = ["- Offen", "- Offen:", "- Open", "- Open:"];
        var lines = summary.Replace("\r\n", "\n").Split('\n')
            .Select(line => line.Trim(' ', '\t'))
            .Where(line => !echoes.Any(line.Contains) && !placeholders.Contains(line));
        return string.Join("\n", lines).Replace("\n\n\n", "\n\n").Trim();
    }

    /// <summary>Splits at paragraph boundaries (speaker turns) so no turn is cut in half.</summary>
    public static List<string> Chunks(string text, int limit)
    {
        var result = new List<string>();
        var current = "";
        foreach (var paragraph in text.Split("\n\n"))
        {
            if (current.Length > 0 && current.Length + paragraph.Length + 2 > limit)
            {
                result.Add(current);
                current = "";
            }
            if (paragraph.Length > limit)
            {
                // A single very long turn: cut at sentence ends.
                var remaining = paragraph;
                while (remaining.Length > limit)
                {
                    var end = remaining.LastIndexOfAny(['.', '!', '?'], limit - 1);
                    var cut = end >= 0 ? end + 1 : limit;
                    result.Add(remaining[..cut]);
                    remaining = remaining[cut..];
                }
                current = remaining;
            }
            else
            {
                current += current.Length == 0 ? paragraph : "\n\n" + paragraph;
            }
        }
        if (current.Length > 0) result.Add(current);
        return result;
    }
}
