using System.Text.RegularExpressions;
using AgentTeam.Core.Models;

namespace AgentTeam.Core.Services;

public sealed partial class TaskOrchestratorService
{
    // Polls are idempotent until the decision is consumed. A lost execution permit must never be replayed.
    public async Task<ApprovalReply?> RequestApprovalAsync(string id, ActionRequest request, CancellationToken ct)
    {
        if (!Hosted || request.Attempt is not { RunId.Length: > 0, AttemptId.Length: > 0 } ||
            request.Number < 1 || !RunnerActions.NeedsApproval(request.Tool) ||
            request.Description is not { Length: > 0 and <= ActionRequest.MaxDescriptionLength } || request.Description.Any(char.IsControl) ||
            request.Digest is not { Length: 64 } || !Regex.IsMatch(request.Digest, @"\A[A-F0-9]{64}\z")) return null;
        await _dispatchGate.WaitAsync(ct);
        try
        {
            var run = await _dataStore.GetRunAsync(request.Attempt.RunId, ct);
            var now = _clock.GetUtcNow();
            if (run?.Dispatch is not { LeaseUntil: { } lease } dispatch || lease <= now ||
                run.RuntimeId != id || dispatch.AttemptId != request.Attempt.AttemptId ||
                run.State is not ("running" or "waiting")) return null;
            var rt = await _dataStore.GetRuntimeAsync(id, ct);
            if (rt?.Device is not { Status: "active", Profile: { } profile }) return null;
            var mcp = RunnerActions.IsMcpApproval(request.Tool);
            var delegated = request.Tool == RunnerActions.CopilotPermission;
            if (request.Details is { } details && (!profile.WorkCenter || !delegated ||
                string.IsNullOrWhiteSpace(details) || details.Length > ActionRequest.MaxDetailsLength || details.Any(char.IsControl))) return null;
            if (delegated != dispatch.Delegated || delegated != profile.Delegated ||
                !delegated && (mcp ? profile.ManagedTools : profile.Actions)?.Contains(request.Tool) != true) return null;
            var previous = dispatch.Approval;
            if (run.State == "waiting")
            {
                if (previous is not { Consumed: false } || previous.Request != request || previous.ExpiresAt <= now) return null;
                if (previous.Approved is null) return new(null);
                var consumed = AppendEvent(run, "approval_consumed",
                    $"{request.Tool}: runner received {(previous.Approved.Value ? "approval" : "rejection")} #{request.Number}.");
                consumed = consumed with { Dispatch = dispatch with { Approval = previous with { Consumed = true } } };
                return await SaveDispatchAsync(run, consumed, ct) ? new(previous.Approved) : null;
            }
            if (request.Number != (previous?.Request.Number ?? 0) + 1 || previous?.Approved == false) return null;
            var selected = profile.Repositories == null ? null : (await _dataStore.GetTaskAsync(run.TaskId, ct))?.Repositories;
            if (dispatch.LocalReportOnly && !mcp && !delegated ||
                !dispatch.LocalReportOnly && !rt.Device.AllowsRepositories(selected) ||
                !delegated && request.Number > RunnerActions.TurnsPerRepository * (selected?.Length ?? 1) ||
                (mcp || selected == null ? request.Repository != null :
                    request.Repository == null || !selected.Contains(request.Repository) ||
                    !profile.Repositories!.Any(r => r.Alias == request.Repository && r.Actions.Contains(request.Tool)))) return null;
            var agent = await _dataStore.GetAgentAsync(run.AgentId, ct);
            var version = agent?.Versions.SingleOrDefault(v => v.Version == run.AgentVersion);
            if (version == null || !delegated && !version.AllowedTools.Contains(request.Tool)) return null;
            var scope = request.Repository == null ? "" : $"[{request.Repository}] ";
            var waiting = AppendEvent(run, "approval_requested",
                $"Approval #{request.Number}: {scope}{request.Tool} - {request.Description} (SHA-256 {request.Digest})");
            waiting = waiting with { Dispatch = dispatch with { Approval = new(request, now.AddMinutes(10)) } };
            return await SaveDispatchAsync(run, waiting, ct) ? new(null) : null;
        }
        finally { _dispatchGate.Release(); }
    }

    public async Task<bool> DecideApprovalAsync(string id, ApprovalDecision decision, CancellationToken ct)
    {
        if (!Hosted) return false;
        await _dispatchGate.WaitAsync(ct);
        try
        {
            var run = await _dataStore.GetRunAsync(id, ct);
            var now = _clock.GetUtcNow();
            if (run is not { State: "waiting", Dispatch: { LeaseUntil: { } lease,
                    Approval: { Approved: null, Consumed: false } approval } dispatch } ||
                lease <= now || approval.ExpiresAt <= now || approval.Request != decision.Request ||
                (await _dataStore.GetRuntimeAsync(run.RuntimeId, ct))?.Device?.Status != "active") return false;
            var action = decision.Approve ? "approved" : "rejected";
            var message = $"Owner {action} {approval.Request.Tool} #{approval.Request.Number}.";
            var next = AppendEvent(run, $"approval_{action}", message);
            next.Events[^1] = next.Events[^1] with { Actor = "owner" };
            next = next with { Dispatch = dispatch with { Approval = approval with { Approved = decision.Approve } } };
            if (!await SaveDispatchAsync(run, next, ct)) return false;
            await AuditAsync($"action.{action}", "run", id, $"{message} {approval.Request.Digest}", ct);
            return true;
        }
        finally { _dispatchGate.Release(); }
    }
}
