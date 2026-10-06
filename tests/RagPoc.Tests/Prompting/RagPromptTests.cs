using RagPoc.Core.Models;
using RagPoc.Core.Prompting;

namespace RagPoc.Tests.Prompting;

public class RagPromptTests
{
    private static RetrievedChunk Retrieved(string title, int index, string text) =>
        new(new DocumentChunk(Guid.NewGuid(), Guid.NewGuid(), title, index, text, 0, text.Length, new float[] { 1f }), 0.9f, 1, true);

    [Fact]
    public void Prompt_contains_numbered_passages_and_the_question()
    {
        var prompt = new RagPromptBuilder().Build("How many leave days?",
        [
            Retrieved("Leave Policy", 0, "Employees get 24 days."),
            Retrieved("Leave Policy", 3, "Up to 5 days carry over."),
        ]);

        Assert.Contains("[1] Source: Leave Policy (chunk 1)", prompt.UserPrompt, StringComparison.Ordinal);
        Assert.Contains("[2] Source: Leave Policy (chunk 4)", prompt.UserPrompt, StringComparison.Ordinal);
        Assert.EndsWith("Question: How many leave days?", prompt.UserPrompt, StringComparison.Ordinal);
        Assert.Contains("ONLY", prompt.SystemPrompt, StringComparison.Ordinal);
        Assert.Equal(2, prompt.ToChatMessages().Count);
    }

    [Fact]
    public void Empty_context_is_stated_explicitly()
    {
        var prompt = new RagPromptBuilder().Build("Anything?", []);

        Assert.Contains(RagPromptFormat.EmptyContextNotice, prompt.UserPrompt, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_round_trips_what_the_builder_writes()
    {
        var prompt = new RagPromptBuilder().Build("What is the meal limit?",
        [
            Retrieved("Expense Policy", 1, "Meals are reimbursed up to $60 per day."),
            Retrieved("Expense Policy", 2, "Alcohol is not reimbursed.\nSecond line."),
        ]);

        var parsed = RagPromptFormat.Parse(prompt.UserPrompt);

        Assert.Equal("What is the meal limit?", parsed.Question);
        Assert.Equal(2, parsed.Passages.Count);
        Assert.Equal(1, parsed.Passages[0].Reference);
        Assert.Equal("Meals are reimbursed up to $60 per day.", parsed.Passages[0].Text);
        Assert.Equal("Alcohol is not reimbursed.\nSecond line.", parsed.Passages[1].Text);
    }
}
