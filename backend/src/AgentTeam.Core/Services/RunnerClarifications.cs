using AgentTeam.Core.Models;

namespace AgentTeam.Core.Services;

public sealed partial class TaskOrchestratorService
{
    public async Task<ClarificationReply?> RequestClarificationAsync(string id, ClarificationRequest request, CancellationToken ct)
    {
        if (!Hosted || request.Attempt is not { RunId.Length: > 0, AttemptId.Length: > 0 } ||
            request.Number < 1 || !ClarificationRequest.ValidQuestion(request.Question, request.Choices)) return null;
        await _dispatchGate.WaitAsync(ct);
        try
        {
            var run = await _dataStore.GetRunAsync(request.Attempt.RunId, ct);
            var now = _clock.GetUtcNow();
            if (run?.Dispatch is not { LeaseUntil: { } lease } dispatch || lease <= now || run.RuntimeId != id ||
                dispatch.AttemptId != request.Attempt.AttemptId || run.EndedAt != null ||
                await _dataStore.GetRuntimeAsync(id, ct) is not { Device: { Status: "active", Profile.ExecutionProtocol: "acp" },
                    RunTimeoutMinutes: { } timeout })
                return null;
            if (run.State == "cancelling") return new(Cancel: true);
            if (run.State is not ("running" or "waiting") || dispatch.Approval is { Consumed: false } or { Approved: false })
                return null;

            var history = dispatch.Clarifications ?? [];
            if (request.Number == history.Length)
            {
                var current = history[^1];
                if (!current.Request.Matches(request)) return null;
                // A lost poll response can be repeated. An answer is context, never a tool permit.
                if (current.Consumed) return new(current.Answer);
                if (run.State != "waiting") return null;
                if (current.Answer == null || request.ExpiresAt <= now) return new();
                var resumed = AppendEvent(run, "clarification_consumed", $"Runner received clarification #{request.Number}.");
                var answered = history.ToArray();
                answered[^1] = current with { Consumed = true };
                resumed = resumed with { Dispatch = dispatch with { Clarifications = answered } };
                return await SaveDispatchAsync(run, resumed, ct) ? new(current.Answer) : null;
            }

            if (run.State != "running" || request.Number != history.Length + 1 || request.ExpiresAt <= now ||
                request.ExpiresAt > now.AddMinutes(timeout + 1) ||
                history.Length > 0 && history[0].Request.ExpiresAt != request.ExpiresAt) return null;
            var waiting = AppendEvent(run, "clarification_requested", $"Waiting for your input on question #{request.Number}.");
            waiting = waiting with { Dispatch = dispatch with { Clarifications = [.. history, new(request)] } };
            return await SaveDispatchAsync(run, waiting, ct) ? new() : null;
        }
        finally { _dispatchGate.Release(); }
    }

    public async Task<bool> AnswerClarificationAsync(string id, ClarificationAnswer answer, CancellationToken ct)
    {
        if (!Hosted || answer.Attempt?.RunId != id || !ClarificationRequest.ValidAnswer(answer.Answer)) return false;
        await _dispatchGate.WaitAsync(ct);
        try
        {
            var run = await _dataStore.GetRunAsync(id, ct);
            var now = _clock.GetUtcNow();
            if (run is not { State: "waiting", EndedAt: null, Dispatch: { LeaseUntil: { } lease,
                    Clarifications: { Length: > 0 } history } dispatch } || lease <= now ||
                history[^1] is not { Consumed: false, Answer: null } current ||
                current.Request.Attempt != answer.Attempt || current.Request.Number != answer.Number ||
                current.Request.ExpiresAt <= now || dispatch.AttemptId != answer.Attempt.AttemptId ||
                (await _dataStore.GetRuntimeAsync(run.RuntimeId, ct))?.Device?.Status != "active") return false;

            var next = AppendEvent(run, "clarification_answered", $"Owner answered question #{answer.Number}.");
            next.Events[^1] = next.Events[^1] with { Actor = "owner" };
            var answered = history.ToArray();
            answered[^1] = current with { Answer = answer.Answer.Trim() };
            next = next with { Dispatch = dispatch with { Clarifications = answered } };
            if (!await SaveDispatchAsync(run, next, ct)) return false;
            await AuditAsync("clarification.answered", "run", id, $"Answered question #{answer.Number}.", ct);
            return true;
        }
        finally { _dispatchGate.Release(); }
    }
}
