namespace RagPoc.Infrastructure;

/// <summary>Human-readable description of the active AI providers, shown in the UI.</summary>
public sealed record AiProviderInfo(
    string EmbeddingProvider,
    string EmbeddingModel,
    string EmbeddingDescription,
    bool IsEmbeddingSemantic,
    string ChatProvider,
    string ChatModel,
    string ChatDescription,
    bool IsChatLlm);
