using System.Text.RegularExpressions;

namespace Blitztext.Core.Text;

/// <summary>
/// Tells English from German in a dictation. The macOS app asks the system's language
/// recognizer; Windows has none that a plain library can use, so this counts words that
/// belong to only one of the two languages, plus German cues (umlauts, ß, nouns written with a
/// capital inside a sentence). Only English and German have rules of their own; everything
/// else counts as German, like the macOS app does. German words weigh double, so a German
/// dictation with a few English terms ("Danke für das Update, it looks great.") stays German.
/// </summary>
public static class LanguageGuess
{
    /// <summary>"en" when the text is clearly English, else "de".</summary>
    public static string Code(string text) => IsEnglish(text) ? "en" : "de";

    public static bool IsEnglish(string text)
    {
        var evidence = Measure(text);
        return evidence.English > evidence.German;
    }

    /// <summary>
    /// True when the text is long enough to tell and clearly not German: no German word or
    /// umlaut, and either English words or no noun capitals either (French, Italian ...).
    /// Used where a wrong "not German" would skip a German rule.
    /// </summary>
    public static bool IsClearlyNotGerman(string text)
    {
        if (text.Length < 24) return false;
        var evidence = Measure(text);
        return evidence.GermanWords == 0 && evidence.Words >= 4 && (evidence.English >= 3 || evidence.Capitals == 0);
    }

    /// <summary>What a text shows of either language.</summary>
    /// <param name="English">English words, contractions and endings.</param>
    /// <param name="GermanWords">German words and umlauts, weighted double.</param>
    /// <param name="Capitals">Words with a capital inside a sentence, as German writes nouns.</param>
    /// <param name="Words">All words.</param>
    public readonly record struct Evidence(int English, int GermanWords, int Capitals, int Words)
    {
        public int German => GermanWords + Capitals;
    }

    public static Evidence Measure(string text)
    {
        var english = 0;
        var german = 0;
        var capitals = 0;
        var words = 0;
        var atSentenceStart = true;
        foreach (Match match in Word.Matches(text))
        {
            words++;
            var word = match.Value;
            var lower = word.ToLowerInvariant().Replace('’', '\'');
            var isLowercase = word == lower;
            if (lower.Contains('\''))
            {
                // "don't", "it's", "we'll": English contractions; German "geht's" is rare in dictation.
                var stem = lower[..lower.IndexOf('\'')];
                if (EnglishContractionStems.Contains(stem)) english += 1;
            }
            else if (EnglishWords.Contains(lower))
            {
                english += 1;
            }
            else if (GermanWords.Contains(lower))
            {
                german += 2;
            }
            else if ((isLowercase || atSentenceStart) && HasEnglishEnding(lower))
            {
                // German writes "Station" with a capital inside a sentence, so a lowercase "-tion" is English.
                english += 1;
            }

            if (lower.IndexOfAny(['ä', 'ö', 'ü', 'ß']) >= 0) german += 2;
            // A noun with a capital inside a sentence: German writes all nouns that way.
            if (!atSentenceStart && word.Length > 1 && char.IsUpper(word[0]) && !IsAllUpper(word) && word != "I")
            {
                capitals += 1;
            }
            var after = match.Index + match.Length;
            atSentenceStart = after < text.Length && NextIsSentenceEnd(text, after);
        }
        return new Evidence(english, german, capitals, words);
    }

    private static bool HasEnglishEnding(string word) =>
        word.Length >= 6 && (word.EndsWith("tion", StringComparison.Ordinal) || word.EndsWith("tions", StringComparison.Ordinal)
            || word.EndsWith("ments", StringComparison.Ordinal) || word.EndsWith("ness", StringComparison.Ordinal)
            || (word.EndsWith("ies", StringComparison.Ordinal) && !word.EndsWith("ien", StringComparison.Ordinal))
            || (word.EndsWith("ing", StringComparison.Ordinal) && word != "gering")
            || word.EndsWith("ly", StringComparison.Ordinal));

    private static readonly Regex Word = new(@"[\p{L}][\p{L}'’]*", RegexOptions.Compiled);

    private static bool IsAllUpper(string word) => word.All(c => !char.IsLetter(c) || char.IsUpper(c));

    /// <summary>The next non-space character after the word ends a sentence.</summary>
    private static bool NextIsSentenceEnd(string text, int index)
    {
        for (var i = index; i < text.Length; i++)
        {
            var c = text[i];
            if (c is ' ' or '\t' or '"' or '\'' or ')' or '“' or '”') continue;
            return c is '.' or '!' or '?' or '\n' or ':';
        }
        return false;
    }

    private static readonly HashSet<string> EnglishContractionStems =
        ["don", "doesn", "didn", "isn", "aren", "wasn", "weren", "won", "wouldn", "can", "couldn", "shouldn",
         "it", "that", "there", "what", "i", "you", "we", "they", "he", "she", "let", "haven", "hasn"];

    /// <summary>
    /// Common English words that are no German words. Ambiguous ones ("was", "will", "also",
    /// "die", "rot", "team", "super", "chef", "gift", "brief", "budget", "ok") are left out.
    /// </summary>
    private static readonly HashSet<string> EnglishWords =
    [
        "the", "a", "is", "are", "be", "been", "being", "were", "has", "have", "had", "do", "does", "did",
        "would", "could", "should", "shall", "can", "may", "might", "must", "it", "its", "this", "that", "these",
        "those", "there", "here", "what", "who", "whom", "whose", "which", "when", "where", "why", "how", "you",
        "your", "yours", "we", "our", "ours", "us", "they", "them", "their", "he", "him", "his", "she", "her",
        "i", "me", "my", "mine", "and", "or", "but", "of", "to", "at", "on", "for", "with", "from", "by", "about",
        "into", "over", "after", "before", "between", "through", "during", "without", "under", "again", "just",
        "only", "very", "really", "not", "no", "yes", "please", "thanks", "thank", "hello", "hi", "hey", "today",
        "tomorrow", "yesterday", "tonight", "week", "next", "last", "some", "any", "every", "all", "more", "most",
        "other", "such", "than", "then", "too", "now", "out", "up", "down", "off", "if", "because", "while",
        "let", "get", "got", "make", "made", "take", "took", "see", "saw", "seen", "look", "looks", "looking",
        "know", "think", "want", "need", "send", "sent", "meet", "meeting", "call", "later", "soon", "great",
        "good", "nice", "new", "old", "first", "final", "report", "review", "update", "updated", "schedule",
        "planning", "quarterly", "release", "deadline", "feedback", "fyi", "asap", "assistance", "office",
        "forget", "remember", "people", "thing", "things", "something", "anything", "nothing", "everyone",
        "work", "working", "said", "say", "tell", "told", "ask", "asked", "give", "go", "going", "come", "coming",
        "back", "well", "much", "many", "one", "two", "three", "time", "day", "year", "way", "still", "find",
        "contact", "question", "questions", "regarding", "further", "details", "support",
        "help", "sales", "order", "orders", "price", "prices", "customer", "customers", "account", "invoice",
        "attached", "below", "above", "best", "regards", "dear", "sincerely", "kindly",
    ];

    /// <summary>Common German words that are no English words.</summary>
    private static readonly HashSet<string> GermanWords =
    [
        "der", "die", "das", "dem", "den", "des", "ein", "eine", "einen", "einem", "einer", "eines", "und", "oder",
        "aber", "ist", "sind", "bin", "bist", "seid", "war", "waren", "wird", "werden", "wurde", "hat", "haben",
        "hatte", "ich", "du", "er", "sie", "es", "wir", "ihr", "mich", "dich", "sich", "uns", "euch", "mir", "dir",
        "ihm", "ihn", "ihnen", "mein", "dein", "sein", "unser", "nicht", "kein", "keine", "auch", "noch", "schon",
        "nur", "sehr", "mit", "von", "zu", "zum", "zur", "auf", "aus", "bei", "nach", "vor", "für", "über", "unter",
        "durch", "gegen", "ohne", "um", "im", "ins", "vom", "beim", "dass", "wenn", "weil", "ob", "als",
        "wie", "wo", "wer", "warum", "wann", "welche", "welcher", "dieser", "diese", "dieses", "jetzt", "heute",
        "morgen", "gestern", "bitte", "danke", "ja", "nein", "doch", "mal", "gut", "kann", "können", "muss",
        "müssen", "soll", "sollen", "wollen", "darf", "mehr", "viel", "viele", "alle", "alles", "nichts",
        "etwas", "hier", "dort", "da", "dann", "denn", "immer", "nie", "wieder", "gerne", "gern", "habe",
        "hast", "machen", "mache", "macht", "gehen", "geht", "kommen", "kommt", "sehen", "schicken",
        "schreiben", "später", "bis", "neue", "neuen", "wetter", "schön", "prüfe", "genehmigt",
    ];
}
