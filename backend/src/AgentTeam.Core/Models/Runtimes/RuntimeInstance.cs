namespace AgentTeam.Core.Models;

public sealed record RunnerHostMetadata
{
    public required string Hostname { get; init; }
    public required string Os { get; init; }
    public required string AgencyVersion { get; init; }
    public required string CopilotCliVersion { get; init; }
    public required string AuthStatus { get; init; } // authenticated | unauthenticated
}

public sealed record RuntimeInstance
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Type { get; init; } // local_pc | devbox | hosted_simulator | agenthive | scout
    public RunnerDevice? Device { get; init; }
    public string? Revision { get; init; }
    public required string Engine { get; init; }
    public required bool IsMvpSupported { get; init; }
    public required string AvailabilityLabel { get; init; }
    public required string Connectivity { get; init; } // online | offline | unknown
    public required string Endpoint { get; init; }
    public string? ConnectionMode { get; init; } // outbound_pairing | local_bff
    public string? LauncherCommand { get; init; }
    public string? ExecutionProtocol { get; init; } // jsonl | acp
    public string? DefaultWorkingDir { get; init; }
    public string? ArtifactDir { get; init; }
    public string? DefaultModel { get; init; }
    public string? McpPolicy { get; init; } // explicit_only | base_config | profile_only
    public string? AgencyProfile { get; init; }
    public bool? DisableAutoUpdate { get; init; }
    public bool? SandboxShell { get; init; }
    public int? MaxConcurrentRuns { get; init; }
    public int? RunTimeoutMinutes { get; init; }
    public List<string>? Labels { get; init; }
    public RunnerHostMetadata? HostMetadata { get; init; }
    public required string FilesystemScope { get; init; }
    public required List<string> Capabilities { get; init; }
    public required List<string> UnsupportedCapabilities { get; init; }
    public string? LastHeartbeatAt { get; init; }
}
