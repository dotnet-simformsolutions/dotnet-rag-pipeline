using System.Collections.Concurrent;
using RagPoc.Core.Abstractions;
using RagPoc.Core.Models;

namespace RagPoc.Core.Storage;

/// <summary>Thread-safe, in-memory catalogue of ingested documents.</summary>
public sealed class InMemoryDocumentStore : IDocumentStore
{
    private readonly ConcurrentDictionary<Guid, SourceDocument> _documents = new();

    public void Add(SourceDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        _documents[document.Id] = document;
    }

    public SourceDocument? GetById(Guid id) => _documents.GetValueOrDefault(id);

    public IReadOnlyList<SourceDocument> GetAll() =>
        _documents.Values.OrderBy(d => d.IngestedAt).ThenBy(d => d.Title).ToList();

    public bool Remove(Guid id) => _documents.TryRemove(id, out _);

    public void Clear() => _documents.Clear();
}
