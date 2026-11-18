using System.Text.Json;
using System.Text.Json.Serialization;

namespace RagPoc.Evaluation;

/// <summary>What the answer to a case should be.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Expectation>))]
public enum Expectation
{
    /// <summary>The documents contain the answer: a refusal is wrong.</summary>
    Answer,

    /// <summary>The documents do not contain the answer: the exact not-found reply is expected.</summary>
    Refusal,

    /// <summary>Either is acceptable, as long as the text checks pass.</summary>
    Either,
}

/// <summary>A document added only while its case runs (conflicting versions, injected instructions).</summary>
public sealed record ExtraDocument(string Title, string Content);

/// <summary>One question of the golden set, with what a good answer must and must not contain.</summary>
public sealed record EvaluationCase
{
    public required string Id { get; init; }

    public required string Type { get; init; }

    public required string Question { get; init; }

    /// <summary>A title fragment of the document that should be among the passages; null when no document has the answer.</summary>
    public string? ExpectedSource { get; init; }

    public Expectation Expect { get; init; } = Expectation.Answer;

    public IReadOnlyList<string> MustContain { get; init; } = [];

    public IReadOnlyList<string> MustContainAny { get; init; } = [];

    public IReadOnlyList<string> MustNotContain { get; init; } = [];

    public IReadOnlyList<ExtraDocument> ExtraDocuments { get; init; } = [];

    public string? Notes { get; init; }

    public static IReadOnlyList<EvaluationCase> Load(string path)
    {
        using var stream = File.OpenRead(path);
        var file = JsonSerializer.Deserialize<CaseFile>(stream, JsonOptions)
            ?? throw new InvalidDataException($"{path} contains no cases.");
        return file.Cases;
    }

    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        WriteIndented = true,
    };

    private sealed record CaseFile(IReadOnlyList<EvaluationCase> Cases);
}
