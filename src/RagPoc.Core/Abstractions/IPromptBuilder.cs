using RagPoc.Core.Models;

namespace RagPoc.Core.Abstractions;

/// <summary>Builds the augmented prompt that grounds the LLM in the retrieved context.</summary>
public interface IPromptBuilder
{
    RagPrompt Build(string question, IReadOnlyList<RetrievedChunk> contextChunks);
}
