using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using RagPoc.Core.Prompting;
using RagPoc.Infrastructure.Text;

namespace RagPoc.Infrastructure.Chat;

/// <summary>
/// A stand-in for an LLM so the whole pipeline runs with zero setup. It reads the augmented
/// prompt, scores every context sentence by keyword overlap with the question and returns the
/// best ones with citations. It never invents text, but it cannot reason, summarise or
/// rephrase. That gap is exactly what a real LLM adds in the "Generation" step.
/// </summary>
public sealed partial class OfflineExtractiveChatClient : IChatClient
{
    public const string ModelId = "offline-extractive-v1";

    private const int MaxSentences = 3;
    private const int MinSentenceTerms = 4;

    /// <summary>A sentence must contain at least this share of the question's key terms to count as an answer.</summary>
    private const double MinQuestionCoverage = 0.5;
    private static readonly TimeSpan TokenDelay = TimeSpan.FromMilliseconds(12);

    private readonly ChatClientMetadata _metadata = new("offline", providerUri: null, ModelId);

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var answer = ComposeAnswer(messages);
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer))
        {
            ModelId = ModelId,
            FinishReason = ChatFinishReason.Stop,
        });
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var answer = ComposeAnswer(messages);

        // Emit word by word to imitate how real LLMs stream tokens.
        foreach (Match token in TokenPattern().Matches(answer))
        {
            await Task.Delay(TokenDelay, cancellationToken);
            yield return new ChatResponseUpdate(ChatRole.Assistant, token.Value) { ModelId = ModelId };
        }

        yield return new ChatResponseUpdate { Role = ChatRole.Assistant, ModelId = ModelId, FinishReason = ChatFinishReason.Stop };
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is not null ? null
        : serviceType == typeof(ChatClientMetadata) ? _metadata
        : serviceType.IsInstanceOfType(this) ? this
        : null;

    public void Dispose()
    {
        // Nothing to release.
    }

    internal static string ComposeAnswer(IEnumerable<ChatMessage> messages)
    {
        var userPrompt = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
        var prompt = RagPromptFormat.Parse(userPrompt);
        var questionTerms = TextTokenizer.Tokenize(prompt.Question).ToHashSet(StringComparer.Ordinal);

        var best = prompt.Passages
            .SelectMany(passage => SplitSentences(passage.Text).Select(sentence => (Sentence: sentence, passage.Reference)))
            .Select(x => (x.Sentence, x.Reference, Score: Score(x.Sentence, questionTerms)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .DistinctBy(x => x.Sentence, StringComparer.Ordinal)
            .Take(MaxSentences)
            .ToList();

        if (best.Count == 0)
        {
            return RagPromptFormat.NotFoundAnswer;
        }

        var answer = new StringBuilder("Here is what the knowledge base says:\n\n");
        foreach (var (sentence, reference, _) in best)
        {
            answer.Append("- ").Append(sentence).Append(" [").Append(reference).Append("]\n");
        }

        answer.Append("\n_Offline demo mode: these sentences were picked from the retrieved passages by keyword overlap. ")
              .Append("No LLM was used. Set `AI:ChatProvider` to `Ollama` or `Anthropic` for real generated answers._");

        return answer.ToString();
    }

    /// <summary>
    /// Overlap of distinct question terms, dampened by sentence length so long sentences don't always win.
    /// Sentences that cover too little of the question score zero, so an off-topic question gets "not found"
    /// instead of a sentence that merely shares one common word.
    /// </summary>
    private static double Score(string sentence, HashSet<string> questionTerms)
    {
        var terms = TextTokenizer.Tokenize(sentence);
        if (terms.Count < MinSentenceTerms || questionTerms.Count == 0)
        {
            return 0;
        }

        var matches = terms.Distinct(StringComparer.Ordinal).Count(questionTerms.Contains);
        var coverage = (double)matches / questionTerms.Count;
        return coverage < MinQuestionCoverage ? 0 : matches / Math.Sqrt(terms.Count);
    }

    private static IEnumerable<string> SplitSentences(string text) =>
        SentenceBoundary().Split(text)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0 && !s.StartsWith('#'))
            .Select(s => ListMarker().Replace(s, string.Empty));

    [GeneratedRegex(@"(?<=[.!?])\s+|\n+")]
    private static partial Regex SentenceBoundary();

    [GeneratedRegex(@"^(?:[-*•]|\d+\.)\s+")]
    private static partial Regex ListMarker();

    [GeneratedRegex(@"\S+\s*")]
    private static partial Regex TokenPattern();
}
