namespace RagPoc.Core.Abstractions;

/// <summary>
/// Prepares text for the embedding model. Some models are trained to embed queries and documents differently and expect
/// a task prefix on each (nomic-embed-text: <c>search_query: </c> and <c>search_document: </c>); others take raw text.
/// Only the text sent to the embedding model changes: chunks are stored, shown and given to the LLM without a prefix.
/// </summary>
public interface IEmbeddingInputFormatter
{
    /// <summary>The text to embed for a search query or question.</summary>
    string FormatQuery(string query);

    /// <summary>The text to embed for a chunk that is being indexed.</summary>
    string FormatDocument(string text);
}
