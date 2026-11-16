namespace RagPoc.Core.Ingestion;

/// <summary>
/// A document was not added because the knowledge base would exceed <see cref="Options.LibraryLimitOptions"/>.
/// The message is written for users.
/// </summary>
public sealed class KnowledgeBaseFullException : InvalidOperationException
{
    public KnowledgeBaseFullException()
    {
    }

    public KnowledgeBaseFullException(string message)
        : base(message)
    {
    }

    public KnowledgeBaseFullException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
