namespace RagPoc.Infrastructure.Documents;

/// <summary>The raw result of reading one file format.</summary>
internal sealed record DocumentContent(string Text, string? Title = null, int? PageCount = null);

/// <summary>Reads the text of one file format. <see cref="DocumentTextExtractor"/> picks the reader by file extension.</summary>
internal interface IDocumentReader
{
    /// <summary>Short format name shown in the UI ("PDF", "Word", …).</summary>
    string Format { get; }

    /// <summary>Lower-case extensions with the leading dot.</summary>
    IReadOnlyList<string> Extensions { get; }

    /// <param name="stream">A seekable stream positioned at the start of the file.</param>
    Task<DocumentContent> ReadAsync(Stream stream, CancellationToken cancellationToken);
}
