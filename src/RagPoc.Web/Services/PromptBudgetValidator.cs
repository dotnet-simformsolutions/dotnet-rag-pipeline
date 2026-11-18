using Microsoft.Extensions.Options;
using RagPoc.Core.Options;
using RagPoc.Core.Prompting;

namespace RagPoc.Web.Services;

/// <summary>
/// Checks the prompt budget against what every prompt must hold: the instructions, the longest question the app
/// accepts (<see cref="UsageLimitOptions.MaxQuestionLength"/>) and at least one passage. With a smaller budget no passage
/// would ever fit, and every question would get "not found" although the documents contain the answer.
/// Runs at startup in the web app (ValidateOnStart), and on first use elsewhere (evaluation tool, tests).
/// </summary>
public sealed class PromptBudgetValidator(IOptions<UsageLimitOptions> limits) : IValidateOptions<PromptOptions>
{
    public ValidateOptionsResult Validate(string? name, PromptOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.MaxPromptTokens < 0)
        {
            return ValidateOptionsResult.Fail(
                $"The prompt budget is {options.MaxPromptTokens} tokens; it must be 0 (no limit) or positive. " +
                "Check AI:Ollama:ContextWindow and AI:Ollama:MaxOutputTokens, or AI:Anthropic:MaxPromptTokens.");
        }

        var minimum = RagPromptBuilder.MinimumBudget(limits.Value.MaxQuestionLength);
        if (options.MaxPromptTokens > 0 && options.MaxPromptTokens < minimum)
        {
            return ValidateOptionsResult.Fail(
                $"The prompt budget of {options.MaxPromptTokens} tokens can't hold the instructions, a question of up to " +
                $"{limits.Value.MaxQuestionLength} characters (Rag:Limits:MaxQuestionLength) and a passage: it needs at least " +
                $"{minimum}. With Ollama the budget is 75% of AI:Ollama:ContextWindow minus AI:Ollama:MaxOutputTokens; raise the " +
                "context window or lower the answer length.");
        }

        return ValidateOptionsResult.Success;
    }
}
