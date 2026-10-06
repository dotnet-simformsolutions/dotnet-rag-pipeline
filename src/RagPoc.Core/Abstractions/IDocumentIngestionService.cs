using RagPoc.Core.Models;

namespace RagPoc.Core.Abstractions;

/// <summary>The indexing half of RAG: chunk → embed → store.</summary>
public interface IDocumentIngestionService
{
    Task<IngestionResult> IngestAsync(IngestionRequest request, CancellationToken cancellationToken = default);

    Task DeleteAsync(Guid documentId, CancellationToken cancellationToken = default);

    Task ClearAsync(CancellationToken cancellationToken = default);
}
