using Microsoft.Extensions.AI;

namespace RagPoc.Core.Models;

/// <summary>The augmented prompt: instructions + retrieved context + the user's question.</summary>
/// <param name="ContextChunks">The passages in the prompt, in order: passage [n] is <c>ContextChunks[n - 1]</c>.</param>
public sealed record RagPrompt(string SystemPrompt, string UserPrompt, IReadOnlyList<RetrievedChunk> ContextChunks)
{
    /// <summary>
    /// English text averages about 4 characters per token (measured: 4.3–5 for the sample documents with qwen3.5).
    /// Other languages, numbers and code use more tokens per character, so token budgets keep a safety margin.
    /// </summary>
    public const double CharactersPerToken = 4.0;

    /// <summary>Retrieved passages that were left out because they did not fit in <see cref="MaxPromptTokens"/>.</summary>
    public IReadOnlyList<RetrievedChunk> DroppedChunks { get; init; } = [];

    /// <summary>
    /// The passage that was cut to fit <see cref="MaxPromptTokens"/>, or null. Only the first (best) passage is ever
    /// shortened, when even it alone is too long for the budget.
    /// </summary>
    public RetrievedChunk? ShortenedChunk { get; init; }

    /// <summary>The token budget the prompt was built for (0 = no limit).</summary>
    public int MaxPromptTokens { get; init; }

    /// <summary>Rough token count of the whole prompt.</summary>
    public int EstimatedTokens => EstimateTokens(SystemPrompt.Length) + EstimateTokens(UserPrompt.Length);

    /// <summary>Rough token count of a text of the given length.</summary>
    public static int EstimateTokens(int characters) => (int)Math.Ceiling(characters / CharactersPerToken);

    public IList<ChatMessage> ToChatMessages() =>
    [
        new(ChatRole.System, SystemPrompt),
        new(ChatRole.User, UserPrompt),
    ];
}

/// <summary>The full result of a non-streaming RAG run.</summary>
public sealed record RagAnswer(RetrievalResult Retrieval, RagPrompt Prompt, string Answer, TimeSpan GenerationDuration);
