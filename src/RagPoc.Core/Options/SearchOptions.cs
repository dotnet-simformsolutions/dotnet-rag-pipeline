namespace RagPoc.Core.Options;

/// <summary>Which retrieval signals a search uses.</summary>
public enum SearchMode
{
    /// <summary>Keyword (BM25) and vector results fused with Reciprocal Rank Fusion: exact words and meaning.</summary>
    Hybrid,

    /// <summary>Exact words only (BM25). Best for names, numbers and codes.</summary>
    Keyword,

    /// <summary>Vector similarity only. Best for paraphrases, with a neural embedding model.</summary>
    Semantic,
}

/// <summary>Tuning for the hybrid search engine used by the demo portal.</summary>
public sealed record SearchOptions
{
    public const string SectionName = "Rag:Search";

    public const int MaxTopK = 50;

    /// <summary>How many results to return by default.</summary>
    public int TopK { get; set; } = 10;

    /// <summary>How many nearest vectors are considered before fusion.</summary>
    public int CandidatePoolSize { get; set; } = 50;

    /// <summary>
    /// The k constant of Reciprocal Rank Fusion: score = Σ 1 / (k + rank). 60 is the value from the original
    /// paper; larger values flatten the difference between rank 1 and rank 10.
    /// </summary>
    public int RrfK { get; set; } = 60;

    /// <summary>
    /// A chunk that shares no word with the query is only kept if its cosine similarity reaches this value.
    /// Keep it low for the lexical offline embedder; raise it to about 0.5 for a neural model (Ollama).
    /// </summary>
    public float MinSemanticScore { get; set; } = 0.15f;

    /// <summary>Results scoring below this share of the best result are dropped as noise (0 keeps everything).</summary>
    public float RelativeCutoff { get; set; } = 0.35f;

    public void Validate()
    {
        if (TopK is < 1 or > MaxTopK)
        {
            throw new ArgumentException($"Top-K must be between 1 and {MaxTopK}.");
        }

        if (CandidatePoolSize < 1 || RrfK < 1)
        {
            throw new ArgumentException("Candidate pool size and RRF k must be positive.");
        }

        if (MinSemanticScore is < 0f or > 1f || RelativeCutoff is < 0f or > 1f)
        {
            throw new ArgumentException("Minimum semantic score and relative cut-off must be between 0 and 1.");
        }
    }
}
