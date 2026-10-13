using System.Text;
using RagPoc.Core.Models;

namespace RagPoc.Web.Services;

public enum TurnStatus
{
    Pending,
    Searching,
    Answering,
    Done,
    Stopped,
    Failed,
}

/// <summary>One question and its (streaming) answer. Mutable, so the answer survives navigating away and back.</summary>
public sealed class ConversationTurn(string question, IReadOnlySet<Guid>? documentIds = null)
{
    public Guid Id { get; } = Guid.NewGuid();

    public string Question { get; } = question.Trim();

    /// <summary>Only search these documents (null = all).</summary>
    public IReadOnlySet<Guid>? DocumentIds { get; } = documentIds;

    public TurnStatus Status { get; set; } = TurnStatus.Pending;

    public StringBuilder Answer { get; } = new();

    public SearchResponse? Search { get; set; }

    public IReadOnlyList<int> Citations { get; set; } = [];

    public string? Error { get; set; }

    public TimeSpan? Duration { get; set; }

    public bool IsRunning => Status is TurnStatus.Searching or TurnStatus.Answering;
}

/// <summary>The Ask AI chat of one browser tab (scoped to the Blazor circuit).</summary>
public sealed class AssistantConversation
{
    private readonly List<ConversationTurn> _turns = [];

    public IReadOnlyList<ConversationTurn> Turns => _turns;

    public ConversationTurn Ask(string question, IReadOnlySet<Guid>? documentIds)
    {
        var turn = new ConversationTurn(question, documentIds);
        _turns.Add(turn);
        return turn;
    }

    public void Clear() => _turns.Clear();
}

/// <summary>What the document viewer should show: a document, optionally scrolled to a passage with its matches highlighted.</summary>
public sealed record ViewerRequest(Guid DocumentId, int? FocusStart = null, int? FocusEnd = null, SearchQuery? Query = null);

/// <summary>Opens the single document viewer hosted by the demo layout (scoped to the Blazor circuit).</summary>
public sealed class DocumentViewerState
{
    public ViewerRequest? Current { get; private set; }

    public event Action? Changed;

    public void Open(ViewerRequest request)
    {
        Current = request;
        Changed?.Invoke();
    }

    public void Open(DocumentChunk chunk, SearchQuery? query) =>
        Open(new ViewerRequest(chunk.DocumentId, chunk.StartOffset, chunk.EndOffset, query));

    public void Close()
    {
        Current = null;
        Changed?.Invoke();
    }
}
