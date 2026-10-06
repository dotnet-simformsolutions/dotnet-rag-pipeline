using System.Text.RegularExpressions;

namespace RagPoc.Core.Prompting;

/// <summary>A numbered context passage inside an augmented prompt.</summary>
public sealed record ContextPassage(int Reference, string Source, string Text);

/// <summary>An augmented prompt split back into its question and context passages.</summary>
public sealed record ParsedRagPrompt(string Question, IReadOnlyList<ContextPassage> Passages);

/// <summary>
/// The single source of truth for the augmented-prompt layout. Keeping the format and its
/// parser together means anything that reads prompts (e.g. the offline demo responder)
/// stays in sync with the builder that writes them.
/// </summary>
public static partial class RagPromptFormat
{
    public const string ContextOpenTag = "<context>";
    public const string ContextCloseTag = "</context>";
    public const string QuestionLabel = "Question:";
    public const string NotFoundAnswer = "I couldn't find the answer to that in the knowledge base.";
    public const string EmptyContextNotice = "(No relevant context was found in the knowledge base.)";

    public static string FormatPassageHeader(int reference, string documentTitle, int chunkIndex) =>
        $"[{reference}] Source: {documentTitle} (chunk {chunkIndex + 1})";

    public static ParsedRagPrompt Parse(string userPrompt)
    {
        ArgumentNullException.ThrowIfNull(userPrompt);

        var questionIndex = userPrompt.LastIndexOf(QuestionLabel, StringComparison.Ordinal);
        var question = questionIndex >= 0 ? userPrompt[(questionIndex + QuestionLabel.Length)..].Trim() : userPrompt.Trim();

        var contextStart = userPrompt.IndexOf(ContextOpenTag, StringComparison.Ordinal);
        var contextEnd = userPrompt.IndexOf(ContextCloseTag, StringComparison.Ordinal);
        if (contextStart < 0 || contextEnd <= contextStart)
        {
            return new ParsedRagPrompt(question, []);
        }

        var context = userPrompt[(contextStart + ContextOpenTag.Length)..contextEnd];
        var passages = PassagePattern().Matches(context)
            .Select(m => new ContextPassage(
                Reference: int.Parse(m.Groups["ref"].ValueSpan, provider: System.Globalization.CultureInfo.InvariantCulture),
                Source: m.Groups["source"].Value.Trim(),
                Text: m.Groups["text"].Value.Trim()))
            .ToList();

        return new ParsedRagPrompt(question, passages);
    }

    [GeneratedRegex(@"^\[(?<ref>\d+)\] Source: (?<source>[^\n]+)\n(?<text>[\s\S]*?)(?=^\[\d+\] Source: |\z)", RegexOptions.Multiline)]
    private static partial Regex PassagePattern();
}
