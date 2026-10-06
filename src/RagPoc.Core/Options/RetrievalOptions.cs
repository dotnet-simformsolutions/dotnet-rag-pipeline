namespace RagPoc.Core.Options;

/// <summary>Settings that control which chunks are retrieved for a question.</summary>
public sealed record RetrievalOptions
{
    public const string SectionName = "Rag:Retrieval";

    public const int MaxTopK = 20;

    /// <summary>How many of the most similar chunks to fetch from the vector store.</summary>
    public int TopK { get; set; } = 4;

    /// <summary>
    /// Minimum cosine similarity (0..1) a chunk needs to be sent to the LLM.
    /// Chunks below the threshold are still shown in the UI, but marked as filtered out.
    /// </summary>
    public float MinScore { get; set; } = 0.10f;

    public void Validate()
    {
        if (TopK is < 1 or > MaxTopK)
        {
            throw new ArgumentException($"Top-K must be between 1 and {MaxTopK}.");
        }

        if (MinScore is < 0f or > 1f)
        {
            throw new ArgumentException("Minimum score must be between 0 and 1.");
        }
    }
}
