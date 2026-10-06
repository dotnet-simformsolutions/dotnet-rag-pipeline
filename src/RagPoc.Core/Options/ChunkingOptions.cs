namespace RagPoc.Core.Options;

/// <summary>How a document is split into chunks before embedding.</summary>
public enum ChunkingStrategy
{
    /// <summary>Fixed-size character windows (snapped to word boundaries) with overlap.</summary>
    FixedSize,

    /// <summary>Whole sentences packed into chunks up to the size limit, with sentence-level overlap.</summary>
    Sentence,
}

/// <summary>Settings that control how documents are chunked.</summary>
public sealed record ChunkingOptions
{
    public const string SectionName = "Rag:Chunking";

    public const int MinChunkSize = 50;
    public const int MaxChunkSize = 4000;

    public ChunkingStrategy Strategy { get; set; } = ChunkingStrategy.Sentence;

    /// <summary>Target maximum chunk length in characters.</summary>
    public int ChunkSize { get; set; } = 500;

    /// <summary>Number of characters shared between consecutive chunks.</summary>
    public int ChunkOverlap { get; set; } = 100;

    /// <summary>Throws <see cref="ArgumentException"/> when the settings cannot produce valid chunks.</summary>
    public void Validate()
    {
        if (ChunkSize is < MinChunkSize or > MaxChunkSize)
        {
            throw new ArgumentException($"Chunk size must be between {MinChunkSize} and {MaxChunkSize} characters.");
        }

        if (ChunkOverlap < 0 || ChunkOverlap >= ChunkSize)
        {
            throw new ArgumentException("Chunk overlap must be zero or more and smaller than the chunk size.");
        }
    }
}
