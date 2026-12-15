using Blitztext.Core.Text;

namespace Blitztext.Core.AI;

/// <summary>What the AI step does with the transcript.</summary>
public enum RewritePurpose
{
    /// <summary>Writes new text from it: own modes like „Antworten“, meeting summaries.</summary>
    Generate,
    /// <summary>
    /// Edits what was said and never answers it: the built-in modes. The transcript goes to the
    /// model framed as material, and the result is checked (<see cref="RewriteGuard"/>).
    /// </summary>
    EditTranscript,
}

/// <summary>
/// Rewrites a transcript with an instruction through the provider the user connected:
/// a cloud provider with their own API key or a local server such as Ollama or LM Studio.
/// </summary>
public sealed class TextRewriter(AIClient client, IApiKeyStore keys, Func<AIProviderConfig?> config, Func<bool>? swissSpelling = null)
{
    public static string NoModelMessage =>
        "Für diesen Modus braucht Blitztext einen Modell-Anbieter: einen API-Key oder einen lokalen Server wie Ollama.";

    /// <summary>Whether the AI step can run.</summary>
    public bool CanRewrite => keys.IsConfigured(config());

    /// <summary>The connected provider when it runs on this PC; null for cloud providers or none.</summary>
    public AIProviderConfig? ProviderOnThisPc
    {
        get
        {
            var current = config();
            return current is { Provider: AIProvider.Custom } && keys.IsConfigured(current)
                && AIClient.IsAddressOnThisPc(current.EffectiveBaseUrl) ? current : null;
        }
    }

    /// <param name="dictationRules">Adds the rules for reading dictated speech (self-corrections, du/Sie).</param>
    /// <param name="purpose"><see cref="RewritePurpose.EditTranscript"/> for the built-in modes; a result that is no edit throws <see cref="NotEditedException"/>.</param>
    /// <param name="useSwissSpelling">Adds the Swiss spelling of the setting "Schreibweise"; meeting summaries add it themselves.</param>
    /// <param name="onlyOnThisPc">Refuses providers that are not on this PC (meetings never leave the device).</param>
    public async Task<string> RewriteAsync(
        string text,
        string instruction,
        CancellationToken cancellationToken = default,
        RewritePurpose purpose = RewritePurpose.Generate,
        bool dictationRules = true,
        bool useSwissSpelling = true,
        bool onlyOnThisPc = false)
    {
        var current = onlyOnThisPc ? ProviderOnThisPc : config();
        if (current is null || !keys.IsConfigured(current))
        {
            throw new AIClientException(NoModelMessage);
        }
        // Rules and frame follow the language of the dictation, like the mode instruction.
        var language = PromptLanguages.Of(text);
        var fullInstruction = dictationRules ? instruction + "\n\n" + ModePrompts.SpokenTranscriptRulesFor(language) : instruction;
        // Swiss spelling: the model is asked for it, and its answer gets the same step, so no
        // "ß" slips through. The rules sit right before the framing rule. Only German dictations.
        var swiss = useSwissSpelling && language == PromptLanguage.German && (swissSpelling?.Invoke() ?? false);
        fullInstruction = SwissSpelling.AddingRules(fullInstruction, swiss);
        var prompt = text;
        if (purpose == RewritePurpose.EditTranscript)
        {
            fullInstruction += "\n\n" + RewriteGuard.FramingRule(language);
            prompt = RewriteGuard.Framed(text, language);
        }

        var result = await client.CompleteAsync(fullInstruction, prompt, current, cancellationToken);
        var answer = result;
        if (purpose == RewritePurpose.EditTranscript)
        {
            answer = RewriteGuard.Unwrapped(result);
            if (RewriteGuard.ProblemIn(answer, text) is { } problem)
            {
                throw new NotEditedException(problem.Message());
            }
        }
        return swiss ? SwissSpelling.Apply(answer) : answer;
    }
}
