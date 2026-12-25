using System.Collections.Concurrent;
using System.Text.Json;
using AgentTeam.Core.Models;

namespace AgentTeam.Core.Services;

public sealed partial class TaskOrchestratorService
{
    // Synthesis is a short-lived, one-shot RPC. Never enqueue a task or replay a question
    // after a restart. The question and evidence are already durable before this request.
    private sealed record PendingQuestion(string AgentId, int Version, string Revision, RunnerQuestion Request,
        TaskRecord[] Workspaces)
    {
        public volatile bool Claimed;
        public TaskCompletionSource<string?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly ConcurrentDictionary<string, PendingQuestion> _questions = new();

    private static bool CanReadEvidence(RuntimeInstance runtime, TaskRecord task) =>
        task.RuntimeId == runtime.Id && CheckWorkspace(runtime, task.Workspace, task.Repositories, []) == null &&
        task.RepositoryBinding == runtime.Device!.Profile!.Binding(task.Repositories);

    private async Task SynthesizeAsync(AgentDefinition agent, AgentNotebook book, string? turnId, AgentMemory[] entries,
        Dictionary<string, MemorySource> sources, CancellationToken ct)
    {
        var thread = book.Threads.SingleOrDefault(t => t.Turns.Any(turn => turn.Id == turnId))
            ?? throw new ArgumentException("Question not found.");
        var index = thread.Turns.FindIndex(t => t.Id == turnId);
        var turn = thread.Turns[index];
        var evidence = turn.EvidenceIds.Select(id => entries.SingleOrDefault(m => m.Id == id)).OfType<AgentMemory>().ToArray();
        if (turn.Answer != null || evidence.Length == 0 || evidence.Length != turn.EvidenceIds.Length || evidence.Any(m => m.NeedsReview))
            throw new ArgumentException("This question has already been answered or has insufficient retained evidence.");

        var id = agent.DefaultRuntimeId;
        var runtime = await _dataStore.GetRuntimeAsync(id, ct);
        if (!Hosted || agent.Lifecycle != "active" || runtime == null || runtime.Type != agent.RuntimeType ||
            !IsOnline(runtime) || runtime.Device?.Profile?.SupportsMemory != true)
            throw new ArgumentException("Copilot synthesis requires an active agent with an online V2.1 paired runner.");
        var workspaces = evidence.SelectMany(m => m.SourceRunIds).Distinct().Select(key => sources[key].Task).ToArray();
        if (workspaces.Any(task => !CanReadEvidence(runtime, task)))
            throw new ArgumentException("Evidence from another runner or an unavailable checkout cannot be sent to this device.");

        var questions = thread.Turns.Take(index + 1).TakeLast(3)
            .Where(t => t.EvidenceIds.Intersect(turn.EvidenceIds).Any())
            .Select(t => t.Question);
        var context = $"Questions (last is current): {JsonSerializer.Serialize(questions)}\n{EvidenceContext(evidence)}";
        var pending = new PendingQuestion(agent.Id, agent.CurrentVersion, book.Revision,
            new(Guid.NewGuid().ToString(), context), workspaces);
        if (!_questions.TryAdd(id, pending)) throw new ArgumentException("This runner is already answering a question.");
        try
        {
            WakeRunner(id);
            var answer = await pending.Result.Task.WaitAsync(TimeSpan.FromSeconds(70), ct);
            if (string.IsNullOrWhiteSpace(answer))
                throw new ArgumentException("Copilot could not answer. The recorded evidence is still available.");
            thread.Turns[index] = turn with { Answer = answer };
        }
        catch (TimeoutException)
        {
            throw new ArgumentException("Runner busy or unavailable. The recorded evidence is still available.");
        }
        finally { _questions.TryRemove(id, out _); }
    }

    private async Task<RunnerQuestion?> ClaimQuestionAsync(RuntimeInstance runtime, CancellationToken ct)
    {
        if (!_questions.TryGetValue(runtime.Id, out var pending) || pending.Claimed) return null;
        var agent = await _dataStore.GetAgentAsync(pending.AgentId, ct);
        var book = await _dataStore.GetNotebookAsync(pending.AgentId, ct);
        if (agent is not { Lifecycle: "active" } || agent.DefaultRuntimeId != runtime.Id ||
            agent.CurrentVersion != pending.Version || book?.Revision != pending.Revision ||
            pending.Workspaces.Any(task => !CanReadEvidence(runtime, task)))
        {
            pending.Result.TrySetResult(null);
            return null;
        }
        if (!_questions.TryGetValue(runtime.Id, out var live) || !ReferenceEquals(live, pending)) return null;
        pending.Claimed = true;
        return pending.Request;
    }

    public bool AcceptAnswer(string id, RunnerAnswer answer) =>
        _questions.TryGetValue(id, out var pending) && pending.Claimed && pending.Request.Id == answer.Id &&
        answer.Text is not { Length: > 6000 } && pending.Result.TrySetResult(answer.Text);
}
