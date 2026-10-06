using System.Numerics.Tensors;

namespace RagPoc.Core.Retrieval;

/// <summary>
/// Vector helpers used for similarity search. <see cref="TensorPrimitives"/> uses SIMD
/// instructions, so brute-force search stays fast for a few thousand chunks.
/// </summary>
public static class VectorMath
{
    /// <summary>
    /// cos(θ) = (A · B) / (‖A‖ × ‖B‖). 1 = same direction (same meaning), 0 = unrelated.
    /// </summary>
    public static float CosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length)
        {
            throw new InvalidOperationException(
                $"Embedding dimension mismatch ({a.Length} vs {b.Length}). " +
                "Were documents embedded with a different model? Re-ingest them after switching embedding providers.");
        }

        return IsZero(a) || IsZero(b) ? 0f : TensorPrimitives.CosineSimilarity(a, b);
    }

    /// <summary>The Euclidean length (L2 norm) of a vector.</summary>
    public static float Magnitude(ReadOnlySpan<float> vector) => TensorPrimitives.Norm(vector);

    private static bool IsZero(ReadOnlySpan<float> vector) => vector.IndexOfAnyExcept(0f) < 0;
}
