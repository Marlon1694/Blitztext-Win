namespace Blitztext.Core.Text;

/// <summary>
/// Cuts the silence before the first and after the last sound of a recording before Whisper
/// decodes it.
///
/// On a dictation that ends in two or three seconds of silence (a thinking pause before
/// letting go of the shortcut) Whisper may decode a window of nothing but silence and write
/// "Thank you.", "Vielen Dank." or "Продолжение следует...", or repeat a sentence. Pauses
/// between words stay as they are: shortening them made the model write all lowercase.
///
/// Nothing that might be a word is cut: the edges are the first and the last stretch of sound
/// (9 dB above the noise floor) as long as a short word, so a whispered last word after a
/// pause stays, and only a click or a bump goes with the silence around it. A recording
/// without a stretch loud enough for a word by the speech check stays as it is.
/// Ported from the macOS app's SilenceTrimmer.
/// </summary>
public static class SilenceTrimmer
{
    /// <summary>Most silence kept before the first and after the last sound, on top of <see cref="Margin"/>.</summary>
    public const double EdgeSilence = 0.4;
    /// <summary>Kept beyond the first and the last frame with sound, so soft beginnings and endings stay.</summary>
    public const double Margin = 0.25;
    /// <summary>A frame counts as sound 9 dB above the noise floor, lower than the speech check (15 dB).</summary>
    public const float AboveNoiseFloor = 2.82f;
    /// <summary>Fade where the audio was cut, so the cut never clicks.</summary>
    public const double FadeSeconds = 0.005;
    /// <summary>Shorter audio gets silence in front: Whisper decodes nothing from very short audio.</summary>
    public const double ShortestAudio = 1.5;
    public const double FrameSeconds = 0.03;

    public static int FrameLength(double sampleRate) => Math.Max(1, (int)(sampleRate * FrameSeconds));

    /// <summary>The recording without the silence at its edges, at least <see cref="ShortestAudio"/> long.</summary>
    public static float[] Trimmed(float[] samples, IReadOnlyList<float>? levels = null, double sampleRate = 16_000)
    {
        var frameLength = FrameLength(sampleRate);
        levels ??= FrameLevels(samples, frameLength);
        var result = samples;
        if (KeptFrames(levels, (double)frameLength / sampleRate) is { } frames)
        {
            var start = frames.Start * frameLength;
            // The few samples after the last whole frame go with it.
            var end = frames.End == levels.Count ? samples.Length : frames.End * frameLength;
            if (start > 0 || end < samples.Length)
            {
                result = samples[start..end];
                var fade = Math.Min(Math.Max(1, (int)(sampleRate * FadeSeconds)), result.Length / 2);
                for (var step = 0; step < fade; step++)
                {
                    var gain = (float)step / fade;
                    if (start > 0) result[step] *= gain;
                    if (end < samples.Length) result[result.Length - 1 - step] *= gain;
                }
            }
        }
        var shortest = (int)(sampleRate * ShortestAudio);
        if (result.Length > 0 && result.Length < shortest)
        {
            var padded = new float[shortest];
            Array.Copy(result, 0, padded, shortest - result.Length, result.Length);
            result = padded;
        }
        return result;
    }

    /// <summary>The frames to keep, or null when nothing is to be cut: no stretch of sound holds a word.</summary>
    public static (int Start, int End)? KeptFrames(IReadOnlyList<float> levels, double frameSeconds)
    {
        if (levels.Count == 0) return null;
        var speech = HallucinationFilter.VoicedRunMeter.SpeechLevel(levels);
        var wordFrames = (int)Math.Ceiling(HallucinationFilter.MinimumVoicedSeconds / frameSeconds);
        if (HallucinationFilter.VoicedRunMeter.LongestRunIn(levels, speech) < wordFrames) return null;
        var sounds = SoundRuns(levels, SoundLevel(levels, speech)).Where(run => run.End - run.Start >= wordFrames).ToList();
        if (sounds.Count == 0) return null;
        var edge = (int)Math.Round((Margin + EdgeSilence) / frameSeconds, MidpointRounding.AwayFromZero);
        return (Math.Max(0, sounds[0].Start - edge), Math.Min(levels.Count, sounds[^1].End + edge));
    }

    /// <summary>RMS of every whole frame.</summary>
    public static float[] FrameLevels(ReadOnlySpan<float> samples, int frameLength)
    {
        var count = samples.Length / frameLength;
        var levels = new float[count];
        for (var frame = 0; frame < count; frame++)
        {
            float energy = 0;
            var start = frame * frameLength;
            for (var index = start; index < start + frameLength; index++) energy += samples[index] * samples[index];
            levels[frame] = MathF.Sqrt(energy / frameLength);
        }
        return levels;
    }

    /// <summary>9 dB above the noise floor, never below -60 dBFS and never above the speech level.</summary>
    public static float SoundLevel(IReadOnlyList<float> levels, float speechLevel)
    {
        var sorted = levels.ToArray();
        Array.Sort(sorted);
        var noiseFloor = sorted[levels.Count / 10];
        return Math.Min(speechLevel, Math.Max(noiseFloor * AboveNoiseFloor, HallucinationFilter.VoicedRunMeter.QuietestLevel));
    }

    /// <summary>Runs of frames above <paramref name="level"/> (end exclusive), gaps of up to two frames bridged.</summary>
    public static List<(int Start, int End)> SoundRuns(IReadOnlyList<float> levels, float level)
    {
        var runs = new List<(int, int)>();
        int? runStart = null;
        var lastSound = 0;
        for (var index = 0; index < levels.Count; index++)
        {
            if (levels[index] > level)
            {
                runStart ??= index;
                lastSound = index;
            }
            else if (runStart is { } start && index - lastSound > 2)
            {
                runs.Add((start, lastSound + 1));
                runStart = null;
            }
        }
        if (runStart is { } open) runs.Add((open, lastSound + 1));
        return runs;
    }
}
