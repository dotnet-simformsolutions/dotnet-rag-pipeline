using RagPoc.Core.Models;

namespace RagPoc.Core.Abstractions;

/// <summary>
/// Document search that combines keyword (BM25) and vector retrieval. Used by the demo portal for the search box
/// and as the retriever behind its AI answers.
/// </summary>
public interface IHybridSearchService
{
    Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default);
}
