namespace RagPoc.Core.Options;

/// <summary>Limits on the augmented prompt, so it always fits the chat model's context window.</summary>
public sealed record PromptOptions
{
    public const int DefaultMaxPromptTokens = 6000;

    /// <summary>
    /// The most tokens the prompt (instructions + passages + question) may use, by the estimate in
    /// <see cref="Models.RagPrompt.EstimateTokens(int)"/>. Passages are added in rank order until the next one would not
    /// fit; it and every passage after it are left out of the prompt and reported (a best passage that is too long on its
    /// own is shortened instead). 0 turns the limit off; a negative value is a configuration error and is rejected.
    /// The AI provider sets this from its context window (see <c>AddRagAiProviders</c>), and the app checks at startup
    /// that it can hold the instructions, the longest allowed question and a passage.
    /// </summary>
    public int MaxPromptTokens { get; set; } = DefaultMaxPromptTokens;
}
