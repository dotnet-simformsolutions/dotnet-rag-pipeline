using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using RagPoc.Infrastructure.Embeddings;

namespace RagPoc.Tests;

/// <summary>
/// Wraps the offline embedder and can misbehave like a faulty provider: return one vector too few per request, or
/// vectors of another size. Records every text it was asked to embed.
/// </summary>
internal sealed class FakeEmbeddingGenerator(int dimensions = 1024) : IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly LocalHashingEmbeddingGenerator _inner = new(dimensions);

    public bool DropLastVector { get; set; }

    /// <summary>When set, every vector after the first <see cref="ResizeAfter"/> has this many dimensions.</summary>
    public int? ResizeTo { get; set; }

    public int ResizeAfter { get; set; }

    public List<string> Inputs { get; } = [];

    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var batch = values.ToList();
        Inputs.AddRange(batch);

        var embeddings = (await _inner.GenerateAsync(batch, options, cancellationToken)).ToList();
        if (DropLastVector)
        {
            embeddings.RemoveAt(embeddings.Count - 1);
        }

        var embeddedBefore = Inputs.Count - batch.Count;
        var result = embeddings.Select((e, i) => ResizeTo is { } size && embeddedBefore + i >= ResizeAfter ? Resize(e, size) : e);

        return new GeneratedEmbeddings<Embedding<float>>(result);
    }

    private static Embedding<float> Resize(Embedding<float> embedding, int size)
    {
        var vector = new float[size];
        embedding.Vector.Span[..Math.Min(size, embedding.Vector.Length)].CopyTo(vector);
        return new Embedding<float>(vector);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => _inner.GetService(serviceType, serviceKey);

    public void Dispose() => _inner.Dispose();
}

/// <summary>A chat client that answers with a fixed text and counts how often it is called.</summary>
internal sealed class CountingChatClient(string answer = "Answer [1].") : IChatClient
{
    public int Calls { get; private set; }

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Calls++;
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Calls++;
        await Task.Yield();
        yield return new ChatResponseUpdate(ChatRole.Assistant, answer);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}
