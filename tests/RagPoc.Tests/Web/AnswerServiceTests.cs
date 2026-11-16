using System.Text;
using RagPoc.Core.Models;
using RagPoc.Core.Options;
using RagPoc.Core.Prompting;
using RagPoc.Infrastructure.Configuration;
using RagPoc.Infrastructure.DependencyInjection;
using RagPoc.Web.Services;

namespace RagPoc.Tests.Web;

/// <summary>The demo portal's answer path: what reaches the model, in which order, and when the model is not called at all.</summary>
public class AnswerServiceTests
{
    private static string QuestionLine(RagPrompt prompt) =>
        prompt.UserPrompt[(prompt.UserPrompt.LastIndexOf(RagPromptFormat.QuestionLabel, StringComparison.Ordinal) + RagPromptFormat.QuestionLabel.Length)..].Trim();

    [Fact]
    public async Task The_model_is_asked_the_question_exactly_as_typed_even_when_a_word_is_unknown()
    {
        var rag = new TestRag();
        await rag.LoadSamplesAsync();

        // "contractors" occurs nowhere; "contracted" does. The question must not become "Are contracted covered …".
        var preparation = await rag.Answers.PrepareAsync("Are contractors covered by this policy?", documentIds: null);

        Assert.Equal("Are contractors covered by this policy?", QuestionLine(preparation.Prompt));
        Assert.Null(preparation.Search.CorrectedFrom);
    }

    [Fact]
    public async Task A_typo_that_finds_nothing_is_corrected_for_retrieval_but_the_model_still_gets_the_original_question()
    {
        var rag = new TestRag();
        await rag.LoadSamplesAsync();

        var preparation = await rag.Answers.PrepareAsync("parentel", documentIds: null);

        Assert.Equal("parentel", preparation.Search.CorrectedFrom);
        Assert.NotEmpty(preparation.Prompt.ContextChunks);
        Assert.Contains(preparation.Prompt.ContextChunks, p => p.Chunk.Text.Contains("parental", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("parentel", QuestionLine(preparation.Prompt));
    }

    [Fact]
    public async Task Passages_are_numbered_in_rank_order_matching_the_search_hits()
    {
        var rag = new TestRag();
        await rag.LoadSamplesAsync();

        var preparation = await rag.Answers.PrepareAsync("How many days of annual leave do I get?", documentIds: null);

        var passages = preparation.Prompt.ContextChunks;
        Assert.InRange(passages.Count, 1, 5);
        Assert.Equal(Enumerable.Range(1, passages.Count), passages.Select(p => p.Rank));
        Assert.Equal(preparation.Search.Hits.Take(passages.Count).Select(h => h.Chunk.Id), passages.Select(p => p.Chunk.Id));
        for (var i = 0; i < passages.Count; i++)
        {
            Assert.Contains($"[{i + 1}] Source: {passages[i].Chunk.DocumentTitle}", preparation.Prompt.UserPrompt, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Only_passages_from_the_selected_document_reach_the_model()
    {
        var rag = new TestRag();
        await rag.LoadSamplesAsync();
        var expenses = rag.Documents.GetAll().Single(d => d.Title.Contains("Expense", StringComparison.Ordinal));

        var preparation = await rag.Answers.PrepareAsync("How many days?", new HashSet<Guid> { expenses.Id });

        Assert.NotEmpty(preparation.Prompt.ContextChunks);
        Assert.All(preparation.Prompt.ContextChunks, p => Assert.Equal(expenses.Id, p.Chunk.DocumentId));
    }

    [Fact]
    public async Task When_nothing_is_retrieved_the_model_is_not_called_and_the_not_found_answer_is_given()
    {
        var chat = new CountingChatClient();
        var rag = new TestRag(chat: chat);
        await rag.LoadSamplesAsync();

        var preparation = await rag.Answers.PrepareAsync("Who won the 1998 football world cup?", documentIds: null);
        var answer = new StringBuilder();
        await foreach (var update in rag.Answers.StreamAsync(preparation))
        {
            answer.Append(update.Text);
        }

        Assert.Empty(preparation.Prompt.ContextChunks);
        Assert.False(preparation.CallsModel);
        Assert.Equal(RagPromptFormat.NotFoundAnswer, answer.ToString());
        Assert.Equal(0, chat.Calls);
    }

    [Fact]
    public async Task When_passages_are_found_the_model_is_called_once()
    {
        var chat = new CountingChatClient();
        var rag = new TestRag(chat: chat);
        await rag.LoadSamplesAsync();

        var preparation = await rag.Answers.PrepareAsync("What is the hotel limit per night?", documentIds: null);
        await foreach (var _ in rag.Answers.StreamAsync(preparation))
        {
        }

        Assert.Equal(1, chat.Calls);
    }

    [Fact]
    public async Task The_same_document_under_two_names_does_not_fill_the_prompt_with_duplicate_passages()
    {
        var rag = new TestRag();
        var policy = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "SampleData", "leave-policy.md"));
        var chunking = new ChunkingOptions();
        await rag.Ingestion.IngestAsync(new IngestionRequest("a.md", policy, "test", chunking));
        await rag.Ingestion.IngestAsync(new IngestionRequest("b.md", policy, "test", chunking));

        var preparation = await rag.Answers.PrepareAsync("How many days of annual leave do I get?", documentIds: null);

        var texts = preparation.Prompt.ContextChunks.Select(p => p.Chunk.Text).ToList();
        Assert.True(texts.Count > 1);
        Assert.Equal(texts.Count, texts.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>
    /// Review finding RPOC-002, reproduced setting: a 2,048-token Ollama window (768-token prompt budget) and documents
    /// indexed in 4,000-character chunks. Before the fix, the best passage didn't fit, every passage was dropped and the
    /// user was told nothing matched. Now the best passage is shortened and the model is asked.
    /// </summary>
    [Fact]
    public async Task With_a_small_context_window_a_long_best_passage_is_shortened_and_the_model_is_still_asked()
    {
        var budget = InfrastructureServiceCollectionExtensions.MaxPromptTokens(
            new AiOptions { ChatProvider = ChatProvider.Ollama, Ollama = { ContextWindow = 2048, MaxOutputTokens = 1024 } });
        var chat = new CountingChatClient();
        var rag = new TestRag(chat: chat, prompt: new PromptOptions { MaxPromptTokens = budget });
        await rag.LoadSamplesAsync(new ChunkingOptions { ChunkSize = 4000, ChunkOverlap = 0 });

        var preparation = await rag.Answers.PrepareAsync("How many days of annual leave do I get?", documentIds: null);
        await foreach (var _ in rag.Answers.StreamAsync(preparation))
        {
        }

        Assert.Equal(768, budget);
        Assert.True(preparation.CallsModel);
        Assert.False(preparation.NothingFit);
        Assert.NotNull(preparation.Prompt.ShortenedChunk);
        Assert.Contains("Leave", preparation.Prompt.ContextChunks[0].Chunk.DocumentTitle, StringComparison.Ordinal);
        Assert.InRange(preparation.Prompt.EstimatedTokens, 1, budget);
        Assert.Equal(1, chat.Calls);
    }

    /// <summary>An unchecked budget too small for any passage: the reply says so instead of claiming nothing was found.</summary>
    [Fact]
    public async Task When_no_matching_passage_fits_the_reply_says_so_instead_of_not_found()
    {
        var chat = new CountingChatClient();
        var rag = new TestRag(chat: chat, prompt: new PromptOptions { MaxPromptTokens = 300 });
        await rag.LoadSamplesAsync();

        var preparation = await rag.Answers.PrepareAsync("How many days of annual leave do I get?", documentIds: null);
        var answer = new StringBuilder();
        await foreach (var update in rag.Answers.StreamAsync(preparation))
        {
            answer.Append(update.Text);
        }

        Assert.True(preparation.NothingFit);
        Assert.False(preparation.CallsModel);
        Assert.Equal(AnswerService.PassagesTooLongAnswer, answer.ToString());
        Assert.False(RagPromptFormat.IsNotFoundAnswer(answer.ToString()));
        Assert.Equal(0, chat.Calls);
    }

    [Fact]
    public async Task Passages_that_do_not_fit_the_prompt_budget_are_left_out_and_reported()
    {
        var rag = new TestRag(prompt: new PromptOptions { MaxPromptTokens = 600 });
        await rag.LoadSamplesAsync(new ChunkingOptions { ChunkSize = 1500, ChunkOverlap = 0 });

        var preparation = await rag.Answers.PrepareAsync("annual leave sick leave parental leave days", documentIds: null);

        Assert.NotEmpty(preparation.Prompt.DroppedChunks);
        Assert.True(preparation.Prompt.EstimatedTokens <= 600);
        Assert.Equal(preparation.Sources.PassageCount, preparation.Prompt.ContextChunks.Count);
    }
}
