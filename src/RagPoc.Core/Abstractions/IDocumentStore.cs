using RagPoc.Core.Models;

namespace RagPoc.Core.Abstractions;

/// <summary>Keeps track of the source documents in the knowledge base (the original text, not the vectors).</summary>
public interface IDocumentStore
{
    void Add(SourceDocument document);

    SourceDocument? GetById(Guid id);

    IReadOnlyList<SourceDocument> GetAll();

    bool Remove(Guid id);

    void Clear();
}
