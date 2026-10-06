using Microsoft.Extensions.AI;
using RagPoc.Core.Models;
using RagPoc.Core.Options;

namespace RagPoc.Core.Abstractions;

/// <summary>
/// The query half of RAG: Retrieve → Augment → Generate.
/// Each step is exposed separately so the UI can visualise them one by one;
/// <see cref="AskAsync"/> runs all of them in one call.
/// </summary>
public interface IRagPipeline
{
    /// <summary>Step 1: embed the question and find the most similar chunks.</summary>
    Task<RetrievalResult> RetrieveAsync(string question, RetrievalOptions options, CancellationToken cancellationToken = default);

    /// <summary>Step 2: build the augmented prompt from the relevant chunks.</summary>
    RagPrompt BuildPrompt(string question, RetrievalResult retrieval);

    /// <summary>Step 3: stream the LLM's grounded answer.</summary>
    IAsyncEnumerable<ChatResponseUpdate> GenerateStreamingAsync(RagPrompt prompt, CancellationToken cancellationToken = default);

    /// <summary>Runs the full pipeline without streaming.</summary>
    Task<RagAnswer> AskAsync(string question, RetrievalOptions options, CancellationToken cancellationToken = default);
}
