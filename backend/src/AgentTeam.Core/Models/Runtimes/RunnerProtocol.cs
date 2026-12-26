namespace AgentTeam.Core.Models;

public sealed record PairRequest(string Name, string Type, int MaxConcurrentRuns = 1, int RunTimeoutMinutes = 30);
public sealed record PairInvitation(string RuntimeId, string Code, DateTimeOffset ExpiresAt);
public sealed record DeviceGrant(string RuntimeId, string Token, string Fingerprint);
public sealed record RunnerDependency(string Name, string Status);
public sealed record RunnerRepository(string Alias, string Provider, string[] Actions,
    string? Identity = null, string? BaseBranch = null, bool HasOverride = false)
{
    public bool SameCheckout(RunnerRepository other) =>
        Alias == other.Alias && Provider == other.Provider && Identity == other.Identity &&
        BaseBranch == other.BaseBranch && HasOverride == other.HasOverride && Actions.SequenceEqual(other.Actions);
}
public sealed record RepositoryDecision(string Alias, string Identity, bool Trust);
public sealed record RunnerProfile(string Type, string[] Workspaces, bool AllowRead, bool ShareReports,
    string Platform, string AgencyVersion, bool Ready, bool AllowWrite = false,
    string? ExecutionProfile = null, string[]? Actions = null, RunnerDependency[]? Dependencies = null,
    RunnerRepository[]? Repositories = null, bool DiscoverRepositories = false,
    string[]? ManagedTools = null, int ScratchReportDays = 30, bool SupportsMemory = false,
    string ExecutionProtocol = "jsonl")
{
    // Null means a pre-V2 worker. An empty inventory still supports scratch sessions.
    public const string Scratch = "@scratch";
    // Reserved outside the managed profile name grammar so older APIs reject it.
    public const string DelegatedProfile = "copilot:delegated";
    public const string WorkCenterProfile = "copilot:work-center";
    public bool WorkCenter => ExecutionProfile == WorkCenterProfile;
    public bool Delegated => ExecutionProfile == DelegatedProfile || WorkCenter;

    public RunnerProfile AsDelegated(bool shareReports, bool workCenter = false) => new(Type, Workspaces, false, shareReports,
        Platform, AgencyVersion, Ready, ExecutionProfile: workCenter ? WorkCenterProfile : DelegatedProfile, ManagedTools: [],
        SupportsMemory: true, ExecutionProtocol: "acp");

    public static bool AcceptsReport(RunnerProfile? profile, string? workspace, IEnumerable<string> grants, string? policy)
    {
        if (profile?.Delegated != true) return policy == null;
        if (profile.WorkCenter && policy == "local") return true;
        var share = (profile.WorkCenter || workspace != Scratch) && profile.ShareReports && grants.Contains(RunnerActions.ShareReport);
        return policy == (share ? "shared" : "local");
    }

    public static bool LocalReportOnly(string? workspace, string? policy) =>
        policy == "local" || workspace == Scratch && policy != "shared";

    public List<string> Tools()
    {
        var tools = new List<string>();
        if (AllowRead) tools.Add("fs_read");
        if (AllowWrite) tools.Add("fs_write");
        if (Actions != null) tools.AddRange(Actions);
        return tools;
    }

    public bool Allows(IEnumerable<string> requested)
    {
        if (Delegated) return !requested.Any() || ShareReports && requested.SequenceEqual([RunnerActions.ShareReport]);
        var native = Tools();
        var grants = requested.ToArray();
        return grants.Distinct().Count() == grants.Length &&
            RunnerActions.HasPrerequisites(grants.Where(native.Contains)) &&
            !grants.Except(native).Except(ManagedTools ?? []).Any();
    }

    public bool AllowsScratch(IEnumerable<string> tools, string[]? repositories) =>
        repositories == null && (WorkCenter ? Allows(tools) : ManagedTools != null && !tools.Except(ManagedTools).Any());

    public bool AllowsRepositories(string[]? selected) => Repositories == null ? selected == null :
        selected is { Length: > 0 } && selected.Length <= Repositories.Length &&
        selected.Distinct().Count() == selected.Length && selected.All(alias => Repositories.Any(r => r.Alias == alias));

    public bool SameRepositories(RunnerProfile other) =>
        Repositories == null ? other.Repositories == null :
        other.Repositories != null && Repositories.Length == other.Repositories.Length &&
        Repositories.Zip(other.Repositories).All(pair => pair.First.SameCheckout(pair.Second));

    // A queued task or recurring schedule must never follow an alias to a different checkout.
    public string? Binding(string[]? selected) => Delegated ? ExecutionProfile : DiscoverRepositories && AllowsRepositories(selected)
        ? string.Join(":", selected!.Select(alias => Repositories!.Single(r => r.Alias == alias).Identity))
        : null;
}

public static class RunnerActions
{
    public const string ShareReport = "share_report";
    public const string CopilotPermission = "copilot_permission";
    public const int MaxRepositories = 32;
    public const int TurnsPerRepository = 32;
    public static bool ValidAlias(string? value) => value != null &&
        System.Text.RegularExpressions.Regex.IsMatch(value, @"\A[a-zA-Z0-9][a-zA-Z0-9_-]{0,39}\z");
    public static bool ValidBranch(string? value) => value is { Length: > 0 and <= 80 } &&
        value.Split('/').All(p => System.Text.RegularExpressions.Regex.IsMatch(p, @"\A[a-zA-Z0-9_][a-zA-Z0-9_.-]*\z") &&
            !p.Contains("..") && !p.EndsWith('.') && !p.EndsWith(".lock", StringComparison.OrdinalIgnoreCase));

    public static bool IsNativeTool(string? name) => name is "dotnet" or "npm" or "node" or "pwsh" or "powershell";

    public static string[] WorkspaceActions(bool checks, bool write, bool publish) =>
        ["git_read", .. checks ? new[] { "build_project", "run_tests", "run_lint" } : [],
         .. write ? new[] { "git_commit" } : [], .. publish ? new[] { "git_push", "create_pr" } : []];

    public static IEnumerable<string> WorkspaceTools(string[] actions)
    {
        yield return "git";
        if (actions.Contains("build_project")) { yield return "dotnet"; yield return "npm"; }
        if (actions.Contains("create_pr")) { yield return "gh"; yield return "az"; }
    }

    public static IEnumerable<string> RequiredGitTools(string[] actions, RunnerRepository[]? repositories = null)
    {
        if (actions.Any(IsGit)) yield return "git";
        if (actions.Contains("deploy") || actions.Contains("create_pr") &&
            (repositories == null || repositories.Any(r => r.Provider == "github" && r.Actions.Contains("create_pr"))))
            yield return "gh";
        if (repositories?.Any(r => r.Provider == "azure_devops" && r.Actions.Contains("create_pr")) == true)
            yield return "az";
    }

    public static bool HasPrerequisites(IEnumerable<string> tools) =>
        (!tools.Any() || tools.Contains("fs_read")) &&
        (!tools.Contains("git_commit") || tools.Contains("fs_write")) &&
        (!tools.Contains("git_push") || tools.Contains("git_commit")) &&
        (!tools.Contains("create_pr") || tools.Contains("git_push"));

    public static bool IsScript(string? name) => name is not null &&
        System.Text.RegularExpressions.Regex.IsMatch(name, @"\Ascript:[a-zA-Z0-9_-]{1,32}\z");

    public static bool IsCheck(string? name) => name is "build_project" or "run_tests" or "run_lint";
    public static bool IsGit(string? name) => name is "git_read" or "git_commit" or "git_push" or "create_pr" or "deploy";
    public static bool IsManaged(string? name) => name != null &&
        System.Text.RegularExpressions.Regex.IsMatch(name,
            @"\A(?:skill:[A-Za-z0-9_-]{1,64}|mcp:[A-Za-z0-9_-]{1,40}:[A-Za-z0-9_.-]{1,100}:(?:read|approve)):[A-F0-9]{64}\z");
    public static bool IsMcpApproval(string? name) => IsManaged(name) && name!.StartsWith("mcp:", StringComparison.Ordinal) &&
        name.Split(':')[3] == "approve";
    public static bool NeedsApproval(string? name) => name == CopilotPermission || IsMcpApproval(name) || IsScript(name) || (IsGit(name) && name != "git_read");
}

// The fingerprint is a verifier, not a bearer credential. Never put pairing codes or device tokens in snapshots.
public sealed record RunnerDevice(string Status, DateTimeOffset PairUntil, string? Fingerprint = null,
    RunnerProfile? Profile = null, string[]? TrustedRepositories = null)
{
    public bool AllowsRepositories(string[]? selected) => Profile?.AllowsRepositories(selected) == true &&
        (!Profile.DiscoverRepositories || selected!.All(alias =>
            Profile.Repositories!.Any(r => r.Alias == alias && r.Identity != null && TrustedRepositories?.Contains(r.Identity) == true)));
}

public sealed record Dispatch(DateTimeOffset QueueUntil, string? AttemptId = null,
    DateTimeOffset? LeaseUntil = null, int Sequence = 0, RunApproval? Approval = null, bool LocalReportOnly = false,
    bool Delegated = false, RunClarification[]? Clarifications = null);
public sealed record Attempt(string RunId, string AttemptId);
public sealed record ClarificationRequest(Attempt Attempt, int Number, string Question, string[] Choices, DateTimeOffset ExpiresAt)
{
    public const string TimeoutMessage = "Task timed out waiting for your input. Provide clarification and retry.";

    public bool Matches(ClarificationRequest other) => Attempt == other.Attempt && Number == other.Number &&
        Question == other.Question && ExpiresAt == other.ExpiresAt && Choices.SequenceEqual(other.Choices);

    public static bool ValidQuestion(string? question, string[]? choices) =>
        question is { Length: <= 1024 } && !string.IsNullOrWhiteSpace(question) && !question.Any(char.IsControl) &&
        choices is { Length: <= 6 } && choices.All(c => c is { Length: <= 256 } && !string.IsNullOrWhiteSpace(c) && !c.Any(char.IsControl)) &&
        choices.Distinct(StringComparer.OrdinalIgnoreCase).Count() == choices.Length;

    public static bool ValidAnswer(string? text) => text is { Length: <= 4000 } && !string.IsNullOrWhiteSpace(text) &&
        !text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'));
}
public sealed record RunClarification(ClarificationRequest Request, string? Answer = null, bool Consumed = false);
public sealed record ClarificationAnswer(Attempt Attempt, int Number, string Answer);
public sealed record ClarificationReply(string? Answer = null, bool Cancel = false);
public sealed record ActionRequest(Attempt Attempt, int Number, string Tool, string Description, string Digest,
    string? Repository = null, string? Details = null)
{
    public const int MaxDescriptionLength = 512;
    public const int MaxDetailsLength = 768;
}
public sealed record RunApproval(ActionRequest Request, DateTimeOffset ExpiresAt, bool? Approved = null, bool Consumed = false);
public sealed record ApprovalDecision(ActionRequest Request, bool Approve);
public sealed record ApprovalReply(bool? Approved);
public sealed record RunnerPulse(RunnerProfile Profile, Attempt[] Active, bool RequestWork);
public sealed record RunnerJob(Attempt Attempt, string Type, string Workspace, string Name, string Role,
    int Version, string Instructions, string[] Tools, string Objective, string Inputs, int TimeoutMinutes,
    string[]? Repositories = null, string? RepositoryBinding = null, string? MemoryContext = null,
    bool SupportsBlocked = false, bool Delegated = false, bool SupportsClarification = false)
{
    public bool WorkCenter => Delegated && RepositoryBinding == RunnerProfile.WorkCenterProfile;
}
public sealed record RunnerQuestion(string Id, string Context);
public sealed record RunnerAnswer(string Id, string? Text);
public sealed record RunnerReply(Attempt[] Renewed, Attempt[] Cancel, RunnerJob? Job, RunnerQuestion? Question = null);
public sealed record RunnerNote(string Kind, string Message, string? Report = null, string[]? PassedChecks = null)
{
    public const int MaxMessageLength = 2048;
    public const int MaxReportBytes = 128 * 1024;
    // ACP accepts up to 1 Mi UTF-16 characters. Allow the full UTF-8 report and runner notices.
    public const int MaxWorkCenterReportBytes = 4 * 1024 * 1024;
}
public sealed record RunnerBatch(Attempt Attempt, int FirstSequence, RunnerNote[] Notes);
public sealed record RunnerReceipt(int Sequence, bool Cancel);
