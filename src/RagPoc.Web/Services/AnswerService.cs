using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using RagPoc.Core.Abstractions;
using RagPoc.Core.Models;
using RagPoc.Core.Options;
using RagPoc.Core.Prompting;

namespace RagPoc.Web.Services;

/// <summary>The retrieved passages and the grounded prompt for one question.</summary>
/// <param name="Search">The search that found the passages (its hits may include passages that were not used).</param>
/// <param name="Prompt">The prompt; its <see cref="RagPrompt.ContextChunks"/> are the passages, numbered [1], [2], … in order.</param>
public sealed record AnswerPreparation(SearchResponse Search, RagPrompt Prompt)
{
    /// <summary>What the answer may cite and link to.</summary>
    public AnswerSources Sources { get; } = AnswerSources.From(Prompt.ContextChunks);

    /// <summary>False when no passage was found: the not-found answer is given without calling the model.</summary>
    public bool CallsModel => Prompt.ContextChunks.Count > 0;
}

/// <summary>
/// RAG for the demo portal: the same Augment → Generate steps as the learning pipeline, but retrieval uses
/// hybrid search (BM25 + vectors), which finds the right passages far more reliably than vectors alone.
/// </summary>
public sealed partial class AnswerService(IHybridSearchService search, IRagPipeline pipeline, IOptions<UsageLimitOptions> limits)
{
    /// <summary>How many passages are given to the model.</summary>
    public const int PassageCount = 5;

    public async Task<AnswerPreparation> PrepareAsync(string question, IReadOnlySet<Guid>? documentIds, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);

        // The UI checks this too; checked again here because every question is sent to the model.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(question.Length, limits.Value.MaxQuestionLength, nameof(question));

        // A few extra results, so a passage that repeats an earlier one word for word (the same document uploaded under
        // two names) can be skipped instead of taking a second slot with the same information.
        var response = await search.SearchAsync(
            new SearchRequest(question) { TopK = PassageCount * 2, DocumentIds = documentIds }, cancellationToken);

        var passages = response.Hits
            .DistinctBy(hit => Normalize(hit.Chunk.Text))
            .Take(PassageCount)
            .Select((hit, index) => new RetrievedChunk(hit.Chunk, hit.Relevance, index + 1, PassedThreshold: true))
            .ToList();

        // The model always answers the question exactly as asked. A spelling correction only decides which passages are
        // retrieved (and only when the question as typed found none); it never changes what the model is asked.
        var asked = question.Trim();
        var retrieval = new RetrievalResult(
            asked, response.QueryEmbedding, passages, new RetrievalOptions { TopK = PassageCount, MinScore = 0f },
            TimeSpan.Zero, response.Duration);

        return new AnswerPreparation(response, pipeline.BuildPrompt(asked, retrieval));
    }

    /// <summary>
    /// Streams the answer. When no passage was found the answer is already known, so the model is not called: that saves
    /// time and tokens, and the refusal no longer depends on the model following its instructions.
    /// </summary>
    public async IAsyncEnumerable<ChatResponseUpdate> StreamAsync(
        AnswerPreparation preparation,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preparation);

        if (!preparation.CallsModel)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, RagPromptFormat.NotFoundAnswer);
            yield break;
        }

        await foreach (var update in pipeline.GenerateStreamingAsync(preparation.Prompt, cancellationToken))
        {
            yield return update;
        }
    }

    private static string Normalize(string text) => Whitespace().Replace(text, " ").Trim().ToLowerInvariant();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
