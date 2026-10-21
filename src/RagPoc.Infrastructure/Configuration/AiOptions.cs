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

public sealed class LocalEmbeddingOptions
{
    public int Dimensions { get; set; } = 1024;
}

public sealed class OllamaOptions
{
    public Uri Endpoint { get; set; } = new("http://localhost:11434");

    public string ChatModel { get; set; } = "llama3.2";

    public string EmbeddingModel { get; set; } = "nomic-embed-text";

    /// <summary>
    /// Reasoning models (e.g. qwen3) "think" before they answer, which can take minutes on a CPU. Answering from
    /// given passages rarely needs it. <c>false</c> turns thinking off, <c>true</c> on; null keeps the model's default.
    /// </summary>
    public bool? Think { get; set; }
}

public sealed class AnthropicOptions
{
    public string Model { get; set; } = "claude-opus-5-5";

    /// <summary>A short, cited answer needs about 1,000–2,000 tokens; the cap bounds the cost of every request.</summary>
    public int MaxOutputTokens { get; set; } = 2048;

    /// <summary>
    /// Optional. Prefer user-secrets or the ANTHROPIC_API_KEY environment variable,
    /// which the SDK reads automatically when this is empty. Never commit keys.
    /// </summary>
    public string? ApiKey { get; set; }
}
