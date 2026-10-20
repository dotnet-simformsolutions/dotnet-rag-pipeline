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
        $"[{reference}] Source: {SingleLine(EscapeText(documentTitle))} (chunk {chunkIndex + 1})";

    /// <summary>
    /// Makes untrusted text (document passages, the question) safe to place inside the prompt: it can no longer
    /// open or close the context block, or start a line that looks like a passage header ("[3] Source: …"),
    /// so an uploaded document cannot change the prompt's structure.
    /// </summary>
    public static string EscapeText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var escaped = ContextTag().Replace(text, m => "&lt;" + m.Value[1..^1] + "&gt;");
        return FakePassageHeader().Replace(escaped, "${indent}(${ref}) Source:");
    }

    private static string SingleLine(string text) => LineBreaks().Replace(text, " ").Trim();

    public static ParsedRagPrompt Parse(string userPrompt)
    {
        ArgumentNullException.ThrowIfNull(userPrompt);

        var questionIndex = userPrompt.LastIndexOf(QuestionLabel, StringComparison.Ordinal);
        var question = questionIndex >= 0 ? userPrompt[(questionIndex + QuestionLabel.Length)..].Trim() : userPrompt.Trim();

        var contextStart = userPrompt.IndexOf(ContextOpenTag, StringComparison.Ordinal);
        // Passages are escaped by the builder; LastIndexOf still keeps a stray closing tag from cutting the context short.
        var contextEnd = userPrompt.LastIndexOf(ContextCloseTag, StringComparison.Ordinal);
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

    [GeneratedRegex(@"<\s*/?\s*context\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex ContextTag();

    [GeneratedRegex(@"^(?<indent>[ \t]*)\[(?<ref>\d+)\][ \t]*Source:", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex FakePassageHeader();

    [GeneratedRegex(@"\s*[\r\n]+\s*")]
    private static partial Regex LineBreaks();
}
