namespace RagPoc.Infrastructure.Configuration;

public enum EmbeddingProvider
{
    /// <summary>In-process feature-hashing embedder. No downloads, no API keys.</summary>
    Local,

    /// <summary>A neural embedding model served by a local Ollama instance.</summary>
    Ollama,
}

public enum ChatProvider
{
    /// <summary>Extractive demo responder. No LLM, no API keys.</summary>
    Offline,

    /// <summary>An open-weight LLM served by a local Ollama instance.</summary>
    Ollama,

    /// <summary>Claude via the official Anthropic .NET SDK.</summary>
    Anthropic,
}

/// <summary>Selects and configures the AI providers. Bound from the "AI" configuration section.</summary>
public sealed class AiOptions
{
    public const string SectionName = "AI";

    public EmbeddingProvider EmbeddingProvider { get; set; } = EmbeddingProvider.Local;

    public ChatProvider ChatProvider { get; set; } = ChatProvider.Offline;

    public LocalEmbeddingOptions Local { get; set; } = new();

    public OllamaOptions Ollama { get; set; } = new();

    public AnthropicOptions Anthropic { get; set; } = new();
}

/// <summary>
/// Similarity thresholds belong to the embedding model: a hashing embedder scores unrelated text near 0, a neural model
/// often around 0.4–0.5. They are therefore set per provider, and <c>Rag:Retrieval:MinScore</c> /
/// <c>Rag:Search:MinSemanticScore</c> override them only when set explicitly.
/// </summary>
public interface IRelevanceThresholds
{
    /// <summary>Learning portal: minimum cosine similarity for a chunk to be given to the model.</summary>
    float MinRetrievalScore { get; }

    /// <summary>Demo search: minimum cosine similarity for a passage that shares no word with the query.</summary>
    float MinSemanticScore { get; }
}

public sealed class LocalEmbeddingOptions : IRelevanceThresholds
{
    public int Dimensions { get; set; } = 1024;

    public float MinRetrievalScore { get; set; } = 0.10f;

    public float MinSemanticScore { get; set; } = 0.15f;
}

public sealed class OllamaOptions : IRelevanceThresholds
{
    public Uri Endpoint { get; set; } = new("http://localhost:11434");

    public string ChatModel { get; set; } = "llama3.2";

    public string EmbeddingModel { get; set; } = "nomic-embed-text";

    /// <summary>
    /// Reasoning models (e.g. qwen3) "think" before they answer, which can take minutes on a CPU. Answering from
    /// given passages rarely needs it. <c>false</c> turns thinking off, <c>true</c> on; null keeps the model's default.
    /// </summary>
    public bool? Think { get; set; }

    /// <summary>
    /// The context window requested from Ollama (<c>num_ctx</c>), in tokens. Ollama's own default is small and a longer
    /// prompt is cut without an error, so it is always set explicitly. Larger windows need more memory.
    /// </summary>
    public int ContextWindow { get; set; } = 8192;

    /// <summary>The most tokens an answer may use (<c>num_predict</c>). Reserved inside <see cref="ContextWindow"/>.</summary>
    public int MaxOutputTokens { get; set; } = 1024;

    /// <summary>
    /// How long one request may take before it is abandoned. Generation on a CPU can be slow, and with a long prompt the
    /// first token may take a minute or more, so this is generous.
    /// </summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How often a failed embedding request is retried (connection errors, HTTP 5xx and 429 only). Embedding is
    /// idempotent; generation is never retried automatically, because a half-streamed answer can't be resumed.
    /// </summary>
    public int EmbeddingRetries { get; set; } = 2;

    /// <summary>
    /// Some embedding models are trained with task prefixes and work best with them (nomic-embed-text:
    /// <c>search_query: </c> / <c>search_document: </c>). Known models get theirs automatically; <c>false</c> turns them off.
    /// </summary>
    public bool UseTaskPrefixes { get; set; } = true;

    /// <summary>Overrides the query prefix of a known model, or sets one for another model.</summary>
    public string? QueryPrefix { get; set; }

    /// <summary>Overrides the document prefix of a known model, or sets one for another model.</summary>
    public string? DocumentPrefix { get; set; }

    /// <summary>Tuned for nomic-embed-text with its task prefixes. Re-tune with tools/RagPoc.Evaluation for another model.</summary>
    public float MinRetrievalScore { get; set; } = 0.60f;

    /// <summary>Tuned for nomic-embed-text with its task prefixes. Re-tune with tools/RagPoc.Evaluation for another model.</summary>
    public float MinSemanticScore { get; set; } = 0.60f;
}

public sealed class AnthropicOptions
{
    public string Model { get; set; } = "claude-opus-5-5";

    /// <summary>A short, cited answer needs about 1,000–2,000 tokens; the cap bounds the cost of every request.</summary>
    public int MaxOutputTokens { get; set; } = 2048;

    /// <summary>
    /// The most tokens a prompt may use. Claude's context window is far larger; this bounds the cost of every request.
    /// </summary>
    public int MaxPromptTokens { get; set; } = 16_000;

    /// <summary>
    /// Optional. Prefer user-secrets or the ANTHROPIC_API_KEY environment variable,
    /// which the SDK reads automatically when this is empty. Never commit keys.
    /// </summary>
    public string? ApiKey { get; set; }
}
