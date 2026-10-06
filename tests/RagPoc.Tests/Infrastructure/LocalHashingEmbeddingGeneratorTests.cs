using Microsoft.Extensions.AI;
using RagPoc.Core.Retrieval;
using RagPoc.Infrastructure.Embeddings;

namespace RagPoc.Tests.Infrastructure;

public class LocalHashingEmbeddingGeneratorTests
{
    private readonly LocalHashingEmbeddingGenerator _generator = new(dimensions: 512);

    [Fact]
    public async Task Embeddings_have_the_configured_dimensions_and_unit_length()
    {
        var vector = await _generator.GenerateVectorAsync("Employees receive 24 days of annual leave.");

        Assert.Equal(512, vector.Length);
        Assert.Equal(1f, VectorMath.Magnitude(vector.Span), precision: 4);
    }

    [Fact]
    public void Embeddings_are_deterministic() =>
        Assert.Equal(_generator.Embed("remote work policy"), _generator.Embed("remote work policy"));

    [Fact]
    public void Texts_sharing_words_are_more_similar_than_unrelated_texts()
    {
        var query = _generator.Embed("How many days of annual leave do I get?");
        var related = _generator.Embed("Every employee receives 24 days of paid annual leave per year.");
        var unrelated = _generator.Embed("Files are encrypted at rest with AES-256.");

        Assert.True(
            VectorMath.CosineSimilarity(query, related) > VectorMath.CosineSimilarity(query, unrelated),
            "A text that shares words with the query should score higher.");
    }

    [Fact]
    public void Metadata_is_exposed_through_GetService()
    {
        var metadata = _generator.GetService<EmbeddingGeneratorMetadata>();

        Assert.NotNull(metadata);
        Assert.Equal(LocalHashingEmbeddingGenerator.ModelId, metadata.DefaultModelId);
        Assert.Equal(512, metadata.DefaultModelDimensions);
    }
}
