using RagPoc.Core.Abstractions;

namespace RagPoc.Core.Retrieval;

/// <summary>Adds a fixed task prefix to queries and to documents before they are embedded.</summary>
public sealed class EmbeddingInputFormatter(string queryPrefix = "", string documentPrefix = "") : IEmbeddingInputFormatter
{
    /// <summary>Embeds text as it is, for models that are not trained with task prefixes.</summary>
    public static EmbeddingInputFormatter None { get; } = new();

    public string QueryPrefix { get; } = queryPrefix ?? string.Empty;

    public string DocumentPrefix { get; } = documentPrefix ?? string.Empty;

    public string FormatQuery(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return QueryPrefix + query;
    }

    public string FormatDocument(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return DocumentPrefix + text;
    }
}
