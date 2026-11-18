namespace RagPoc.Core.Options;

/// <summary>
/// How large the knowledge base may grow. The stores are in memory and searched by brute force, so every passage costs
/// memory and time on every search; without a limit, one large upload could make search-as-you-type take seconds.
/// Bound from the "Rag:Limits" configuration section (which also holds the web app's usage limits).
/// </summary>
public sealed record LibraryLimitOptions
{
    public const string SectionName = "Rag:Limits";

    /// <summary>Most documents in the knowledge base.</summary>
    public int MaxDocuments { get; set; } = 500;

    /// <summary>Most passages (chunks) in the knowledge base, across all documents.</summary>
    public int MaxChunks { get; set; } = 20_000;

    public void Validate()
    {
        if (MaxDocuments < 1 || MaxChunks < 1)
        {
            throw new ArgumentException("Rag:Limits:MaxDocuments and Rag:Limits:MaxChunks must be positive.");
        }
    }
}
