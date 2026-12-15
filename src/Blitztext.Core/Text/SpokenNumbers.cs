using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Blitztext.Core.Text;

/// <summary>
/// Writes spoken German numbers as digits, but only where that is safe. Speech recognition
/// sometimes puts down what was said ("zwölftausendfünfhundert Franken"), and the Swiss
/// spelling can only group digits ("12’500 Franken"). German only. Ported from the macOS app.
/// </summary>
/// <remarks>
/// What becomes digits:
/// - compound number words with hundert or tausend ("dreihundertzwanzig" -> "320",
///   "zwölftausendfünfhundert" -> "12500", "neunzehnhundertneunundachtzig" -> "1989"), also
///   when the recognizer split them at a magnitude ("zwölf tausend fünfhundert");
/// - Million and Milliarde with their multiplier. An exact multiple keeps the word:
///   "zwei Millionen" -> "2 Millionen". With anything after it, the digits are written in
///   full: "zwei Millionen dreihunderttausend" -> "2300000";
/// - any number word directly before a unit or currency ("zwanzig Euro" -> "20 Euro",
///   "fünf Prozent" -> "5 Prozent"), also after a currency code or sign ("CHF zwanzig");
/// - decimals with a unit or a Million after them ("drei Komma fünf Prozent" -> "3,5 Prozent");
/// - a number next to a converted one in a range ("zwanzig bis dreissig Euro" -> "20 bis 30 Euro").
///
/// What stays: small numbers on their own ("zwei Personen"), a lone "hundert" or "tausend"
/// without a unit ("tausend Dank"), ordinals and adverbs ("zweihundertste", "zweimal"), times,
/// anything glued to a hyphen, slash, at sign or dot, and "zwei Euro fünfzig".
/// </remarks>
public static class SpokenNumbers
{
    public static string Format(string text, string language)
    {
        if (!language.ToLowerInvariant().StartsWith("de", StringComparison.Ordinal)) return text;
        return new Scanner(DecimalsInDigits(text)).Run();
    }

    // MARK: - Vocabulary

    private static readonly (string Word, int Value)[] Units =
    [
        ("ein", 1), ("zwei", 2), ("drei", 3), ("vier", 4), ("fünf", 5),
        ("sechs", 6), ("sieben", 7), ("acht", 8), ("neun", 9),
    ];

    private static readonly Dictionary<string, int> Teens = new()
    {
        ["zehn"] = 10, ["elf"] = 11, ["zwölf"] = 12, ["dreizehn"] = 13, ["vierzehn"] = 14, ["fünfzehn"] = 15,
        ["sechzehn"] = 16, ["siebzehn"] = 17, ["achtzehn"] = 18, ["neunzehn"] = 19,
    };

    private static readonly (string Word, int Value)[] Tens =
    [
        ("zwanzig", 20), ("dreißig", 30), ("dreissig", 30), ("vierzig", 40), ("fünfzig", 50),
        ("sechzig", 60), ("siebzig", 70), ("achtzig", 80), ("neunzig", 90),
    ];

    /// <summary>1 to 99 as one word. "ein" is only here for "einhundert" and "einundzwanzig".</summary>
    private static readonly Dictionary<string, int> Below100 = BuildBelow100();

    private static Dictionary<string, int> BuildBelow100()
    {
        var table = new Dictionary<string, int> { ["eins"] = 1 };
        foreach (var (word, value) in Units) table[word] = value;
        foreach (var (word, value) in Teens) table[word] = value;
        foreach (var (word, value) in Tens) table[word] = value;
        foreach (var (unit, u) in Units)
        {
            foreach (var (ten, t) in Tens) table[unit + "und" + ten] = u + t;
        }
        return table;
    }

    /// <summary>Digits after "Komma".</summary>
    private static readonly Dictionary<string, char> DigitWords = new()
    {
        ["null"] = '0', ["eins"] = '1', ["zwei"] = '2', ["drei"] = '3', ["vier"] = '4',
        ["fünf"] = '5', ["sechs"] = '6', ["sieben"] = '7', ["acht"] = '8', ["neun"] = '9',
    };

    private static readonly HashSet<string> Articles = ["ein", "eine", "einen"];

    /// <summary>Before Million and Milliarde, where "mit einer Million" is a count as well.</summary>
    private static readonly HashSet<string> ScaleArticles = ["ein", "eine", "einen", "einem", "einer"];

    /// <summary>
    /// Words after which a number is a measure or an amount. Times ("Uhr", "Minuten"),
    /// counts ("Personen", "Stück", "Mal") and the like are not on it: "zwei Personen" stays.
    /// </summary>
    private static readonly HashSet<string> UnitWords =
    [
        "euro", "cent", "cents", "franken", "rappen", "dollar", "dollars", "chf", "eur", "usd", "gbp",
        "prozent", "prozentpunkt", "prozentpunkte", "prozentpunkten", "promille",
        "kilometer", "kilometern", "meter", "metern", "zentimeter", "zentimetern", "millimeter",
        "millimetern", "dezimeter", "quadratmeter", "quadratmetern", "kubikmeter", "kubikmetern",
        "hektar", "km", "cm", "mm",
        "kilogramm", "gramm", "kilo", "kilos", "milligramm", "tonnen", "kg",
        "liter", "litern", "milliliter", "millilitern", "ml",
        "grad", "watt", "kilowatt", "megawatt", "kilowattstunden", "hertz", "megahertz", "gigahertz",
        "kilobyte", "megabyte", "gigabyte", "terabyte", "mb", "gb", "tb",
    ];

    /// <summary>
    /// "3, 5 Prozent" and "3 Komma 5 Prozent" -> "3,5 Prozent". One digit after the comma, a
    /// unit right behind it, and not the item of a list ("3, 5, 7 Prozent").
    /// </summary>
    private static readonly Regex DigitDecimal = new(
        @"(?<![\d.,’'\p{L}/@-])(?<!\d, )(\d{1,3})(?:, Komma,? | Komma,? |, )(\d)(?=(?: ?%| (?:"
            + string.Join("|", UnitWords.OrderByDescending(u => u.Length)) + @"))(?![\p{L}\d-]))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static string DecimalsInDigits(string text) => DigitDecimal.Replace(text, "$1,$2");

    // MARK: - Number words

    private readonly record struct Compound(int Value, bool HasMagnitude, bool IsBare);

    /// <summary>1 to 999, or with <paramref name="years"/> up to 9999 ("neunzehnhundert").</summary>
    private static int? Hundreds(string word, bool years)
    {
        if (word.Length == 0) return null;
        if (Below100.TryGetValue(word, out var value)) return value;
        var marker = word.IndexOf("hundert", StringComparison.Ordinal);
        if (marker < 0) return null;
        var left = word[..marker];
        var right = word[(marker + "hundert".Length)..];
        var multiplier = 1;
        if (left.Length > 0)
        {
            if (!Below100.TryGetValue(left, out var m) || m > (years ? 99 : 9)) return null;
            multiplier = m;
        }
        var rest = 0;
        if (right.Length > 0)
        {
            if (right.Contains("hundert", StringComparison.Ordinal) || !Below100.TryGetValue(right, out var r)) return null;
            rest = r;
        }
        return multiplier * 100 + rest;
    }

    /// <summary>A whole word that is a number below a million; null for "hunderte", "tausendfach", "zweihundertste".</summary>
    private static Compound? ParseCompound(string word)
    {
        if (Below100.TryGetValue(word, out var small)) return new Compound(small, false, false);
        var marker = word.IndexOf("tausend", StringComparison.Ordinal);
        if (marker >= 0)
        {
            var left = word[..marker];
            var right = word[(marker + "tausend".Length)..];
            if (right.Contains("tausend", StringComparison.Ordinal)) return null;
            var multiplier = 1;
            if (left.Length > 0)
            {
                if (Hundreds(left, false) is not { } m) return null;
                multiplier = m;
            }
            var rest = 0;
            if (right.Length > 0)
            {
                if (Hundreds(right, false) is not { } r) return null;
                rest = r;
            }
            return new Compound(multiplier * 1000 + rest, true, left.Length == 0 && right.Length == 0);
        }
        if (word.Contains("hundert", StringComparison.Ordinal))
        {
            if (Hundreds(word, true) is not { } value) return null;
            return new Compound(value, true, word == "hundert");
        }
        return null;
    }

    // MARK: - Scanning

    private readonly record struct Token(int Location, int Length, string Word)
    {
        public int End => Location + Length;
    }

    /// <summary>A run of number words and what it is worth.</summary>
    private readonly record struct Group(int Value, int Last, bool HasMagnitude, bool IsBare, bool IsArticle);

    private sealed class Phrase(int first, int last, string replacement, bool converts, bool isBlocked = false)
    {
        public int First { get; } = first;
        public int Last { get; } = last;
        public string Replacement { get; } = replacement;
        public bool Converts { get; set; } = converts;
        /// <summary>A decimal we could not read: nothing in it is converted.</summary>
        public bool IsBlocked { get; } = isBlocked;
    }

    private static readonly Regex Words = new(@"[\p{L}\p{M}]+", RegexOptions.Compiled);

    private static readonly Regex CurrencyBefore = new(@"(?:^|[\s(„""«])(?:CHF|EUR|USD|GBP|SFr\.|Fr\.|€|\$|£) ?$", RegexOptions.Compiled);

    private sealed class Scanner
    {
        private readonly string _text;
        private readonly List<Token> _tokens;

        public Scanner(string text)
        {
            _text = text;
            _tokens = Words.Matches(text)
                .Select(m => new Token(m.Index, m.Length, m.Value.Normalize(NormalizationForm.FormC).ToLowerInvariant()))
                .ToList();
        }

        public string Run()
        {
            if (_tokens.Count == 0) return _text;
            var phrases = new List<Phrase>();
            var i = 0;
            while (i < _tokens.Count)
            {
                if (PhraseAt(i) is { } phrase)
                {
                    phrases.Add(phrase);
                    i = phrase.Last + 1;
                }
                else
                {
                    i++;
                }
            }
            if (phrases.Count == 0) return _text;
            // A number next to a converted one in a range is written the same way.
            for (var k = phrases.Count - 2; k >= 0; k--)
            {
                if (phrases[k].Converts || phrases[k].IsBlocked || !phrases[k + 1].Converts) continue;
                if (IsRange(phrases[k], phrases[k + 1])) phrases[k].Converts = true;
            }
            var result = new StringBuilder(_text);
            for (var k = phrases.Count - 1; k >= 0; k--)
            {
                var p = phrases[k];
                if (!p.Converts) continue;
                var start = _tokens[p.First].Location;
                var length = _tokens[p.Last].End - start;
                if (!StandsAlone(start, length)) continue;
                result.Remove(start, length).Insert(start, p.Replacement);
            }
            return result.ToString();
        }

        /// <summary>"zwanzig bis dreissig Euro", "zwischen fünf und zehn Prozent".</summary>
        private bool IsRange(Phrase left, Phrase right)
        {
            if (right.IsBlocked || left.Last + 2 != right.First || !Joined(left.Last) || !Joined(left.Last + 1)) return false;
            return _tokens[left.Last + 1].Word switch
            {
                "bis" => true,
                "und" => left.First > 0 && Joined(left.First - 1) && _tokens[left.First - 1].Word == "zwischen",
                _ => false,
            };
        }

        private Phrase? PhraseAt(int i) => DecimalPhrase(i) ?? WholePhrase(i);

        /// <summary>
        /// "drei Komma fünf Prozent" -> "3,5 Prozent". Only with a unit or a Million after it.
        /// Parakeet writes the spoken "Komma" as a punctuation comma: "Drei, fünf Prozent."
        /// That counts as well, but only with a single digit word and a unit right after it,
        /// and never inside a list ("drei, fünf, sieben Prozent").
        /// </summary>
        private Phrase? DecimalPhrase(int i)
        {
            if (GroupAt(i, 999_999) is not { IsArticle: false } whole || whole.Last + 1 >= _tokens.Count) return null;
            var after = whole.Last + 1;
            var gap = GapText(whole.Last);
            int first;
            if (_tokens[after].Word == "komma" && gap is " " or ", ")
            {
                if (after + 1 >= _tokens.Count) return new Phrase(i, after, "", false, true);
                if (GapText(after) is not (" " or ", ")) return null;
                first = after + 1;
            }
            else if (gap == ", " && whole.Value <= 999 && DigitWords.ContainsKey(_tokens[after].Word) && !ContinuesList(i))
            {
                // "Drei, fünf Prozent": the comma is the "Komma".
                var digit = DigitWords[_tokens[after].Word];
                if (!UnitFollows(after) && !SymbolFollows(after)) return null;
                return Converting(i, after, $"{whole.Value},{digit}");
            }
            else
            {
                return null;
            }

            var digits = new StringBuilder();
            var j = first;
            while (j < _tokens.Count && (j == first || Joined(j - 1)) && DigitWords.TryGetValue(_tokens[j].Word, out var d))
            {
                digits.Append(d);
                j++;
            }
            if (digits.Length == 0)
            {
                // "Komma" followed by another number ("drei Komma fünfzig"): not ours.
                if (GroupAt(first, 999_999) is { } other) return new Phrase(i, other.Last, "", false, true);
                return new Phrase(i, whole.Last + 1, "", false, true);
            }
            var number = $"{whole.Value},{digits}";
            if (j < _tokens.Count && Joined(j - 1))
            {
                var word = _tokens[j].Word;
                if (word is "millionen" or "million") return Converting(i, j, number + " Millionen");
                if (word is "milliarden" or "milliarde") return Converting(i, j, number + " Milliarden");
            }
            if (UnitFollows(j - 1) || SymbolFollows(j - 1)) return Converting(i, j - 1, number);
            return new Phrase(i, j - 1, "", false, true);
        }

        /// <summary>The number at token <paramref name="i"/> is the next item of a list: "drei, fünf, sieben Prozent".</summary>
        private bool ContinuesList(int i)
        {
            var start = _tokens[i].Location;
            if (start < 2 || _text.Substring(start - 2, 2) != ", ") return false;
            if (start >= 3 && IsDigit(_text[start - 3])) return true;
            if (i == 0 || _tokens[i - 1].End != start - 2) return false;
            var word = _tokens[i - 1].Word;
            return ParseCompound(word) is not null || Articles.Contains(word) || word == "null";
        }

        /// <summary>The text between token k and k + 1.</summary>
        private string GapText(int k)
        {
            var end = _tokens[k].End;
            return _text[end.._tokens[k + 1].Location];
        }

        private static Phrase Converting(int first, int last, string replacement) => new(first, last, replacement, true);

        private Phrase? WholePhrase(int i)
        {
            // Million and Milliarde with their multiplier, then what is left.
            var index = i;
            var total = 0L;
            var scales = new List<(int Count, string Word)>();
            foreach (var (single, plural, factor) in new[] { ("Milliarde", "Milliarden", 1_000_000_000L), ("Million", "Millionen", 1_000_000L) })
            {
                if (index >= _tokens.Count) continue;
                if (GroupAt(index, 999, ScaleArticles) is not { } multiplier || multiplier.Value < 1
                    || multiplier.Last + 1 >= _tokens.Count || !Joined(multiplier.Last)
                    || _tokens[multiplier.Last + 1].Word != (multiplier.Value == 1 ? single : plural).ToLowerInvariant())
                {
                    continue;
                }
                total += multiplier.Value * factor;
                scales.Add((multiplier.Value, multiplier.Value == 1 ? single : plural));
                index = multiplier.Last + 2;
            }
            if (scales.Count > 0)
            {
                var last = index - 1;
                var exact = true;
                if (index < _tokens.Count && Joined(index - 1)
                    && GroupAt(index, 999_999) is { HasMagnitude: true, IsArticle: false } rest)
                {
                    total += rest.Value;
                    last = rest.Last;
                    exact = false;
                }
                var replacement = exact && scales.Count == 1
                    ? $"{scales[0].Count} {scales[0].Word}"
                    : total.ToString(CultureInfo.InvariantCulture);
                return new Phrase(i, last, replacement, true);
            }
            if (GroupAt(i, 999_999) is not { } number) return null;
            var alone = number.HasMagnitude && !number.IsBare;
            var measured = UnitFollows(number.Last) || SymbolFollows(number.Last) || (!number.IsArticle && CurrencyPrecedes(i));
            // "ein" and "eine" are articles unless a unit follows; a bare "hundert" or
            // "tausend" is often a manner of speaking ("tausend Dank").
            var converts = number.IsArticle ? measured : alone || measured;
            return new Phrase(i, number.Last, number.Value.ToString(CultureInfo.InvariantCulture), converts);
        }

        /// <summary>The longest run of number words from i: one word, or words split at a magnitude.</summary>
        private Group? GroupAt(int i, int maxValue, HashSet<string>? articles = null)
        {
            articles ??= Articles;
            if (i >= _tokens.Count) return null;
            var first = _tokens[i].Word;
            if (first == "null") return new Group(0, i, false, false, false);
            var current = first;
            Compound parsed;
            if (ParseCompound(first) is { } c)
            {
                parsed = c;
            }
            else if (articles.Contains(first))
            {
                return new Group(1, i, false, false, true);
            }
            else
            {
                return null;
            }
            var last = i;
            while (last + 1 < _tokens.Count && Joined(last) && ParseCompound(_tokens[last + 1].Word) is { } next)
            {
                var word = _tokens[last + 1].Word;
                var endsOnMagnitude = current.EndsWith("hundert", StringComparison.Ordinal) || current.EndsWith("tausend", StringComparison.Ordinal);
                var startsOnMagnitude = word.StartsWith("hundert", StringComparison.Ordinal) || word.StartsWith("tausend", StringComparison.Ordinal);
                // Split at a magnitude only: "drei hundert", "zwölftausend fünfhundert", but
                // never "fünf zehn" or "zwei drei".
                var boundary = endsOnMagnitude
                    ? startsOnMagnitude || next.HasMagnitude || next.Value >= 10
                    : startsOnMagnitude;
                if (!boundary || ParseCompound(current + word) is not { } together) break;
                current += word;
                parsed = together;
                last++;
            }
            if (parsed.Value > maxValue) return null;
            return new Group(parsed.Value, last, parsed.HasMagnitude, parsed.IsBare, last == i && first == "ein");
        }

        /// <summary>
        /// A unit follows token k as the next word, not part of a longer compound, and no number
        /// of its own follows it ("zwei Euro fünfzig", "ein Meter achtzig").
        /// </summary>
        private bool UnitFollows(int k)
        {
            var u = k + 1;
            if (u >= _tokens.Count || !Joined(k) || !UnitWords.Contains(_tokens[u].Word)) return false;
            var end = _tokens[u].End;
            if (end + 1 < _text.Length && _text[end] == '-' && IsLetter(_text[end + 1])) return false;
            if (u + 1 < _tokens.Count && Joined(u) && GroupAt(u + 1, 999_999) is { IsArticle: false }) return false;
            return true;
        }

        /// <summary>"zwanzig %", "dreissig €".</summary>
        private bool SymbolFollows(int k)
        {
            var position = _tokens[k].End;
            if (position < _text.Length && _text[position] == ' ') position++;
            if (position >= _text.Length) return false;
            return _text[position] is '%' or '€' or '$' or '£';
        }

        /// <summary>"CHF zwanzig", "€ zwanzig".</summary>
        private bool CurrencyPrecedes(int i)
        {
            var location = _tokens[i].Location;
            var start = Math.Max(0, location - 8);
            return CurrencyBefore.IsMatch(_text[start..location]);
        }

        /// <summary>Token k and k + 1 are separated by one space.</summary>
        private bool Joined(int k)
        {
            if (k < 0 || k + 1 >= _tokens.Count) return false;
            var end = _tokens[k].End;
            return _tokens[k + 1].Location == end + 1 && _text[end] == ' ';
        }

        private static bool IsLetter(char c) =>
            char.IsLetter(c) || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark
                or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

        private static bool IsDigit(char c) => c is >= '0' and <= '9';

        /// <summary>Not glued to a hyphen, slash, at sign, dot or digit: "Zwanzig-Euro-Schein", "tausend@firma.de".</summary>
        private bool StandsAlone(int location, int length)
        {
            if (location > 0)
            {
                var before = _text[location - 1];
                if (IsDigit(before) || IsLetter(before)) return false;
                if ("-@._/\\#'’".Contains(before)) return false;
            }
            var end = location + length;
            if (end < _text.Length)
            {
                var after = _text[end];
                if (IsDigit(after)) return false;
                if ("-@_/\\".Contains(after)) return false;
                if (after == '.' && end + 1 < _text.Length)
                {
                    var next = _text[end + 1];
                    if (IsLetter(next) || IsDigit(next)) return false;
                }
            }
            return true;
        }
    }
}
