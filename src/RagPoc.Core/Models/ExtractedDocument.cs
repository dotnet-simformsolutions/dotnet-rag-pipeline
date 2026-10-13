namespace RagPoc.Core.Models;

/// <summary>The text read from an uploaded file.</summary>
/// <param name="Title">A title taken from the file (Markdown heading, PDF/Word metadata) or its name.</param>
/// <param name="Text">The document text.</param>
/// <param name="Format">A short format name, such as "PDF" or "Word".</param>
/// <param name="PageCount">Number of pages, for paged formats.</param>
public sealed record ExtractedDocument(string Title, string Text, string Format, int? PageCount);
