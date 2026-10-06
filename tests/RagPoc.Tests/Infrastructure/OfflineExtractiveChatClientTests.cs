using System.Text;
using Microsoft.Extensions.AI;
using RagPoc.Core.Models;
using RagPoc.Core.Prompting;
using RagPoc.Infrastructure.Chat;

namespace RagPoc.Tests.Infrastructure;

public class OfflineExtractiveChatClientTests
{
    private static RagPrompt BuildPrompt(string question, params string[] passages) =>
        new RagPromptBuilder().Build(question, passages
            .Select((text, i) => new RetrievedChunk(
                new DocumentChunk(Guid.NewGuid(), Guid.NewGuid(), "Policy", i, text, 0, text.Length, new float[] { 1f }), 0.5f, i + 1, true))
            .ToList());

    [Fact]
    public async Task Answers_with_the_best_matching_sentence_and_its_citation()
    {
        var prompt = BuildPrompt(
            "How many days of annual leave do employees receive?",
            "Files are encrypted at rest. Support is available by email.",
            "Every full-time employee receives 24 days of paid annual leave per calendar year. Leave accrues monthly.");

        using var client = new OfflineExtractiveChatClient();
        var response = await client.GetResponseAsync(prompt.ToChatMessages());

        Assert.Contains("24 days of paid annual leave", response.Text, StringComparison.Ordinal);
        Assert.Contains("[2]", response.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Says_it_cannot_find_the_answer_when_there_is_no_context()
    {
        using var client = new OfflineExtractiveChatClient();
        var response = await client.GetResponseAsync(BuildPrompt("What is the stock price?").ToChatMessages());

        Assert.Equal(RagPromptFormat.NotFoundAnswer, response.Text);
    }

    [Fact]
    public async Task Says_it_cannot_find_the_answer_when_context_only_shares_a_common_word()
    {
        var prompt = BuildPrompt(
            "What is the company's stock price?",
            "Personal devices may only access company email through the managed mobile app.");

        using var client = new OfflineExtractiveChatClient();
        var response = await client.GetResponseAsync(prompt.ToChatMessages());

        Assert.Equal(RagPromptFormat.NotFoundAnswer, response.Text);
    }

    [Fact]
    public async Task Streaming_produces_the_same_text_as_a_normal_response()
    {
        var messages = BuildPrompt("What is the meal limit per day?", "Meals are reimbursed up to $60 per day including tips.").ToChatMessages();
        using var client = new OfflineExtractiveChatClient();

        var streamed = new StringBuilder();
        await foreach (var update in client.GetStreamingResponseAsync(messages))
        {
            streamed.Append(update.Text);
        }

        var full = await client.GetResponseAsync(messages);
        Assert.Equal(full.Text, streamed.ToString());
    }
}
