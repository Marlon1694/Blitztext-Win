using System.Text.Json;
using Blitztext.Core.Text;

namespace Blitztext.Core.Tests;

/// <summary>
/// Ported from the macOS app's WhisperSilenceTests and the recognition fixtures shared with it
/// (Fixtures/text-rules/fixtures/recognition).
/// </summary>
public class WhisperSilenceTests
{
    private const double Rate = 16_000;
    private static readonly double Edge = SilenceTrimmer.Margin + SilenceTrimmer.EdgeSilence;
    private readonly Random _random = new(11);

    private float[] Noise(double seconds, float level = 0.003f) =>
        Enumerable.Range(0, (int)(seconds * Rate)).Select(_ => (float)(_random.NextDouble() * 2 - 1) * level).ToArray();

    private static float[] Speech(double seconds, float level = 0.2f) =>
        Enumerable.Range(0, (int)(seconds * Rate)).Select(i => (float)Math.Sin(i / 8.0) * level).ToArray();

    private static double Seconds(float[] samples) => samples.Length / Rate;

    private static float[] Join(params float[][] parts) => parts.SelectMany(part => part).ToArray();

    [Fact]
    public void CutsSilenceAfterTheLastWord()
    {
        var recording = Join(Noise(0.3), Speech(2), Noise(3));
        var trimmed = SilenceTrimmer.Trimmed(recording);
        Assert.Equal(0.3 + 2 + Edge, Seconds(trimmed), 0.04);
        Assert.True(Edge < 1);
        Assert.Equal(HallucinationFilter.LongestVoicedRun(recording), HallucinationFilter.LongestVoicedRun(trimmed), 0.031);
    }

    [Fact]
    public void CutsSilenceBeforeTheFirstWord()
    {
        var trimmed = SilenceTrimmer.Trimmed(Join(Noise(3), Speech(2), Noise(0.3)));
        Assert.Equal(Edge + 2 + 0.3, Seconds(trimmed), 0.04);
    }

    [Fact]
    public void KeepsPausesBetweenWords()
    {
        var recording = Join(Speech(1), Noise(3), Speech(1), Noise(4), Speech(1));
        Assert.Equal(recording, SilenceTrimmer.Trimmed(recording));
    }

    [Fact]
    public void CutsAClickAfterTheDictation()
    {
        var click = Enumerable.Repeat(0.5f, 960).ToArray();
        var recording = Join(Speech(2), Noise(2), click, Noise(1));
        Assert.Equal(2 + Edge, Seconds(SilenceTrimmer.Trimmed(recording)), 0.04);
    }

    [Fact]
    public void KeepsQuietSpeech()
    {
        var recording = Join(Noise(0.3, 0.0005f), Speech(2, 0.006f), Noise(3, 0.0005f));
        var trimmed = SilenceTrimmer.Trimmed(recording);
        Assert.Equal(0.3 + 2 + Edge, Seconds(trimmed), 0.04);
        Assert.True(HallucinationFilter.LongestVoicedRun(trimmed) > 1.9);
    }

    [Fact]
    public void KeepsAWhisperedLastWord()
    {
        var recording = Join(Speech(2), Noise(3), Speech(0.3, 0.01f), Noise(2));
        Assert.Equal(2 + 3 + 0.3 + Edge, Seconds(SilenceTrimmer.Trimmed(recording)), 0.04);
    }

    [Fact]
    public void PadsShortAudio()
    {
        var trimmed = SilenceTrimmer.Trimmed(Join(Noise(0.1), Speech(0.4), Noise(0.1)));
        Assert.Equal(SilenceTrimmer.ShortestAudio, Seconds(trimmed), 0.001);
    }

    [Fact]
    public void ShortTapsWithoutSpeechAreAccidental()
    {
        var click = Enumerable.Repeat(0.5f, 960).ToArray();
        Assert.True(HallucinationFilter.IsAccidentalRecording(Join(Noise(1), click, Noise(1))));
        Assert.False(HallucinationFilter.IsAccidentalRecording(Join(Noise(0.5), Speech(0.3), Noise(0.5))));
        // A longer recording may just be quiet: never dropped before the model runs.
        Assert.False(HallucinationFilter.IsAccidentalRecording(Noise(4)));
    }

    [Fact]
    public void InventedSegmentNeedsAKnownPhraseOverSilence()
    {
        Assert.True(HallucinationFilter.IsInventedSegment(" Thank you.", 0));
        Assert.True(HallucinationFilter.IsInventedSegment(" Vielen Dank.", 0.1));
        Assert.True(HallucinationFilter.IsInventedSegment(" Продолжение следует...", 0));
        Assert.True(HallucinationFilter.IsInventedSegment(" ...", 0));
        Assert.True(HallucinationFilter.IsInventedSegment(" Untertitel im Auftrag des ZDF, 2021", 0));
        Assert.False(HallucinationFilter.IsInventedSegment(" Vielen Dank.", 0.4));
        Assert.False(HallucinationFilter.IsInventedSegment(" Bitte schick mir die Unterlagen.", 0));
        Assert.False(HallucinationFilter.IsInventedSegment(" 2.", 0));
        Assert.False(HallucinationFilter.IsInventedSegment("", 0));
    }

    [Fact]
    public void KeepsEverythingWithoutSegments() =>
        Assert.Empty(WhisperOutput.WithoutInventedEnding([], [], 0.01f));

    private float[] Recording(double[][] regions, double duration)
    {
        var samples = Noise(duration);
        foreach (var region in regions)
        {
            for (var index = (int)(region[0] * Rate); index < Math.Min(samples.Length, (int)(region[1] * Rate)); index++)
            {
                samples[index] = (float)Math.Sin(index / 8.0) * 0.2f;
            }
        }
        return samples;
    }

    [Fact]
    public void AnEmptySegmentDoesNotShieldAnInventedOne()
    {
        var levels = SilenceTrimmer.FrameLevels(Recording([[0.3, 2.5]], 6), 480);
        WhisperOutput.Segment[] segments =
        [
            new(" Ich habe heute mit dem Team gesprochen.", 0, 2.3, 0),
            new(" Thank you.", 2.3, 5, 36_800),
            new("", 5, 6, 36_800),
        ];
        var kept = WhisperOutput.WithoutInventedEnding(segments, levels, HallucinationFilter.VoicedRunMeter.SpeechLevel(levels));
        Assert.Equal(" Ich habe heute mit dem Team gesprochen.", WhisperOutput.Text(kept));
    }

    private sealed record SegmentCase(string Text, double Start, double End, int Window);
    private sealed record EndingCase(string Name, double[][] Speech, double Duration, List<SegmentCase> Segments, string Expected);
    private sealed record LowercaseCase(string Name, string First, string? Start, string? Retry, bool? Accepted);
    private sealed record EndingFixture(List<EndingCase> Endings, List<LowercaseCase> Lowercase);

    private static EndingFixture LoadEndings() =>
        JsonSerializer.Deserialize<EndingFixture>(
            File.ReadAllText(TextRuleFixtureTests.FixturePath("recognition/whisper-ending")),
            TextRuleFixtureTests.JsonOptions)!;

    [Fact]
    public void DropsOnlyInventedSegmentsAtTheEnd()
    {
        var cases = LoadEndings().Endings;
        Assert.NotEmpty(cases);
        foreach (var example in cases)
        {
            var levels = SilenceTrimmer.FrameLevels(Recording(example.Speech, example.Duration), 480);
            var segments = example.Segments.Select(s => new WhisperOutput.Segment(s.Text, s.Start, s.End, s.Window)).ToList();
            var kept = WhisperOutput.WithoutInventedEnding(segments, levels, HallucinationFilter.VoicedRunMeter.SpeechLevel(levels));
            Assert.True(example.Expected == WhisperOutput.Text(kept), $"{example.Name}: \"{WhisperOutput.Text(kept)}\"");
        }
    }

    [Fact]
    public void SpotsTheLowercaseStyle()
    {
        var cases = LoadEndings().Lowercase;
        Assert.NotEmpty(cases);
        foreach (var example in cases)
        {
            Assert.True(example.Start == WhisperOutput.CapitalizedStart(example.First), example.Name);
            if (example.Retry is { } retry && example.Accepted is { } accepted)
            {
                Assert.True(accepted == WhisperOutput.IsCasedRetry(retry, example.First), example.Name);
            }
        }
    }

    private sealed record CleanupCase(string Rule, string Input, double? VoicedSeconds, bool? Flag, string? Expected);

    [Fact]
    public void CleanupFixturesPass()
    {
        var cases = JsonSerializer.Deserialize<List<CleanupCase>>(
            File.ReadAllText(TextRuleFixtureTests.FixturePath("recognition/cleanup")), TextRuleFixtureTests.JsonOptions)!;
        Assert.NotEmpty(cases);
        foreach (var example in cases)
        {
            var label = $"{example.Rule}: {example.Input}";
            switch (example.Rule)
            {
                case "isCredit":
                    Assert.True(example.Flag == HallucinationFilter.IsCredit(example.Input), label);
                    break;
                case "isInvented":
                    Assert.True(example.Flag == HallucinationFilter.IsInvented(example.Input, example.VoicedSeconds ?? 0), label);
                    break;
                case "whisperText":
                    Assert.True(example.Expected == HallucinationFilter.WhisperText(example.Input, example.VoicedSeconds ?? 0), label);
                    break;
                case "removingTrailingCredits":
                    Assert.True(example.Expected == HallucinationFilter.RemovingTrailingCredits(example.Input), label);
                    break;
                default:
                    Assert.Fail("Unknown rule " + example.Rule);
                    break;
            }
        }
    }
}
