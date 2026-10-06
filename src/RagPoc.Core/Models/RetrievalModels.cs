using RagPoc.Core.Options;

namespace RagPoc.Core.Models;

/// <summary>A raw hit returned by the vector store: a chunk and its similarity to the query.</summary>
public sealed record VectorSearchHit(DocumentChunk Chunk, float Score);

/// <summary>A chunk considered during retrieval, annotated with its rank and whether it passed the score threshold.</summary>
public sealed record RetrievedChunk(DocumentChunk Chunk, float Score, int Rank, bool PassedThreshold);

/// <summary>Everything that happened during the retrieval step (embed query → vector search → filter).</summary>
public sealed record RetrievalResult(
    string Query,
    ReadOnlyMemory<float> QueryEmbedding,
    IReadOnlyList<RetrievedChunk> Candidates,
    RetrievalOptions Options,
    TimeSpan EmbeddingDuration,
    TimeSpan SearchDuration)
{
    /// <summary>The candidates that passed the minimum-score threshold and will be sent to the LLM.</summary>
    public IReadOnlyList<RetrievedChunk> RelevantChunks { get; } = Candidates.Where(c => c.PassedThreshold).ToArray();
}
