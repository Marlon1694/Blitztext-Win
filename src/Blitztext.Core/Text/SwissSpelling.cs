using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Blitztext.Core.Workflows;

namespace Blitztext.Core.Text;

/// <summary>
/// How Blitztext writes German. <see cref="Swiss"/> is the spelling of Switzerland and
/// Liechtenstein: "ss" instead of "ß", large numbers with an apostrophe, amounts with a
/// decimal point and quotation marks as «…». <see cref="Automatic"/> follows the Windows region.
/// </summary>
[JsonConverter(typeof(TolerantEnumConverter<GermanVariant>))]
public enum GermanVariant
{
    Automatic,
    Standard,
    Swiss,
}

public static class GermanVariants
{
    public static readonly GermanVariant[] All = [GermanVariant.Automatic, GermanVariant.Standard, GermanVariant.Swiss];

    /// <summary>Switzerland and Liechtenstein both write German without "ß".</summary>
    public static readonly HashSet<string> SwissRegions = ["CH", "LI"];

    /// <summary>"Automatisch" names the one of the other two it stands for on this PC.</summary>
    public static string Label(this GermanVariant variant, bool systemIsSwiss) => variant switch
    {
        GermanVariant.Automatic => systemIsSwiss ? "Automatisch (Schweiz)" : "Automatisch (Deutsch)",
        GermanVariant.Standard => "Deutsch",
        GermanVariant.Swiss => "Deutsch (Schweiz)",
        _ => "",
    };

    public static bool IsSwiss(this GermanVariant variant, bool systemIsSwiss) => variant switch
    {
        GermanVariant.Automatic => systemIsSwiss,
        GermanVariant.Swiss => true,
        _ => false,
    };

    /// <summary>
    /// Windows is set to Switzerland or Liechtenstein: by the region (Einstellungen > Zeit und
    /// Sprache > Sprache und Region > Land oder Region), or by the format, e.g. "Deutsch (Schweiz)".
    /// The keyboard layout does not count; many people in Switzerland type on other layouts.
    /// </summary>
    public static bool SystemIsSwiss => IsSwiss(SystemRegion(), CultureInfo.CurrentCulture.Name);

    public static bool IsSwiss(string? region, string cultureName)
    {
        if (region is not null && SwissRegions.Contains(region.ToUpperInvariant())) return true;
        var parts = cultureName.Split('-');
        if (parts.Length == 0) return false;
        return parts[0] switch
        {
            "gsw" => true,
            "de" => parts.Length > 1 && SwissRegions.Contains(parts[^1].ToUpperInvariant()),
            _ => false,
        };
    }

    /// <summary>The two-letter region of the user's home location; null when unknown.</summary>
    public static Func<string?> SystemRegion { get; set; } = () =>
    {
        try { return RegionInfo.CurrentRegion.TwoLetterISORegionName; }
        catch (ArgumentException) { return null; }
    };

    public const string Explanation =
        "Deutsch (Schweiz) schreibt ss statt ß, gliedert grosse Zahlen mit Apostroph (12’500), Beträge mit Punkt (CHF 23.50) und Anführungszeichen als «…», auch in den KI-Modi und Meeting-Zusammenfassungen. Schweizer Wörter wie Velo bleiben stehen. Automatisch folgt der Region von Windows: In der Schweiz und in Liechtenstein gilt Deutsch (Schweiz), sonst Deutsch.";
}

/// <summary>
/// Swiss spelling for text Blitztext writes, after the usage in Switzerland and Liechtenstein
/// and the Schreibweisungen of the Federal Chancellery: "ss" instead of "ß"; numbers of five or
/// more digits grouped with an apostrophe (12’500), shorter ones not (1000); amounts with a
/// decimal point (CHF 23.50); quotation marks as «…» and ‹…›. Numbers and quotation marks
/// change only in German text. Ported from the macOS app.
/// </summary>
public static class SwissSpelling
{
    /// <summary>
    /// Added to the instruction of the writing modes and German meeting summaries when Swiss
    /// spelling applies. <see cref="Apply"/> runs on the answer as well.
    /// </summary>
    public const string ModelInstruction = """
        Schweizer Rechtschreibung, wie in der Schweiz und in Liechtenstein. Sie regelt nur, wie deutscher Text geschrieben wird: Die Sprache bleibt, und die Wortwahl des Sprechers auch. Es ist Hochdeutsch, keine Mundart.
        - Immer «ss» statt «ß»: Strasse, gross, heisst.
        - Zahlen ab fünf Stellen mit Apostroph ’ gliedern, vierstellige nicht: 12’500 und 1’250’000, aber 1000. Das gilt nur für Mengen und Beträge: Postleitzahlen, Jahreszahlen, Daten, Uhrzeiten sowie Telefon-, Konto-, AHV-, IBAN- und Versionsnummern bleiben, wie sie sind (80331 München).
        - Geldbeträge in jeder Währung mit Dezimalpunkt zwischen Franken und Rappen, Euro und Cent usw. Betrag und Währung bleiben, wie gesprochen: Euro bleibt Euro, Franken bleibt Franken, auch wenn es um die Schweiz geht; rechne nichts um und tausch keine Währung aus. So wird es geschrieben:
          CHF 23,50 → CHF 23.50
          23,50 Franken → 23.50 Franken
          Fr. 20,– → Fr. 20.–
          € 23,40 → € 23.40
          23,40 Euro → 23.40 Euro
          $ 23,50 → $ 23.50
          12.500,50 Franken → 12’500.50 Franken
        - Das Komma bleibt bei Bruchteilen eines Rappens oder Cents (0,13 Rappen), bei Millionen und Milliarden (4,16 Mio. CHF) und bei anderen Dezimalzahlen (3,5 Prozent).
        - Anführungszeichen als «…», innere als ‹…›.
        - Schweizer Wörter sind korrektes Hochdeutsch, zum Beispiel Velo, Trottoir, parkieren, Lavabo, Spital, Billett. Lass sie stehen und ersetze sie nicht durch bundesdeutsche Wörter. Umgekehrt ersetzt du auch keine Wörter durch Schweizer Wörter.
        """;

    public static string AddingRules(string instruction, bool isSwiss) =>
        isSwiss ? instruction + "\n\n" + ModelInstruction : instruction;

    public static string Apply(string text)
    {
        var result = text.Replace("ß", "ss").Replace("ẞ", "SS");
        if (LanguageGuess.IsClearlyNotGerman(result)) return result;
        result = RegroupingNumbers(result);
        result = WithDecimalPointInAmounts(result);
        result = GroupingPlainAmounts(result);
        result = WithGuillemets(result);
        return result;
    }

    // MARK: - Numbers

    /// <summary>The Swiss thousands separator, the typographic apostrophe.</summary>
    public const string GroupSeparator = "’";

    /// <summary>
    /// "1.250.000", "12 500" with fixed spaces, or "12'500" with the straight apostrophe. Not a
    /// version ("2.100.3"), a number with a leading zero, or one that goes on in digits.
    /// </summary>
    private static readonly Regex GroupedNumber = new(
        @"(?<![\d.,'’])[1-9]\d{0,2}(?:[.'  ]\d{3})+(?![\d'’]|\.\d)", RegexOptions.Compiled);

    /// <summary>Words after which a number is an account, customer or reference number, not an amount.</summary>
    private static readonly Regex IdentifierBefore = new(
        @"(?i)\b(?:konto\p{L}*|iban|ahv|nr|\p{L}*nummer|referenz\p{L}*)\b[.:#\s-]{0,4}$", RegexOptions.Compiled);

    private const string CurrencyBefore = @"(?<!\p{L})(?:CHF|SFr\.|Fr\.|EUR|Euro|USD|GBP|€|\$|£)\s?";
    private const string CurrencyAfter = @"\s?(?:CHF|Fr\.|Franken|EUR|Euro|USD|Dollar|GBP|€|\$|£)(?!\p{L})";
    private const string IntegerPart = @"(?:[1-9]\d{0,2}(?:’\d{3})+|\d+)";

    /// <summary>Dots and fixed spaces in numbers become apostrophes from five digits on; "1.000" becomes "1000".</summary>
    public static string RegroupingNumbers(string text) =>
        ReplacingMatches(GroupedNumber, text, (match, before) =>
            IdentifierBefore.IsMatch(before) ? null : Grouped(DigitsOf(match)));

    private static readonly Regex DecimalBefore = new(
        $@"({CurrencyBefore})({IntegerPart}),(\d{{2}}(?!\d)|–)(?!\s?(?:Mio|Millionen|Mrd|Milliarden))", RegexOptions.Compiled);

    private static readonly Regex DecimalAfter = new(
        $@"(?<![\d.,’])({IntegerPart}),(\d{{2}})(?={CurrencyAfter})", RegexOptions.Compiled);

    /// <summary>
    /// "CHF 23,50" and "23,50 Franken" become "CHF 23.50" and "23.50 Franken", in any currency.
    /// Fractions of a Rappen or Cent and amounts in millions keep their comma.
    /// </summary>
    public static string WithDecimalPointInAmounts(string text) =>
        DecimalAfter.Replace(DecimalBefore.Replace(text, "$1$2.$3"), "$1.$2");

    private const string PlainDigits = @"(?:[1-9]\d{0,2}(?: \d{3})+|\d{5,})";
    private static readonly Regex PlainBefore = new($@"(?<={CurrencyBefore}){PlainDigits}(?![\d’'])", RegexOptions.Compiled);
    private static readonly Regex PlainAfter = new($@"(?<![\d.,’']){PlainDigits}(?=(?:\.(?:\d{{2}}|–))?{CurrencyAfter})", RegexOptions.Compiled);

    /// <summary>
    /// An amount of five or more digits written without separators or with plain spaces:
    /// "CHF 12500", "12500 Franken". Without a currency a long number stays.
    /// </summary>
    public static string GroupingPlainAmounts(string text)
    {
        var groupedBefore = ReplacingMatches(PlainBefore, text, (match, _) => Grouped(DigitsOf(match)));
        return ReplacingMatches(PlainAfter, groupedBefore, (match, _) => Grouped(DigitsOf(match)));
    }

    private static string DigitsOf(string text) => new(text.Where(char.IsDigit).ToArray());

    /// <summary>Five or more digits in groups of three from the right; up to four stay together.</summary>
    private static string Grouped(string digits)
    {
        if (digits.Length <= 4) return digits;
        var groups = new List<string>();
        var end = digits.Length;
        while (end > 0)
        {
            var start = Math.Max(0, end - 3);
            groups.Insert(0, digits[start..end]);
            end = start;
        }
        return string.Join(GroupSeparator, groups);
    }

    // MARK: - Quotation marks

    private static readonly (Regex Pattern, string Replacement)[] QuotationRules =
    [
        // German „…“ and ‚…‘.
        (new Regex("„([^„“”\\n]*)[“”]", RegexOptions.Compiled), "«$1»"),
        (new Regex("‚([^‚‘’\\n]*)[‘’]", RegexOptions.Compiled), "‹$1›"),
        // English “…”, which language models like to write.
        (new Regex("“([^“”\\n]*)”", RegexOptions.Compiled), "«$1»"),
        // Straight "…" only as a pair around words, so 27" or a lone mark stays.
        (new Regex(@"(^|[\s(\[–—-])""([^""\n]+?)""(?=$|[\s.,;:!?)\]–—-])", RegexOptions.Multiline | RegexOptions.Compiled), "$1«$2»"),
    ];

    public static string WithGuillemets(string text) =>
        QuotationRules.Aggregate(text, (result, rule) => rule.Pattern.Replace(result, rule.Replacement));

    /// <summary>Replaces each match with transform(match, up to 30 characters before it); null keeps the match.</summary>
    private static string ReplacingMatches(Regex expression, string text, Func<string, string, string?> transform)
    {
        var result = text;
        var matches = expression.Matches(text);
        for (var k = matches.Count - 1; k >= 0; k--)
        {
            var match = matches[k];
            var before = result[Math.Max(0, match.Index - 30)..match.Index];
            if (transform(match.Value, before) is { } replacement)
            {
                result = result[..match.Index] + replacement + result[(match.Index + match.Length)..];
            }
        }
        return result;
    }
}
