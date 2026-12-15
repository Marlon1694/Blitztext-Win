using System.Text;

namespace Blitztext.Core.Text;

/// <summary>
/// Drops text Whisper invents: subtitle credits from its training data ("Untertitel im
/// Auftrag des ZDF, 2021") and polite closings on silence ("Thank you.", "Vielen Dank.").
/// Whisper's no-speech probability is not reliable for these cases and Parakeet has none,
/// so Blitztext checks whether the recording holds a stretch loud enough and long enough to
/// be a word. Short live dictations without such a stretch are dropped before a model runs.
/// </summary>
public static class HallucinationFilter
{
    /// <summary>Credits and sign-offs that are never meant as dictation. Normalized, without years.</summary>
    public static readonly HashSet<string> Credits =
    [
        "untertitel im auftrag des zdf",
        "untertitel im auftrag des zdf für funk",
        "untertitelung im auftrag des zdf",
        "untertitelung des zdf",
        "untertitel des zdf",
        "untertitel der amara org community",
        "untertitel von der amara org community",
        "untertitel von amara org",
        "untertitel von stephanie geiges",
        "copyright wdr",
        "copyright swr",
        "vielen dank fürs zuschauen",
        "vielen dank für s zuschauen",
        "danke fürs zuschauen",
        "danke für s zuschauen",
        "abonniert den kanal",
        "bitte abonnieren",
        "abonniere meinen kanal",
        "subtitles by the amara org community",
        "subtitles by amara org",
        "thanks for watching",
        "thank you for watching",
        "thank you so much for watching",
        "please subscribe",
        "like and subscribe",
        "please like and subscribe",
    ];

    /// <summary>
    /// Short phrases people do say, so they only count as invented when the recording holds
    /// hardly any speech: Whisper writes them on a cough or a click that passes the speech check.
    /// </summary>
    public static readonly HashSet<string> DoubtfulPhrases =
    [
        "vielen dank", "danke", "danke schön", "dankeschön", "tschüss", "tschüs",
        "bis zum nächsten mal", "bis bald", "bis dann", "das war s", "ende",
        "thank you", "thanks", "thank you very much", "you", "bye", "bye bye",
        "okay", "ok", "ja", "hmm", "hm", "mhm",
        "musik", "music", "applaus", "applause", "lachen",
        "swr", "wdr", "zdf", "ard",
    ];

    /// <summary>
    /// What Whisper writes on a window of silence at the end of a dictation, in whatever
    /// language it detects there ("Продолжение следует..." is "to be continued"). Only dropped
    /// at the end of a transcript and only over a stretch without a word, see
    /// <see cref="IsInventedSegment"/>.
    /// </summary>
    public static readonly HashSet<string> SilencePhrases =
    [
        "продолжение следует", "to be continued", "fortsetzung folgt",
        "i think", "voilà", "e aí", "merci", "grazie", "gracias", "obrigado", "obrigada",
        "dank je", "takk", "thank you so much", "thank you very much for watching",
    ];

    /// <summary>
    /// Shorter than this, the longest run of speech is no word: a quick "Ja." is one run of
    /// about 0.2 s, a click, a chair or a mic bump gives one or two 30 ms frames.
    /// </summary>
    public const double MinimumVoicedSeconds = 0.15;

    /// <summary>Below this longest run, a doubtful phrase counts as invented.</summary>
    public const double DoubtfulBelowSeconds = 0.3;

    /// <summary>
    /// Only live dictations shorter than this are checked for speech before a model runs: an
    /// accidental shortcut. A longer recording may just be quiet (a whisper, a voice across
    /// the room), so it is not thrown away for lack of speech.
    /// </summary>
    public const double AccidentalRecordingSeconds = 3;

    /// <summary>True when the whole transcript is a credit.</summary>
    public static bool IsCredit(string text) => Credits.Contains(PhraseKey(text));

    /// <summary>True when no run of speech in the recording is long enough to be a word.</summary>
    public static bool HasNoSpeech(double longestVoicedRun) => longestVoicedRun < MinimumVoicedSeconds;

    /// <summary>
    /// True when the whole transcript is a credit, or a doubtful phrase on a recording with
    /// hardly any speech.
    /// </summary>
    public static bool IsInvented(string text, double longestVoicedRun)
    {
        var key = PhraseKey(text);
        if (key.Length == 0) return false;
        if (Credits.Contains(key)) return true;
        return longestVoicedRun < DoubtfulBelowSeconds && DoubtfulPhrases.Contains(key);
    }

    /// <summary>
    /// True for a Whisper segment at the end of a transcript that holds no word of the
    /// recording: no run of speech of <see cref="MinimumVoicedSeconds"/> under it, and its text
    /// is a credit, a doubtful or silence phrase, or punctuation alone. Anything else stays,
    /// even over silence: timestamps can be off, and a dropped sentence is worse than a kept phrase.
    /// </summary>
    public static bool IsInventedSegment(string text, double voicedSeconds)
    {
        if (voicedSeconds >= MinimumVoicedSeconds) return false;
        if (Normalized(text).Length == 0) return text.Trim().Length > 0;
        var key = PhraseKey(text);
        return Credits.Contains(key) || DoubtfulPhrases.Contains(key) || SilencePhrases.Contains(key);
    }

    /// <summary>
    /// What Whisper's text leaves for a dictation. Null on hardly any speech when the text is
    /// invented, which counts as a dictation without speech. A credit on a recording with
    /// speech leaves no text instead: someone spoke, so the recording is kept for another try.
    /// </summary>
    public static string? WhisperText(string text, double longestVoicedRun)
    {
        if (!IsInvented(text, longestVoicedRun)) return RemovingTrailingCredits(text);
        return longestVoicedRun < DoubtfulBelowSeconds ? null : "";
    }

    /// <summary>Longest run of speech in samples, see <see cref="VoicedRunMeter"/>.</summary>
    public static double LongestVoicedRun(ReadOnlySpan<float> samples, double sampleRate = 16_000)
    {
        var meter = new VoicedRunMeter(sampleRate);
        meter.Add(samples);
        return meter.LongestRun;
    }

    /// <summary>
    /// True for a live dictation that was an accidental shortcut: shorter than
    /// <see cref="AccidentalRecordingSeconds"/> and without a run of speech long enough to be a
    /// word. A longer one is never dropped, it may just be quiet.
    /// </summary>
    public static bool IsAccidentalRecording(ReadOnlySpan<float> samples, double sampleRate = 16_000) =>
        sampleRate > 0
        && samples.Length / sampleRate < AccidentalRecordingSeconds
        && HasNoSpeech(LongestVoicedRun(samples, sampleRate));

    /// <summary>
    /// Runs of speech in audio fed in pieces of any length: 30 ms frames, gaps of up to two
    /// frames (60 ms) bridged, so a plosive does not split a word.
    ///
    /// A frame is speech above about -40 dBFS, or, when that is lower, 15 dB above the noise
    /// floor of the recording (its quietest tenth of frames), so speech at a low input volume
    /// still counts while a steady fan or hum stays within a few dB of its floor. Never below
    /// -60 dBFS, so digital silence and dither are no speech.
    /// </summary>
    public sealed class VoicedRunMeter
    {
        public const float LoudLevel = 0.01f;
        public const float AboveNoiseFloor = 5.62f;
        public const float QuietestLevel = 0.001f;

        private readonly double _sampleRate;
        private readonly int _frameLength;
        private float _frameEnergy;
        private int _frameFill;
        private readonly List<float> _levels = [];

        public VoicedRunMeter(double sampleRate)
        {
            _sampleRate = sampleRate;
            _frameLength = Math.Max(1, (int)(sampleRate * 0.03));
        }

        /// <summary>Seconds of the longest run so far, including one still going on.</summary>
        public double LongestRun => LongestRunIn(_levels, SpeechLevel(_levels)) * _frameLength / _sampleRate;

        public void Add(ReadOnlySpan<float> samples)
        {
            foreach (var sample in samples)
            {
                _frameEnergy += sample * sample;
                _frameFill++;
                if (_frameFill == _frameLength)
                {
                    _levels.Add(MathF.Sqrt(_frameEnergy / _frameLength));
                    _frameEnergy = 0;
                    _frameFill = 0;
                }
            }
        }

        /// <summary>The RMS a frame must exceed to count as speech.</summary>
        public static float SpeechLevel(IReadOnlyList<float> levels)
        {
            if (levels.Count == 0) return LoudLevel;
            var sorted = levels.ToArray();
            Array.Sort(sorted);
            var noiseFloor = sorted[levels.Count / 10];
            return Math.Min(LoudLevel, Math.Max(noiseFloor * AboveNoiseFloor, QuietestLevel));
        }

        /// <summary>Frames in the longest run above <paramref name="level"/>.</summary>
        public static int LongestRunIn(IReadOnlyList<float> levels, float level)
        {
            var longest = 0;
            int? runStart = null;
            var lastVoiced = 0;
            for (var index = 0; index < levels.Count; index++)
            {
                if (levels[index] > level)
                {
                    runStart ??= index;
                    lastVoiced = index;
                }
                else if (runStart is { } start && index - lastVoiced > 2)
                {
                    longest = Math.Max(longest, lastVoiced - start + 1);
                    runStart = null;
                }
            }
            if (runStart is { } open) longest = Math.Max(longest, lastVoiced - open + 1);
            return longest;
        }
    }

    /// <summary>
    /// Removes credits at the end of a transcript ("... bis morgen. Untertitel im Auftrag
    /// des ZDF, 2021."). Works on any engine's text, so Parakeet output is covered too.
    /// </summary>
    public static string RemovingTrailingCredits(string text)
    {
        var result = text.Trim();
        while (TrailingCreditStart(result) is { } cut)
        {
            result = result[..cut].Trim();
        }
        return result;
    }

    /// <summary>Start of the last one to three sentences when together they are a credit.</summary>
    private static int? TrailingCreditStart(string text)
    {
        if (text.Length == 0) return null;
        var starts = SentenceStarts(text);
        foreach (var start in starts.Skip(Math.Max(0, starts.Count - 3)).Reverse())
        {
            if (Credits.Contains(PhraseKey(text[start..]))) return start;
        }
        return null;
    }

    /// <summary>
    /// Index 0 and every position after ".", "!", "?" or "…" plus whitespace, or after a
    /// line break. "Amara.org" stays one sentence.
    /// </summary>
    private static List<int> SentenceStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            var next = index + 1;
            if (TextChars.IsNewline(character) && next < text.Length)
            {
                // "\r\n" is one line break.
                if (character == '\r' && text[next] == '\n') continue;
                starts.Add(next);
            }
            else if (".!?…".Contains(character) && next < text.Length && char.IsWhiteSpace(text[next]))
            {
                starts.Add(next);
            }
        }
        return starts;
    }

    /// <summary>Lowercased letters and digits, everything else becomes a single space.</summary>
    public static string Normalized(string text)
    {
        var result = new StringBuilder(text.Length);
        var pendingSpace = false;
        var lower = text.ToLowerInvariant();
        for (var index = 0; index < lower.Length; index++)
        {
            var c = lower[index];
            if (char.IsLetterOrDigit(c) || char.IsNumber(c) || (char.IsSurrogate(c) && char.IsLetterOrDigit(lower, index)))
            {
                if (pendingSpace && result.Length > 0) result.Append(' ');
                result.Append(c);
                pendingSpace = false;
            }
            else if (result.Length > 0 && TextChars.IsMark(c))
            {
                result.Append(c);
            }
            else
            {
                pendingSpace = true;
            }
        }
        return result.ToString();
    }

    /// <summary>Like <see cref="Normalized"/>, without numbers, so "ZDF, 2021" and "ZDF 2017" match "zdf".</summary>
    public static string PhraseKey(string text) =>
        string.Join(' ', Normalized(text)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(part => !part.All(char.IsNumber)));
}
