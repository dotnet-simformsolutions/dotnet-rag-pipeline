using RagPoc.Core.Retrieval;

namespace RagPoc.Tests.Retrieval;

public class VectorMathTests
{
    [Fact]
    public void Identical_vectors_have_similarity_one() =>
        Assert.Equal(1f, VectorMath.CosineSimilarity([1f, 2f, 3f], [1f, 2f, 3f]), precision: 5);

    [Fact]
    public void Similarity_ignores_vector_length() =>
        Assert.Equal(1f, VectorMath.CosineSimilarity([1f, 2f, 3f], [2f, 4f, 6f]), precision: 5);

    [Fact]
    public void Orthogonal_vectors_have_similarity_zero() =>
        Assert.Equal(0f, VectorMath.CosineSimilarity([1f, 0f], [0f, 1f]), precision: 5);

    [Fact]
    public void Opposite_vectors_have_similarity_minus_one() =>
        Assert.Equal(-1f, VectorMath.CosineSimilarity([1f, 1f], [-1f, -1f]), precision: 5);

    [Fact]
    public void A_zero_vector_has_similarity_zero_instead_of_NaN() =>
        Assert.Equal(0f, VectorMath.CosineSimilarity([0f, 0f], [1f, 1f]));

    [Fact]
    public void Different_dimensions_are_rejected_with_a_helpful_message()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => VectorMath.CosineSimilarity([1f, 2f], [1f, 2f, 3f]));
        Assert.Contains("dimension mismatch", ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}
