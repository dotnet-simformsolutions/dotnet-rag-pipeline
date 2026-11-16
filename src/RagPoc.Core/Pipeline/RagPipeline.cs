using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.AI;
using RagPoc.Core.Abstractions;
using RagPoc.Core.Models;
using RagPoc.Core.Options;

namespace RagPoc.Core.Pipeline;

/// <summary>
/// The query pipeline: Retrieve (embed + search) → Augment (prompt) → Generate (LLM).
/// Depends only on abstractions, so any embedding model, vector store or LLM can be plugged in.
/// </summary>
public sealed class RagPipeline(
    IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
    IEmbeddingInputFormatter inputFormatter,
    IVectorStore vectorStore,
    IPromptBuilder promptBuilder,
    IChatClient chatClient) : IRagPipeline
{
    public async Task<RetrievalResult> RetrieveAsync(
        string question,
        RetrievalOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        // 1a. Turn the question into a vector using the SAME model that embedded the documents.
        var stopwatch = Stopwatch.StartNew();
        // (Some models expect a task prefix on queries; see IEmbeddingInputFormatter.)
        var queryEmbedding = await embeddingGenerator.GenerateVectorAsync(inputFormatter.FormatQuery(question), cancellationToken: cancellationToken);
        var embeddingDuration = stopwatch.Elapsed;

        // 1b. Find the nearest chunks in vector space.
        stopwatch.Restart();
        var hits = await vectorStore.SearchAsync(queryEmbedding, options.TopK, documentIds: null, cancellationToken);
        var searchDuration = stopwatch.Elapsed;

        // 1c. Drop weak matches so irrelevant text doesn't distract the LLM.
        var candidates = hits
            .Select((hit, index) => new RetrievedChunk(hit.Chunk, hit.Score, index + 1, hit.Score >= options.MinScore))
            .ToList();

        return new RetrievalResult(question, queryEmbedding, candidates, options, embeddingDuration, searchDuration);
    }

    public RagPrompt BuildPrompt(string question, RetrievalResult retrieval)
    {
        ArgumentNullException.ThrowIfNull(retrieval);
        return promptBuilder.Build(question, retrieval.RelevantChunks);
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GenerateStreamingAsync(
        RagPrompt prompt,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        await foreach (var update in chatClient.GetStreamingResponseAsync(prompt.ToChatMessages(), cancellationToken: cancellationToken))
        {
            yield return update;
        }
    }

    public async Task<RagAnswer> AskAsync(string question, RetrievalOptions options, CancellationToken cancellationToken = default)
    {
        var retrieval = await RetrieveAsync(question, options, cancellationToken);
        var prompt = BuildPrompt(question, retrieval);

        var stopwatch = Stopwatch.StartNew();
        var answer = new StringBuilder();
        await foreach (var update in GenerateStreamingAsync(prompt, cancellationToken))
        {
            answer.Append(update.Text);
        }

        return new RagAnswer(retrieval, prompt, answer.ToString(), stopwatch.Elapsed);
    }
}
