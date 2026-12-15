using System.Text.Json;
using System.Text.Json.Serialization;
using Blitztext.Core.Text;

namespace Blitztext.Core.Tests;

/// <summary>
/// Runs the text-rule fixtures of the macOS app (shared/text-rules in the original repository,
/// copied to Fixtures/text-rules), so both apps write dictations the same way. To update: copy
/// the folder again and run the tests.
/// </summary>
public class TextRuleFixtureTests
{
    public sealed record Example(string Input, string Expected);

    public sealed record Replacement(string Spoken, string Written);

    public sealed record FixtureGroup
    {
        public string Group { get; init; } = "";
        public string Rule { get; init; } = "";
        public List<Example> Cases { get; init; } = [];
        public string? Language { get; init; }
        public List<string>? Terms { get; init; }
        public List<string>? Dictionary { get; init; }
        public bool? CorrectTerms { get; init; }
        public bool? RemoveFillers { get; init; }
        public List<Replacement>? Replacements { get; init; }
        public string? Before { get; init; }
        public string? After { get; init; }
        public string? Selection { get; init; }
        public bool? Swiss { get; init; }

        public string Apply(string input)
        {
            var processor = new TranscriptPostProcessor
            {
                CustomTerms = Terms ?? [],
                Replacements = (Replacements ?? []).Select(r => new TermReplacement(r.Spoken, r.Written)).ToList(),
                CorrectCustomTerms = CorrectTerms ?? true,
                RemoveFillerWords = RemoveFillers ?? true,
                Language = Language ?? "de",
                IsDictionaryWord = w => Dictionary?.Contains(w.ToLowerInvariant()) ?? false,
                SwissSpelling = Swiss ?? false,
            };
            switch (Rule)
            {
                case "pipeline": return processor.Process(input);
                case "numbers": return SpokenNumbers.Format(input, processor.Language);
                case "time": return SpokenTime.Format(input, processor.Language);
                case "email": return SpokenEmailAddress.Format(input);
                case "swiss": return SwissSpelling.Apply(input);
                case "terms": return TranscriptPostProcessor.ApplyCustomTerms(input, processor.CustomTerms, processor.CorrectionThreshold);
                case "stutters": return TranscriptPostProcessor.CollapseStutters(input);
                case "language": return TranscriptPostProcessor.ResolvedLanguage(processor.Language, input);
                case "fit": return InsertionFitter.Fit(input, Before ?? "", After ?? "");
                case "appendSpace":
                case "fitAndAppend":
                    var fitted = Rule == "fitAndAppend" ? InsertionFitter.Fit(input, Before ?? "", After ?? "") : input;
                    return InsertionFitter.AppendingSpaceAtFieldEnd(fitted, Before, Selection ?? "", After ?? "");
                case "paragraphs": return TranscriptParagraphService.Format(input, processor.Language);
                default: throw new InvalidOperationException($"Unknown rule {Rule}");
            }
        }
    }

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    internal static string FixturePath(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "text-rules", "fixtures", name + ".json");

    public static TheoryData<string> Files =>
    [
        "TranscriptPostProcessor", "SpokenNumbers", "SpokenTime", "SpokenEmailAddress", "SwissSpelling",
        "Language", "InsertionFitter", "TranscriptParagraphService",
    ];

    [Theory]
    [MemberData(nameof(Files))]
    public void FixturesPass(string name)
    {
        var groups = JsonSerializer.Deserialize<List<FixtureGroup>>(File.ReadAllText(FixturePath(name)), JsonOptions)!;
        Assert.NotEmpty(groups);
        var failures = new List<string>();
        var total = 0;
        foreach (var group in groups)
        {
            Assert.NotEmpty(group.Cases);
            foreach (var example in group.Cases)
            {
                total++;
                var actual = group.Apply(example.Input);
                if (actual != example.Expected)
                {
                    failures.Add($"[{group.Group}] {example.Input}\n    expected: {example.Expected}\n    actual:   {actual}");
                }
            }
        }
        Assert.True(failures.Count == 0, $"{failures.Count} of {total} cases fail in {name}:\n" + string.Join("\n", failures));
    }
}
