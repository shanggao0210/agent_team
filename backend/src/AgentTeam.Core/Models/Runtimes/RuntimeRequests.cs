namespace AgentTeam.Core.Models;

public sealed record RegisterLocalRunnerRequest
{
    public required string Name { get; init; }
    public string ConnectionMode { get; init; } = "outbound_pairing";
    public string? LocalBffUrl { get; init; }
    public string LauncherCommand { get; init; } = "agency copilot";
    public string ExecutionProtocol { get; init; } = "jsonl";
    public string DefaultWorkingDir { get; init; } = @"D:\Workspace\Code";
    public string ArtifactDir { get; init; } = @"%LOCALAPPDATA%\AgentTeam\artifacts";
    public string FilesystemScope { get; init; } = "Anywhere on local PC (subject to agent tool allowlist)";
    public string DefaultModel { get; init; } = "auto";
    public string McpPolicy { get; init; } = "explicit_only";
    public string? AgencyProfile { get; init; }
    public bool DisableAutoUpdate { get; init; } = true;
    public bool SandboxShell { get; init; }
    public int MaxConcurrentRuns { get; init; } = 2;
    public int RunTimeoutMinutes { get; init; } = 30;
    public List<string> Labels { get; init; } = [];
    public RunnerHostMetadata? HostMetadata { get; init; }
}

public sealed record SetRuntimeConnectivityRequest
{
    public required string Connectivity { get; init; } // online | offline | unknown
}

public sealed record VerifyLocalRunnerRequest
{
    public required string Name { get; init; }
    public string LauncherCommand { get; init; } = "agency copilot";
    public string ExecutionProtocol { get; init; } = "jsonl";
    public string DefaultWorkingDir { get; init; } = @"D:\Workspace\Code";
    public string McpPolicy { get; init; } = "explicit_only";
    public string? AgencyProfile { get; init; }
    public bool DisableAutoUpdate { get; init; } = true;
    public bool SandboxShell { get; init; }
    public int MaxConcurrentRuns { get; init; } = 2;
    public int RunTimeoutMinutes { get; init; } = 30;
}

public sealed record VerifyLocalRunnerResult
{
    public required bool Ok { get; init; }
    public required string CheckedAt { get; init; }
    public required string Summary { get; init; }
    public required List<string> Details { get; init; }
    public RunnerHostMetadata? HostMetadata { get; init; }
}

public sealed record RuntimeHealthCheckResult
{
    public required RuntimeInstance Runtime { get; init; }
    public required VerifyLocalRunnerResult Check { get; init; }
}

public sealed record DeleteRuntimeResult
{
    public required bool Ok { get; init; }
    public string? Error { get; init; }
}
