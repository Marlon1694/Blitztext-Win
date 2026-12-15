using System.Text.Json.Serialization;

namespace Blitztext.Core.Workflows;

/// <summary>
/// A user-defined mode: the transcript goes through a language model with this instruction.
/// Same shape as in the macOS app: id, name, symbol, instruction and an optional colour.
/// </summary>
public sealed record CustomMode
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>Symbol name as the macOS app stores it ("wand.and.stars"); see <see cref="CustomModeSymbols"/>.</summary>
    public string Icon { get; init; } = CustomModeSymbols.DefaultName;
    public string Prompt { get; init; } = "";
    /// <summary>One of <see cref="CustomModeColors"/> by name; null for the default.</summary>
    public string? Color { get; init; }

    public static CustomMode New(string name = "", string icon = CustomModeSymbols.DefaultName, string prompt = "", string? color = null) =>
        new() { Id = WorkflowType.CustomPrefix + Guid.NewGuid().ToString().ToUpperInvariant(), Name = name, Icon = icon, Prompt = prompt, Color = color };

    [JsonIgnore]
    public WorkflowType Type => WorkflowType.Custom(Id);

    /// <summary>Without an instruction the mode keeps the text word for word and needs no language model.</summary>
    [JsonIgnore]
    public bool HasInstruction => !string.IsNullOrWhiteSpace(Prompt);

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? "Eigener Modus" : Name.Trim();

    [JsonIgnore]
    public CustomModeColor ColorChoice => CustomModeColors.Find(Color);

    [JsonIgnore]
    public string Glyph => CustomModeSymbols.Glyph(Icon);
}

public sealed record CustomModeColor(string Name, string DisplayName, uint Rgb);

/// <summary>Colours to choose from. The first three match the macOS app's accent families.</summary>
public static class CustomModeColors
{
    public static readonly CustomModeColor Day = new("day", "Blau", 0x2F6FE4);
    public static readonly CustomModeColor Evening = new("evening", "Violett", 0x7C4DDB);
    public static readonly CustomModeColor Night = new("night", "Lila", 0xA43FC9);
    public static readonly CustomModeColor Teal = new("teal", "Türkis", 0x0E9BB5);
    public static readonly CustomModeColor Orange = new("orange", "Orange", 0xE0662B);
    public static readonly CustomModeColor Green = new("green", "Grün", 0x1F9D63);

    public static readonly CustomModeColor[] All = [Day, Evening, Night, Teal, Orange, Green];

    /// <summary>Missing or unknown values fall back to violet, like the writing modes.</summary>
    public static CustomModeColor Default => Evening;

    public static CustomModeColor Find(string? name) => All.FirstOrDefault(c => c.Name == name) ?? Default;
}

/// <summary>Symbols to choose from, by the macOS app's names, with their Segoe glyph.</summary>
public static class CustomModeSymbols
{
    public const string DefaultName = "wand.and.stars";
    public const string DefaultGlyph = ""; // Personalize

    public static readonly (string Name, string Glyph, string Label)[] All =
    [
        ("wand.and.stars", "", "Zauberstab"),
        ("envelope.fill", "", "Brief"),
        ("arrowshape.turn.up.left.fill", "", "Antworten"),
        ("number", "", "Zahlen"),
        ("list.bullet", "", "Liste"),
        ("globe", "", "Welt"),
        ("text.append", "", "Dokument"),
        ("briefcase.fill", "", "Arbeit"),
        ("person.2.fill", "", "Personen"),
        ("checklist", "", "Checkliste"),
        ("quote.bubble.fill", "", "Nachricht"),
        ("doc.text.fill", "", "Notiz"),
        ("lightbulb.fill", "", "Idee"),
    ];

    public static string Glyph(string? name) => All.FirstOrDefault(s => s.Name == name).Glyph ?? DefaultGlyph;
}

/// <summary>Ready-made instructions the user can add with one click. Same as the macOS app.</summary>
public sealed record CustomModeTemplate(string Id, string Name, string Icon, string Prompt)
{
    public CustomMode MakeMode() => CustomMode.New(Name, Icon, Prompt);

    public static readonly CustomModeTemplate Email = new("email", "Als E-Mail", "envelope.fill", """
        Du schreibst aus einem gesprochenen Transkript eine E-Mail auf Deutsch. Behalte die Perspektive wie gesprochen („ich“ bleibt „ich“, „wir“ bleibt „wir“).
        Regeln:
        - Beginne direkt mit der Anrede. Wird ein Name genannt, nutze ihn („Hallo Jana,“), sonst „Hallo,“.
        - Danach die Anliegen in ein bis drei kurzen Absätzen, zusammengehörige Sätze in einem Absatz.
        - Jede Bitte, jede Frist und jeder Termin aus dem Transkript bleibt erhalten. Erfinde nichts dazu.
        - Ende mit einem kurzen Gruß wie „Viele Grüße“.
        - Schreibe keine Betreffzeile und keine Erklärungen.
        """);

    public static readonly CustomModeTemplate Reply = new("reply", "Antworten", "arrowshape.turn.up.left.fill", """
        Du formulierst aus einem gesprochenen Transkript eine Antwort auf Deutsch. Das Transkript sagt, was geantwortet werden soll.
        Regeln:
        - Steht im Kontext eine Nachricht, antworte passend darauf: gleiche Anrede (du oder Sie), gleicher Ton, Bezug auf die Punkte, die das Transkript anspricht.
        - Übernimm Zusagen, Absagen, Termine und Bedingungen genau so, wie sie gesprochen wurden. Erfinde nichts dazu.
        - Kurz und klar, ohne Betreffzeile und ohne Erklärungen. Gib nur den Antworttext zurück.
        """);

    public static readonly CustomModeTemplate Bullets = new("bullets", "Stichpunkte", "list.bullet", """
        Fasse das gesprochene Transkript als Stichpunkte auf Deutsch zusammen.
        Regeln:
        - Ein Gedanke pro Zeile, jede Zeile beginnt mit „- “.
        - Behalte Namen, Fristen und Zahlen. Erfinde nichts dazu.
        - Aufgaben kennzeichnest du am Zeilenanfang mit „To-do:“.
        - Keine Einleitung, keine Überschrift.
        """);

    public static readonly CustomModeTemplate English = new("english", "Auf Englisch", "globe", """
        Übersetze das gesprochene Transkript in natürliches, klares Englisch.
        Behalte Ton, Perspektive und Bedeutung, glätte gesprochene Wiederholungen. Erfinde nichts dazu.
        Gib nur die Übersetzung zurück.
        """);

    public static readonly CustomModeTemplate Summary = new("summary", "Kurzfassung", "text.append", """
        Fasse das gesprochene Transkript in zwei bis drei klaren Sätzen auf Deutsch zusammen.
        Das Wichtigste zuerst, Namen und Fristen bleiben erhalten. Erfinde nichts dazu.
        Gib nur die Zusammenfassung zurück.
        """);

    public static readonly CustomModeTemplate[] All = [Email, Bullets, Reply, English, Summary];
}
