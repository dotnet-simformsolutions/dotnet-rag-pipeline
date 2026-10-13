namespace RagPoc.Infrastructure.Documents;

/// <summary>Reads text-based files (plain text, Markdown, logs). The encoding is detected from the byte-order mark, UTF-8 otherwise.</summary>
internal sealed class PlainTextDocumentReader(string format, params string[] extensions) : IDocumentReader
{
    public string Format { get; } = format;

    public IReadOnlyList<string> Extensions { get; } = extensions;

    public async Task<DocumentContent> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        return new DocumentContent(await reader.ReadToEndAsync(cancellationToken));
    }
}
