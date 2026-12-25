using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AgentTeam.Core.Models;
using AgentTeam.Core.Options;

namespace AgentTeam.Core.Services;

public sealed partial class TaskOrchestratorService
{
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _dispatchGate = new(1, 1);
    private bool Hosted => _runnerOptions.ExecutionMode == RunnerExecutionMode.HostedSimulation;
    private static string Revision() => Guid.NewGuid().ToString("N");
    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private string AdapterType(RuntimeInstance runtime) =>
        Hosted ? runtime.Type == "hosted_simulator" ? "local_pc" : "" : runtime.Type;

    private async Task MigrateSimulatorBindingsAsync(List<RuntimeInstance> runtimes, CancellationToken ct)
    {
        // Older hosted builds used local_pc for both the simulator and real workstations.
        var ids = runtimes.Where(r => r.Type is "local_pc" or "hosted_simulator" &&
                r.Id.StartsWith("rt-sim-", StringComparison.Ordinal) && r.Device is null &&
                r.Engine == "Hosted simulator" && r.LauncherCommand == "simulation" && r.Endpoint == "In-process simulation")
            .Select(r => r.Id).ToHashSet();
        if (ids.Count == 0) return;
        foreach (var agent in await _dataStore.GetAgentsAsync(ct))
        {
            var current = ids.Contains(agent.DefaultRuntimeId) && agent.RuntimeType == "local_pc";
            bool Legacy(AgentVersion v) => v.RuntimeType == "local_pc" && ids.Contains(v.DefaultRuntimeId ?? agent.DefaultRuntimeId);
            if (!current && !agent.Versions.Any(Legacy)) continue;
            await _dataStore.UpsertAgentAsync(agent with
            {
                RuntimeType = current ? "hosted_simulator" : agent.RuntimeType,
                Versions = agent.Versions.Select(v => Legacy(v) ? v with { RuntimeType = "hosted_simulator" } : v).ToList()
            }, ct);
        }
        foreach (var task in await _dataStore.GetTasksAsync(ct))
            if (task.RuntimeType == "local_pc" && ids.Contains(task.RuntimeId))
                await _dataStore.UpsertTaskAsync(task with { RuntimeType = "hosted_simulator" }, ct);
        foreach (var run in await _dataStore.GetRunsAsync(ct))
            if (run.RuntimeType == "local_pc" && ids.Contains(run.RuntimeId))
                await _dataStore.UpsertRunAsync(run with { RuntimeType = "hosted_simulator" }, ct);
        foreach (var runtime in runtimes.Where(r => r.Type == "local_pc" && ids.Contains(r.Id)))
            await _dataStore.UpsertRuntimeAsync(runtime with { Type = "hosted_simulator" }, ct);
    }

    private async Task ValidateBindingAsync(string type, string id, List<string> tools, CancellationToken ct)
    {
        if (!Hosted)
        {
            if (tools.Any(RunnerActions.IsManaged)) throw new ArgumentException("Managed tools require a paired runner.");
            return;
        }
        var rt = await _dataStore.GetRuntimeAsync(id, ct);
        if (rt is null || rt.Type != type || (rt.Device is null && rt.Type != "hosted_simulator"))
            throw new ArgumentException("Choose an instance matching the agent's pinned runtime type.");
        if (rt.Device != null && CheckDevice(rt, tools) is { } error) throw new ArgumentException(error);
        if (rt.Device == null && tools.Any(RunnerActions.IsManaged))
            throw new ArgumentException("Managed tools require a paired runner.");
    }

    public async Task<PairInvitation> InviteDeviceAsync(PairRequest request, CancellationToken ct)
    {
        if (!Hosted || request.Type is not ("local_pc" or "devbox") ||
            string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 64 ||
            request.MaxConcurrentRuns is < 1 or > 4 || request.RunTimeoutMinutes is < 1 or > 120)
            throw new ArgumentException("Select a PC or Dev Box, a name, 1-4 slots and a 1-120 minute timeout.");

        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var id = "device-" + Digest(code);
        var expiry = _clock.GetUtcNow().AddMinutes(10);
        await _dataStore.UpsertRuntimeAsync(new RuntimeInstance
        {
            Id = id, Name = request.Name.Trim(), Type = request.Type, Engine = "Agency Copilot",
            Device = new("invited", expiry), Revision = Revision(), IsMvpSupported = false,
            AvailabilityLabel = "Awaiting pairing", Connectivity = "unknown",
            Endpoint = "Outbound HTTPS", ConnectionMode = "outbound_pairing",
            FilesystemScope = "Device-approved workspaces", Capabilities = [], UnsupportedCapabilities = [],
            MaxConcurrentRuns = request.MaxConcurrentRuns, RunTimeoutMinutes = request.RunTimeoutMinutes
        }, ct);
        await AuditAsync("device.invited", "runtime", id, $"Invited {request.Type}", ct);
        await NotifyAsync("state_changed", id, ct);
        return new(id, code, expiry);
    }

    private static bool ValidProfile(RunnerProfile profile) =>
        profile.ExecutionProtocol is "jsonl" or "acp" &&
        profile.Type is "local_pc" or "devbox" && profile.Platform is { Length: > 0 and <= 80 } &&
        profile.AgencyVersion is { Length: > 0 and <= 64 } && profile.Workspaces is { Length: > 0 and <= 16 } &&
        profile.Workspaces.All(RunnerActions.ValidAlias) &&
        profile.Workspaces.Distinct(StringComparer.OrdinalIgnoreCase).Count() == profile.Workspaces.Length &&
        profile.ScratchReportDays is >= 1 and <= 365 &&
        (profile.ManagedTools == null || profile.ManagedTools is { Length: <= 128 } managed &&
            (managed.Length == 0 || profile.Type == "local_pc") &&
            managed.All(RunnerActions.IsManaged) && managed.Distinct().Count() == managed.Length &&
            managed.Sum(t => t.Length) <= 20000) &&
        (profile.Delegated
            ? (!profile.WorkCenter || profile.ShareReports) && profile.ExecutionProtocol == "acp" &&
              profile.SupportsMemory && profile.ManagedTools is { Length: 0 } &&
              !profile.AllowRead && !profile.AllowWrite && profile.Actions == null && profile.Dependencies == null &&
              !profile.DiscoverRepositories && profile.Repositories == null
            : ValidManagedProfile(profile));

    private static bool ValidManagedProfile(RunnerProfile profile) =>
        RunnerActions.HasPrerequisites(profile.Tools()) &&
        (profile.ExecutionProfile is null ? profile.Actions is null :
            profile.AllowRead && Regex.IsMatch(profile.ExecutionProfile, @"\A[a-zA-Z0-9_-]{1,40}\z") &&
            profile.Actions is { Length: > 0 and <= 24 } actions &&
            actions.Distinct().Count() == actions.Length &&
            actions.All(a => RunnerActions.IsCheck(a) || RunnerActions.IsGit(a) || RunnerActions.IsScript(a))) &&
        (!profile.AllowWrite && profile.Actions == null || profile.Workspaces.Length == 1) &&
        ValidRepositories(profile) && ValidDependencies(profile);

    private static bool ValidRepositories(RunnerProfile profile)
    {
        if (profile.DiscoverRepositories)
        {
            if (profile.ExecutionProfile != "workspace" || profile.Repositories is not { } inventory ||
                inventory.Length > RunnerActions.MaxRepositories || profile.Actions is not { } ceiling ||
                !ceiling.SequenceEqual(RunnerActions.WorkspaceActions(ceiling.Contains("build_project"),
                    profile.AllowWrite, ceiling.Contains("create_pr")))) return false;
            return inventory.All(r => r != null && RunnerActions.ValidAlias(r.Alias) &&
                r.Provider is "github" or "azure_devops" && r.Identity != null &&
                Regex.IsMatch(r.Identity, @"\A[A-F0-9]{64}\z") &&
                (r.BaseBranch == null || RunnerActions.ValidBranch(r.BaseBranch)) &&
                r.Actions != null && r.Actions.SequenceEqual(ceiling.Where(a => a != "create_pr" || r.BaseBranch != null))) &&
                inventory.Select(r => r.Alias).Distinct(StringComparer.OrdinalIgnoreCase).Count() == inventory.Length &&
                inventory.Select(r => r.Identity).Distinct().Count() == inventory.Length;
        }
        if (profile.Repositories == null) return true;
        var repos = profile.Repositories;
        return profile.Actions != null && profile.Dependencies != null &&
            repos.Length is > 0 and <= RunnerActions.MaxRepositories &&
            repos.All(r => r is { Identity: null, BaseBranch: null, HasOverride: false } &&
                RunnerActions.ValidAlias(r.Alias) && r.Provider is "github" or "azure_devops" &&
                r.Actions is { Length: > 0 and <= 24 } && !r.Actions.Contains("deploy") &&
                r.Actions.Distinct().Count() == r.Actions.Length &&
                RunnerActions.HasPrerequisites(["fs_read", "fs_write", .. r.Actions])) &&
            repos.Select(r => r.Alias).Distinct(StringComparer.OrdinalIgnoreCase).Count() == repos.Length &&
            repos.SelectMany(r => r.Actions).ToHashSet().SetEquals(profile.Actions);
    }

    private static bool ValidDependencies(RunnerProfile profile)
    {
        var actions = profile.Actions ?? [];
        if (profile.DiscoverRepositories)
            return profile.Dependencies is { } tools && tools.All(t => t is { Status: "found" or "missing" }) &&
                tools.Select(t => t.Name).SequenceEqual(RunnerActions.WorkspaceTools(actions)) &&
                (!profile.Ready || tools[0].Status == "found");
        var hasCommands = actions.Any(a => RunnerActions.IsCheck(a) || RunnerActions.IsScript(a));
        if (profile.Dependencies is not { } dependencies) return !hasCommands;
        if (dependencies.Length > 8 || dependencies.Any(d =>
            d is not { Status: "found" } && (profile.Ready || d is not { Status: "missing" }))) return false;

        // Command lines stay on the device. Only their distinct tool names are registered.
        var names = dependencies.Select(d => d.Name).ToArray();
        var native = names.Where(RunnerActions.IsNativeTool).Distinct().Order(StringComparer.Ordinal).ToArray();
        return hasCommands == (native.Length > 0) &&
            names.SequenceEqual(native.Concat(RunnerActions.RequiredGitTools(actions, profile.Repositories)));
    }

    public async Task<DeviceGrant?> PairDeviceAsync(string code, RunnerProfile profile, CancellationToken ct)
    {
        if (!Hosted || code.Length != 32 || profile == null || (!profile.ShareReports && !profile.Delegated) || !ValidProfile(profile) ||
            profile.DiscoverRepositories && profile.Repositories!.Length != 0) return null;
        var rt = await _dataStore.GetRuntimeAsync("device-" + Digest(code), ct);
        if (rt?.Device is not { Status: "invited" } invitation ||
            invitation.PairUntil <= _clock.GetUtcNow() || profile.Type != rt.Type ||
            (profile.Delegated || profile.AllowWrite || profile.Actions != null) && rt.MaxConcurrentRuns != 1) return null;

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var fingerprint = Digest(token);
        var paired = rt with
        {
            Device = invitation with { Status = "pending", Profile = profile, Fingerprint = fingerprint },
            FilesystemScope = profile.Delegated ? "Local Copilot account" : rt.FilesystemScope,
            Revision = Revision(), AvailabilityLabel = "Awaiting owner approval",
            Capabilities = [.. profile.Tools(), .. profile.ManagedTools ?? []]
        };
        if (!await _dataStore.TryUpdateDeviceAsync(paired, rt.Revision!, ct)) return null;
        await AuditAsync("device.paired", "runtime", rt.Id, "Device awaiting approval", ct);
        await NotifyAsync("state_changed", rt.Id, ct);
        return new(rt.Id, token, fingerprint);
    }

    public async Task<bool> AuthenticateDeviceAsync(string id, string token, CancellationToken ct)
    {
        if (!Hosted || token.Length != 64 || id.Length != 71) return false;
        var runtime = await _dataStore.GetRuntimeAsync(id, ct);
        return runtime?.Device is { Status: "active", Fingerprint: { } fingerprint } &&
            CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(fingerprint), Encoding.ASCII.GetBytes(Digest(token)));
    }

    public async Task<bool> ReviewRepositoryAsync(string id, RepositoryDecision decision, CancellationToken ct)
    {
        if (!Hosted) return false;
        await _dispatchGate.WaitAsync(ct);
        try
        {
            var rt = await _dataStore.GetRuntimeAsync(id, ct);
            if (rt?.Device is not { Status: "active", Profile: { DiscoverRepositories: true, Repositories: { } repos } } device ||
                !repos.Any(r => r.Alias == decision.Alias && r.Identity == decision.Identity)) return false;
            var trusted = (device.TrustedRepositories ?? []).ToHashSet();
            if (decision.Trust == trusted.Contains(decision.Identity)) return false;
            if (decision.Trust) trusted.Add(decision.Identity);
            else
            {
                if ((await _dataStore.GetOpenDispatchesAsync(ct)).Any(run => run.RuntimeId == id && run.Dispatch!.AttemptId != null))
                    return false;
                trusted.Remove(decision.Identity);
            }
            var updated = rt with { Device = device with { TrustedRepositories = [.. trusted] }, Revision = Revision() };
            if (!await _dataStore.TryUpdateDeviceAsync(updated, rt.Revision!, ct)) return false;
            var action = decision.Trust ? "trusted" : "untrusted";
            await AuditAsync($"repository.{action}", "runtime", id, $"{decision.Alias} {action}: {decision.Identity}", ct);
            await NotifyAsync("state_changed", id, ct);
            return true;
        }
        finally { _dispatchGate.Release(); }
    }

    public async Task<RuntimeInstance?> ManageDeviceAsync(string id, string action, string? fingerprint, CancellationToken ct)
    {
        await _dispatchGate.WaitAsync(ct);
        try
        {
            var rt = await _dataStore.GetRuntimeAsync(id, ct);
            if (!Hosted || rt?.Device is not { } device) return null;
            if (action is "delegate" or "delegate-shared" or "work-center")
            {
                var workCenter = action == "work-center";
                if (device.Status != "active" || device.Fingerprint != fingerprint || rt.MaxConcurrentRuns != 1 ||
                    device.Profile is not { WorkCenter: false } existing ||
                    (existing.Delegated ? !workCenter : rt.Type != "local_pc") ||
                    (await _dataStore.GetOpenDispatchesAsync(ct)).Any(run => run.RuntimeId == id)) return null;
                var profile = existing.AsDelegated(workCenter || action == "delegate-shared", workCenter) with { Ready = false };
                var delegated = rt with
                {
                    Device = device with { Profile = profile }, Revision = Revision(), Connectivity = "offline",
                    LastHeartbeatAt = null, AvailabilityLabel = "Waiting for delegated runner",
                    ExecutionProtocol = "acp", Capabilities = [], FilesystemScope = "Local Copilot account"
                };
                if (!await _dataStore.TryUpdateDeviceAsync(delegated, rt.Revision!, ct)) return null;
                await AuditAsync("device.delegated", "runtime", id,
                    $"All agents inherit local Copilot. Work Center automation: {workCenter}. Report sharing allowed: {profile.ShareReports}.", ct);
                await NotifyAsync("state_changed", id, ct);
                return delegated;
            }
            if (action is "approve" or "enable" && (device.Profile == null || !ValidProfile(device.Profile))) return null;
            var status = (action, device.Status) switch
            {
                ("approve", "pending") when device.PairUntil > _clock.GetUtcNow() &&
                    device.Fingerprint != null && device.Fingerprint == fingerprint => "active",
                ("disable", "active") => "disabled",
                ("enable", "disabled") => "active",
                ("revoke", not "revoked") => "revoked",
                _ => null
            };
            if (status is null) return null;
            var updated = rt with
            {
                Device = device with { Status = status, Fingerprint = status == "revoked" ? null : device.Fingerprint },
                IsMvpSupported = status == "active", Connectivity = "offline", Revision = Revision(), LastHeartbeatAt = null,
                AvailabilityLabel = status == "active" ? "Waiting for heartbeat" : status
            };
            if (!await _dataStore.TryUpdateDeviceAsync(updated, rt.Revision!, ct)) return null;
            if (status != "active")
            {
                foreach (var run in (await _dataStore.GetOpenDispatchesAsync(ct)).Where(r => r.RuntimeId == id))
                    await InterruptAsync(run, $"Runner {status}.", ct);
            }
            await AuditAsync($"device.{action}", "runtime", id, $"Runner {status}", ct);
            await NotifyAsync("state_changed", id, ct);
            return updated;
        }
        finally { _dispatchGate.Release(); }
    }

    private bool IsOnline(RuntimeInstance rt) =>
        rt.Device is { Status: "active", Profile: { Ready: true } profile } && (profile.ShareReports || profile.Delegated) && rt.Connectivity == "online" &&
        DateTimeOffset.TryParse(rt.LastHeartbeatAt, out var last) && last.AddSeconds(90) > _clock.GetUtcNow();

    private string? CheckDevice(RuntimeInstance rt, List<string> tools)
    {
        if (!Hosted || rt.Device is not { Status: "active", Profile: { } profile })
            return "Runner is not approved or has been disabled.";
        if (!profile.ShareReports && !profile.Delegated) return "Report sharing is required. Update and restart this runner without re-pairing.";
        if (!ValidProfile(profile)) return "Incompatible runner profile. Update the runner and pair again.";
        // Existing agents keep their managed grants for history. None authorizes a delegated tool call.
        if (profile.Delegated)
            return tools.Contains(RunnerActions.ShareReport) && !profile.Allows(tools)
                ? "Report sharing requires a sharing-enabled delegated runner and no managed grants." : null;
        return !profile.Allows(tools)
            ? "Review unavailable or changed tools. Native grants require filesystem read; publishing requires edit, commit, push and PR in order."
            : null;
    }

    private static string? CheckWorkspace(RuntimeInstance rt, string? workspace, string[]? repositories, List<string> tools)
    {
        if (rt.Device?.Profile is { Delegated: true } delegated)
            return repositories == null && (workspace == RunnerProfile.Scratch || delegated.Workspaces.Contains(workspace))
                ? null : "Choose scratch or a registered starting directory for delegated execution.";
        if (workspace == RunnerProfile.Scratch)
            return rt.Device?.Profile?.AllowsScratch(tools, repositories) == true ? null :
                "Scratch sessions require a V2 runner, no repositories and no native tool grants.";
        if (workspace == null || rt.Device?.Profile is not { } profile || !profile.Workspaces.Contains(workspace))
            return "Choose a workspace approved on the selected runner.";
        return rt.Device.AllowsRepositories(repositories) ? null : "Select one or more distinct repositories approved for this workspace.";
    }

    public async Task ReconcileDevicesAsync(CancellationToken ct)
    {
        if (!Hosted) return;
        await _dispatchGate.WaitAsync(ct);
        try
        {
            var now = _clock.GetUtcNow();
            var devices = (await _dataStore.GetRuntimesAsync(ct)).Where(r => r.Device != null).ToDictionary(r => r.Id);
            foreach (var rt in devices.Values)
            {
                var device = rt.Device!;
                var expired = device.Status is "invited" or "pending" && device.PairUntil <= now;
                var hasHeartbeat = DateTimeOffset.TryParse(rt.LastHeartbeatAt, out var last);
                var lost = device.Status == "active" && rt.Connectivity != "offline" && hasHeartbeat && last.AddSeconds(90) <= now;
                var reconnecting = !lost && rt.Connectivity == "online" && hasHeartbeat && last.AddSeconds(50) <= now;
                if (!expired && !lost && !reconnecting) continue;
                var updated = rt with
                {
                    Revision = Revision(), Connectivity = reconnecting ? "unknown" : "offline",
                    AvailabilityLabel = expired ? "Expired" : reconnecting ? "Reconnecting" : "Offline",
                    Device = expired ? device with { Status = "expired", Fingerprint = null } : device
                };
                if (await _dataStore.TryUpdateDeviceAsync(updated, rt.Revision!, ct))
                    await NotifyAsync("state_changed", rt.Id, ct);
            }
            foreach (var run in await _dataStore.GetOpenDispatchesAsync(ct))
            {
                var dispatch = run.Dispatch!;
                if (!devices.TryGetValue(run.RuntimeId, out var rt) || rt.Device!.Status != "active")
                    await InterruptAsync(run, "Runner is no longer active.", ct);
                else if (dispatch.Approval is { Consumed: false } pending && pending.ExpiresAt <= now)
                    await InterruptAsync(run, "Action approval expired.", ct);
                else if ((dispatch.LeaseUntil ?? dispatch.QueueUntil) <= now)
                    await InterruptAsync(run, dispatch.AttemptId is null ? "Queue deadline expired." : "Execution lease expired.", ct);
            }
        }
        finally { _dispatchGate.Release(); }
    }
}
