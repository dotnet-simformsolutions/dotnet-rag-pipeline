using RagPoc.Core.Models;

namespace RagPoc.Core.Abstractions;

/// <summary>
/// A document loader: turns an uploaded file (PDF, Word, HTML, Markdown, text…) into plain text that the
/// ingestion pipeline can chunk and embed. The first step of any real RAG system.
/// </summary>
public interface IDocumentTextExtractor
{
    /// <summary>File extensions that can be read, lower-case with the leading dot (".pdf").</summary>
    IReadOnlyList<string> SupportedExtensions { get; }

    bool CanExtract(string fileName);

    /// <summary>Reads the text of a file.</summary>
    /// <exception cref="NotSupportedException">The file type is not supported.</exception>
    /// <exception cref="InvalidDataException">The file is damaged, encrypted, or contains no text (for example a scanned PDF).</exception>
    Task<ExtractedDocument> ExtractAsync(Stream content, string fileName, CancellationToken cancellationToken = default);
}
