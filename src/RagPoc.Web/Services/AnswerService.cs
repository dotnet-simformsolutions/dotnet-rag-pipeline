using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using RagPoc.Core.Abstractions;
using RagPoc.Core.Models;
using RagPoc.Core.Options;

namespace RagPoc.Web.Services;

/// <summary>The retrieved passages and the grounded prompt for one question.</summary>
public sealed record AnswerPreparation(SearchResponse Search, RagPrompt Prompt);

/// <summary>
/// RAG for the demo portal: the same Augment → Generate steps as the learning pipeline, but retrieval uses
/// hybrid search (BM25 + vectors), which finds the right passages far more reliably than vectors alone.
/// </summary>
public sealed class AnswerService(IHybridSearchService search, IRagPipeline pipeline, IOptions<UsageLimitOptions> limits)
{
    /// <summary>How many passages are given to the model.</summary>
    public const int PassageCount = 5;

    public async Task<AnswerPreparation> PrepareAsync(string question, IReadOnlySet<Guid>? documentIds, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);

        // The UI checks this too; checked again here because every question is sent to the model.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(question.Length, limits.Value.MaxQuestionLength, nameof(question));

        var response = await search.SearchAsync(
            new SearchRequest(question) { TopK = PassageCount, DocumentIds = documentIds }, cancellationToken);

        // When a typo was auto-corrected, ask the model the corrected question too.
        var effectiveQuestion = response.CorrectedFrom is null ? question.Trim() : response.Parsed.Raw;

        var passages = response.Hits
            .Select(hit => new RetrievedChunk(hit.Chunk, hit.Relevance, hit.Rank, PassedThreshold: true))
            .ToList();
        var retrieval = new RetrievalResult(
            effectiveQuestion, response.QueryEmbedding, passages, new RetrievalOptions { TopK = PassageCount, MinScore = 0f },
            TimeSpan.Zero, response.Duration);

        return new AnswerPreparation(response, pipeline.BuildPrompt(effectiveQuestion, retrieval));
    }

    public IAsyncEnumerable<ChatResponseUpdate> StreamAsync(RagPrompt prompt, CancellationToken cancellationToken = default) =>
        pipeline.GenerateStreamingAsync(prompt, cancellationToken);
}
