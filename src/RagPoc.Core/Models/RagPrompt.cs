using Microsoft.Extensions.AI;

namespace RagPoc.Core.Models;

/// <summary>The augmented prompt: instructions + retrieved context + the user's question.</summary>
public sealed record RagPrompt(string SystemPrompt, string UserPrompt, IReadOnlyList<RetrievedChunk> ContextChunks)
{
    /// <summary>Rough token estimate (~4 characters per token for English text). Good enough for a demo.</summary>
    public int EstimatedTokens => (SystemPrompt.Length + UserPrompt.Length) / 4;

    public IList<ChatMessage> ToChatMessages() =>
    [
        new(ChatRole.System, SystemPrompt),
        new(ChatRole.User, UserPrompt),
    ];
}

/// <summary>The full result of a non-streaming RAG run.</summary>
public sealed record RagAnswer(RetrievalResult Retrieval, RagPrompt Prompt, string Answer, TimeSpan GenerationDuration);
