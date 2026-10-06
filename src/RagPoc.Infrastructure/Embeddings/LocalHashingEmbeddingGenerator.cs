using System.Numerics.Tensors;
using Microsoft.Extensions.AI;
using RagPoc.Infrastructure.Text;

namespace RagPoc.Infrastructure.Embeddings;

/// <summary>
/// An offline embedding generator based on the "hashing trick".
/// Every word (and word pair) is hashed to one of N dimensions, so texts that share words
/// end up pointing in similar directions. It is LEXICAL, not semantic: it knows "leave"
/// matches "leave" but not that "vacation" means "annual leave". That makes it perfect
/// for learning and for running without any model or API key, and a good contrast with
/// a neural embedding model (switch AI:EmbeddingProvider to Ollama to compare).
/// </summary>
public sealed class LocalHashingEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    public const string ModelId = "local-feature-hashing-v1";

    private const float UnigramWeight = 1.0f;
    private const float BigramWeight = 0.5f;

    private readonly int _dimensions;
    private readonly EmbeddingGeneratorMetadata _metadata;

    public LocalHashingEmbeddingGenerator(int dimensions = 1024)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(dimensions, 64);

        _dimensions = dimensions;
        _metadata = new EmbeddingGeneratorMetadata("local", providerUri: null, ModelId, dimensions);
    }

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);

        var createdAt = DateTimeOffset.UtcNow;
        var embeddings = values.Select(text => new Embedding<float>(Embed(text)) { ModelId = ModelId, CreatedAt = createdAt });
        return Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(embeddings));
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is not null ? null
        : serviceType == typeof(EmbeddingGeneratorMetadata) ? _metadata
        : serviceType.IsInstanceOfType(this) ? this
        : null;

    public void Dispose()
    {
        // Nothing to release.
    }

    internal float[] Embed(string text)
    {
        var vector = new float[_dimensions];
        var tokens = TextTokenizer.Tokenize(text);

        for (var i = 0; i < tokens.Count; i++)
        {
            AddFeature(vector, tokens[i], UnigramWeight);
            if (i > 0)
            {
                AddFeature(vector, $"{tokens[i - 1]}_{tokens[i]}", BigramWeight);
            }
        }

        // Sub-linear scaling: a word repeated 10x should not dominate the vector.
        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] = MathF.Sign(vector[i]) * MathF.Log(1 + MathF.Abs(vector[i]));
        }

        // L2-normalise so cosine similarity only depends on direction, not text length.
        var norm = TensorPrimitives.Norm(vector);
        if (norm > 0)
        {
            TensorPrimitives.Divide(vector, norm, vector);
        }

        return vector;
    }

    private void AddFeature(float[] vector, string feature, float weight)
    {
        var hash = Fnv1a(feature);
        var index = (int)(hash % (uint)_dimensions);

        // A second hash bit picks the sign, so colliding features tend to cancel out instead of piling up.
        var sign = (hash & 0x8000_0000) == 0 ? 1f : -1f;
        vector[index] += sign * weight;
    }

    /// <summary>
    /// FNV-1a: a fast hash that is stable across processes
    /// (string.GetHashCode is randomised per process, which would break stored vectors).
    /// </summary>
    private static uint Fnv1a(string value)
    {
        var hash = 2166136261u;
        foreach (var c in value)
        {
            hash = (hash ^ c) * 16777619u;
        }

        return hash;
    }
}
