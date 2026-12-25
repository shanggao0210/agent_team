using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentTeam.Core.Contracts;
using AgentTeam.Core.Models;
using AgentTeam.Core.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentTeam.Infrastructure.Local.Runners;

/// <summary>
/// Local PC runtime adapter supporting:
/// 1. Real PC pre-flight / health probing (`agency --version`, installed Copilot CLI version, working dir &amp; host checks).
/// 2. Simulated mode: truthful step-by-step execution through real SQLite, artifact files, SSE, and cancellation.
/// 3. AgencyCopilot mode: real Agency ACP or JSONL with process-tree cancellation and artifact capture.
/// </summary>
public sealed partial class LocalPcRuntimeAdapter : IRuntimeAdapter
{
    private readonly RunnerOptions _runnerOptions;
    private readonly LocalResourceOptions _localOptions;
    private readonly ILogger<LocalPcRuntimeAdapter> _logger;

    private readonly ConcurrentDictionary<string, ActiveExecutionHandle> _activeRuns = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _concurrencyGates = new();

    public string RuntimeType => "local_pc";

    public LocalPcRuntimeAdapter(
        IOptions<RunnerOptions> runnerOptions,
        IOptions<LocalResourceOptions> localOptions,
        ILogger<LocalPcRuntimeAdapter> logger)
    {
        _runnerOptions = runnerOptions.Value;
        _localOptions = localOptions.Value;
        _logger = logger;
    }

    public async Task<VerifyLocalRunnerResult> ProbeAsync(
        VerifyLocalRunnerRequest request,
        CancellationToken ct = default)
    {
        var checkedAt = UtcNow();
        if (_runnerOptions.ExecutionMode == RunnerExecutionMode.HostedSimulation)
        {
            return new VerifyLocalRunnerResult
            {
                Ok = true,
                CheckedAt = checkedAt,
                Summary = "Hosted simulator available. No PC or Copilot CLI is connected.",
                Details = ["Tasks, events and artifacts use Azure storage. Tool calls and results are simulated."]
            };
        }

        var details = new List<string>();
        var issues = new List<string>();
        if (request.ExecutionProtocol is not ("acp" or "jsonl")) issues.Add("Select the ACP or JSONL execution protocol.");
        if (request.ExecutionProtocol == "acp" && request.McpPolicy != "explicit_only")
            issues.Add("Direct ACP requires the explicit-only policy. Use a paired runner for managed MCPs.");

        var launcher = string.IsNullOrWhiteSpace(request.LauncherCommand)
            ? "agency copilot"
            : request.LauncherCommand.Trim();
        var (binaryName, _) = ParseLauncherCommand(launcher);

        // 1. Probe real CLI executable (`<binary> --version`) with 8s timeout (never triggers copilot auto-update)
        string? agencyVersion = null;
        string? versionBanner = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = binaryName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("--version");

            using var proc = new Process { StartInfo = psi };
            proc.Start();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token);

            var stdout = (await stdoutTask).Trim();
            var stderr = (await stderrTask).Trim();
            versionBanner = !string.IsNullOrWhiteSpace(stdout) ? stdout.Split('\n')[0].Trim() : stderr.Split('\n')[0].Trim();

            if (proc.ExitCode == 0)
            {
                agencyVersion = ExtractVersion(versionBanner) ?? versionBanner;
                details.Add($"CLI binary verified: \"{binaryName}\" -> {versionBanner}");
            }
            else
            {
                issues.Add($"CLI binary \"{binaryName} --version\" exited with code {proc.ExitCode}: {versionBanner}");
            }
        }
        catch (Win32Exception)
        {
            issues.Add($"Executable \"{binaryName}\" was not found on PATH or at the configured path.");
        }
        catch (OperationCanceledException)
        {
            issues.Add($"Timed out running \"{binaryName} --version\" after 8 seconds.");
        }
        catch (Exception ex)
        {
            issues.Add($"Failed to execute \"{binaryName} --version\": {ex.Message}");
        }

        // 2. Detect real installed Copilot CLI version on disk (without triggering auto-update)
        var copilotVersion = DetectInstalledCopilotCliVersion();
        details.Add(copilotVersion is not null
            ? $"Copilot CLI installation detected: v{copilotVersion} (~/.copilot-cli)"
            : "Copilot CLI directory (~/.copilot-cli) not yet initialized; Agency will resolve on first run.");

        // 3. Verify real Default Working Directory exists on this PC
        var workDir = request.DefaultWorkingDir?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(workDir))
        {
            issues.Add("Default working directory (-C) is required.");
        }
        else if (!Directory.Exists(workDir))
        {
            issues.Add($"Working directory \"{workDir}\" does not exist on this PC.");
        }
        else
        {
            details.Add($"Working directory verified on disk: {Path.GetFullPath(workDir)}");
        }

        // 4. Real host OS, architecture, and local auth folder presence (read-only; never reads/transmits tokens)
        var hostname = Environment.MachineName;
        var osDesc = $"{RuntimeInformation.OSDescription.Trim()} ({RuntimeInformation.OSArchitecture})";
        var hasLocalAuth = DetectLocalAuthState();
        details.Add($"Host verified: {hostname} ({osDesc})");
        details.Add(hasLocalAuth
            ? "Local Agency / Copilot configuration detected on host (credentials remain strictly local)."
            : "Local Copilot config directory not detected yet — sign in via `agency copilot` before running live tasks.");

        var mcpDesc = request.McpPolicy switch
        {
            "profile_only" => $"--profile-only {request.AgencyProfile ?? "<unset>"}",
            "base_config" => "Base Agency config",
            _ => "--no-default-mcps (explicit allowlist)"
        };
        details.Add($"Policy: {request.ExecutionProtocol.ToUpperInvariant()} · {mcpDesc}{(request.DisableAutoUpdate ? " · --no-auto-update" : "")}{(request.SandboxShell ? " · --sandbox" : "")} · max {request.MaxConcurrentRuns} concurrent ({request.RunTimeoutMinutes}m)");

        var hostMetadata = new RunnerHostMetadata
        {
            Hostname = hostname,
            Os = osDesc,
            AgencyVersion = agencyVersion ?? "unknown",
            CopilotCliVersion = copilotVersion ?? "managed-by-agency",
            AuthStatus = hasLocalAuth ? "authenticated" : "unauthenticated"
        };

        if (issues.Count > 0)
        {
            return new VerifyLocalRunnerResult
            {
                Ok = false,
                CheckedAt = checkedAt,
                Summary = $"Pre-flight failed for \"{request.Name}\" ({issues.Count} issue{(issues.Count > 1 ? "s" : "")}).",
                Details = [.. issues, .. details],
                HostMetadata = hostMetadata
            };
        }

        return new VerifyLocalRunnerResult
        {
            Ok = true,
            CheckedAt = checkedAt,
            Summary = $"Verified live on {hostname} — \"{request.Name}\" is ready.",
            Details = details,
            HostMetadata = hostMetadata
        };
    }

    public async Task<TestAgentConfigResult> ValidateAsync(
        RuntimeInstance runtime,
        List<string> allowedTools,
        string agentName,
        CancellationToken ct = default)
    {
        var checkedAt = UtcNow();
        var hosted = _runnerOptions.ExecutionMode == RunnerExecutionMode.HostedSimulation;
        if (!runtime.IsMvpSupported)
        {
            return new TestAgentConfigResult
            {
                Ok = false,
                CheckedAt = checkedAt,
                RuntimeName = runtime.Name,
                Summary = $"{runtime.Name} is not connected in the MVP.",
                Details = hosted
                    ? ["Select the hosted simulator in Execution Environments."]
                    : ["MVP supports Local PC runners only (Copilot CLI wrapped by Agency)."]
            };
        }

        if (runtime.Connectivity != "online")
        {
            return new TestAgentConfigResult
            {
                Ok = false,
                CheckedAt = checkedAt,
                RuntimeName = runtime.Name,
                Summary = $"Runner \"{runtime.Name}\" is currently {runtime.Connectivity}.",
                Details = hosted
                    ? ["The hosted simulator must be online before testing. Check Execution Environments."]
                    : [
                        "Cannot validate or execute a test run while the Local PC runner is disconnected.",
                        "Reconnect or run Check Health on the runner in Execution Environments and retry."
                    ]
            };
        }

        if (_runnerOptions.ExecutionMode == RunnerExecutionMode.AgencyCopilot &&
            runtime.ExecutionProtocol == "acp" && !SupportsDirectAcp(allowedTools))
            return new TestAgentConfigResult
            {
                Ok = false, CheckedAt = checkedAt, RuntimeName = runtime.Name,
                Summary = "Direct ACP supports filesystem and shell grants only.",
                Details = ["Use a paired runner for managed operations or choose JSONL for legacy grants."]
            };
        var probe = await ProbeAsync(new VerifyLocalRunnerRequest
        {
            Name = runtime.Name,
            LauncherCommand = runtime.LauncherCommand ?? "agency copilot",
            ExecutionProtocol = runtime.ExecutionProtocol ?? "jsonl",
            DefaultWorkingDir = runtime.DefaultWorkingDir ?? Directory.GetCurrentDirectory(),
            McpPolicy = runtime.McpPolicy ?? "explicit_only",
            AgencyProfile = runtime.AgencyProfile,
            DisableAutoUpdate = runtime.DisableAutoUpdate ?? true,
            SandboxShell = runtime.SandboxShell ?? false,
            MaxConcurrentRuns = runtime.MaxConcurrentRuns ?? 2,
            RunTimeoutMinutes = runtime.RunTimeoutMinutes ?? 30
        }, ct);

        var details = new List<string>(probe.Details)
        {
            $"Execution mode: {_runnerOptions.ExecutionMode}",
            $"Explicit tool allowlist ({allowedTools.Count}): {(allowedTools.Count > 0 ? string.Join(", ", allowedTools) : "none (prompt-only)")}",
            hosted
                ? "Pinned to the hosted simulator. No workstation is connected."
                : "Runtime type pinned to Local PC; no automatic cross-type fallback permitted."
        };

        return new TestAgentConfigResult
        {
            Ok = probe.Ok,
            CheckedAt = probe.CheckedAt,
            RuntimeName = runtime.Name,
            Summary = probe.Ok
                ? $"Dry-run passed for \"{(string.IsNullOrWhiteSpace(agentName) ? "Draft Agent" : agentName)}\" on {runtime.Name}."
                : $"Dry-run failed on {runtime.Name}: {probe.Summary}",
            Details = details
        };
    }

    public async Task StartRunAsync(RuntimeExecutionContext context, CancellationToken ct = default)
    {
        var maxConc = Math.Max(1, context.Runtime.MaxConcurrentRuns ?? 2);
        var gate = _concurrencyGates.GetOrAdd(context.Runtime.Id, _ => new SemaphoreSlim(maxConc, maxConc));
        var timeoutMinutes = Math.Max(1, context.Runtime.RunTimeoutMinutes ?? 30);

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(TimeSpan.FromMinutes(timeoutMinutes));

        var handle = new ActiveExecutionHandle(linkedCts);
        _activeRuns[context.Run.Id] = handle;

        await gate.WaitAsync(linkedCts.Token);
        try
        {
            if (_runnerOptions.ExecutionMode == RunnerExecutionMode.AgencyCopilot)
            {
                await ExecuteAgencyCopilotAsync(context, handle, linkedCts.Token);
            }
            else
            {
                await ExecuteSimulatedAsync(context, linkedCts.Token);
            }
        }
        catch (OperationCanceledException) when (handle.CancelRequested)
        {
            // Orchestrator handles terminal `cancelled` commit once CancelRunAsync acknowledges termination
        }
        catch (OperationCanceledException)
        {
            await context.OnProgressAsync(new RunProgressUpdate
            {
                NextRunState = "failed",
                NextAgentExecutionState = "failed",
                EndedAt = UtcNow(),
                ErrorMessage = $"Run exceeded configured timeout ({timeoutMinutes} minutes).",
                LogLine = $"[{context.Runtime.Id}] Run timed out after {timeoutMinutes}m and was terminated",
                Event = NewEvent(context.Run.Id, "failed", context.Runtime.Id,
                    $"Run timed out after {timeoutMinutes} minutes",
                    new() { ["timeoutMinutes"] = timeoutMinutes })
            }, CancellationToken.None);
        }
        finally
        {
            gate.Release();
            _activeRuns.TryRemove(context.Run.Id, out _);
            handle.MarkCompleted();
        }
    }

    public async Task<CancelRunResult> CancelRunAsync(RunRecord run, RuntimeInstance runtime, CancellationToken ct = default)
    {
        if (!_activeRuns.TryGetValue(run.Id, out var handle))
        {
            // No active in-memory handle (e.g., seeded/stale run across restart) — confirm safe cancellation
            return new CancelRunResult
            {
                Ok = true,
                Message = "Runner confirmed no live local process remained; marked cancelled."
            };
        }

        handle.CancelRequested = true;
        handle.KillProcessTree();
        handle.Cts.Cancel();

        try
        {
            await handle.WaitForTerminationAsync(TimeSpan.FromSeconds(10), ct);
        }
        catch (TimeoutException)
        {
            return new CancelRunResult
            {
                Ok = false,
                Message = "Cancellation signal sent, but local process did not exit within 10 seconds."
            };
        }

        return new CancelRunResult
        {
            Ok = true,
            Message = "Local runner confirmed process tree termination."
        };
    }

    // ---------- Simulated Truthful Pipeline ----------

    private static async Task ExecuteSimulatedAsync(RuntimeExecutionContext ctx, CancellationToken ct)
    {
        var runId = ctx.Run.Id;
        var rtId = ctx.Runtime.Id;

        await Task.Delay(700, ct);
        await ctx.OnProgressAsync(new RunProgressUpdate
        {
            NextRunState = "running",
            NextAgentExecutionState = "running",
            LogLine = $"[{rtId}] Started simulated session for {ctx.Agent.Name} v{ctx.Agent.CurrentVersion}",
            Event = NewEvent(runId, "started", rtId,
                $"Started simulation for {ctx.Agent.Name} v{ctx.Agent.CurrentVersion}",
                new()
                {
                    ["engine"] = ctx.Runtime.Engine,
                    ["protocol"] = ctx.Runtime.ExecutionProtocol ?? "jsonl",
                    ["sessionId"] = runId
                })
        }, ct);

        await Task.Delay(1100, ct);
        var toolUsed = ctx.Agent.AllowedTools.FirstOrDefault() ?? "prompt_only";
        await ctx.OnProgressAsync(new RunProgressUpdate
        {
            LogLine = $"[tool:{toolUsed}] Processing objective: {ctx.Task.Objective}",
            Event = NewEvent(runId, "tool_called", ctx.Agent.Id,
                toolUsed == "prompt_only"
                    ? "Reasoning over task objective with no local tools enabled"
                    : $"Simulated allowlisted tool \"{toolUsed}\"",
                new() { ["tool"] = toolUsed, ["inputs"] = string.IsNullOrEmpty(ctx.Task.Inputs) ? "(none)" : ctx.Task.Inputs })
        }, ct);

        await Task.Delay(1200, ct);
        var ts = UtcNow();
        var artifactId = $"art-{Guid.NewGuid().ToString("N")[..8]}";
        var artifactName = $"{ctx.Task.Id}-report.md";
        var reportBody = $"""
            # Run Report — {ctx.Task.Id}

            **Agent:** {ctx.Agent.Name} (v{ctx.Agent.CurrentVersion})  
            **Runtime:** {ctx.Runtime.Name} ({ctx.Runtime.LauncherCommand ?? "agency copilot"})  
            **Session ID:** `{runId}`  
            **Completed:** {ts}

            ## Objective
            {ctx.Task.Objective}

            ## Inputs
            {(string.IsNullOrWhiteSpace(ctx.Task.Inputs) ? "_None provided_" : ctx.Task.Inputs)}

            ## Result Summary
            Simulated execution only. No Copilot CLI or local tools were invoked.
            All events, logs, and artifacts are persisted through the configured backend providers.
            """;

        await ctx.OnProgressAsync(new RunProgressUpdate
        {
            LogLine = $"[artifact] Saved {artifactName} ({Encoding.UTF8.GetByteCount(reportBody)} bytes)",
            Event = NewEvent(runId, "artifact_created", rtId,
                $"Generated artifact {artifactName}",
                new() { ["artifactId"] = artifactId, ["name"] = artifactName, ["sizeBytes"] = reportBody.Length }),
            NewArtifact = new ArtifactRecord
            {
                Id = artifactId,
                RunId = runId,
                Name = artifactName,
                MimeType = "text/markdown",
                SizeBytes = Encoding.UTF8.GetByteCount(reportBody),
                CreatedAt = ts,
                Content = reportBody
            }
        }, ct);

        await Task.Delay(800, ct);
        var endTs = UtcNow();
        await ctx.OnProgressAsync(new RunProgressUpdate
        {
            NextRunState = "completed",
            NextAgentExecutionState = "idle",
            EndedAt = endTs,
            Output = $"Completed \"{ctx.Task.Objective}\" on {ctx.Runtime.Name}. Output report attached as an artifact.",
            LogLine = $"[{rtId}] Run {runId} completed cleanly",
            Event = NewEvent(runId, "completed", rtId,
                "Run reached terminal state: completed",
                new() { ["exitCode"] = 0, ["runtimeId"] = rtId })
        }, ct);
    }

    // ---------- Real `agency copilot` Subprocess Pipeline ----------

    private static bool SupportsDirectAcp(IEnumerable<string> grants) =>
        grants.All(t => t is "fs_read" or "fs_write" or "shell_exec");

    private async Task ExecuteAgencyCopilotAsync(
        RuntimeExecutionContext ctx,
        ActiveExecutionHandle handle,
        CancellationToken ct)
    {
        var runId = ctx.Run.Id;
        var rtId = ctx.Runtime.Id;
        var workingDir = ctx.WorkingDirectory ?? throw new InvalidOperationException("Local working directory not resolved.");
        var stagingDir = Path.Combine(_localOptions.GetArtifactsDirectory(), "_staging", runId);
        Directory.CreateDirectory(stagingDir);

        var sharePath = Path.Combine(stagingDir, $"{ctx.Task.Id}-transcript.md");
        var usagePath = Path.Combine(stagingDir, $"{ctx.Task.Id}-usage.json");

        var (fileName, baseArgs) = ParseLauncherCommand(ctx.Runtime.LauncherCommand ?? "agency copilot");
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDir,
            RedirectStandardInput = ctx.Runtime.ExecutionProtocol == "acp" || ctx.MemoryContext != null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var arg in baseArgs) psi.ArgumentList.Add(arg);

        var prompt = BuildAgentPrompt(ctx.Agent, ctx.Task, stagingDir);
        var acp = ctx.Runtime.ExecutionProtocol == "acp";
        if (acp)
        {
            psi.ArgumentList.Add("--acp");
            psi.Environment.Remove("COPILOT_ALLOW_ALL");
            psi.Environment.Remove("COPILOT_ASSISTED_APPROVAL");
            psi.ArgumentList.Add("--sync-session=off");
            psi.ArgumentList.Add("--available-tools");
            psi.ArgumentList.Add("task_complete");
            if (ctx.Agent.AllowedTools.Contains("fs_read"))
                foreach (var tool in new[] { "view", "glob", "grep" }) psi.ArgumentList.Add(tool);
            if (ctx.Agent.AllowedTools.Contains("fs_write"))
                foreach (var tool in new[] { "edit", "create" }) psi.ArgumentList.Add(tool);
            if (ctx.Agent.AllowedTools.Contains("shell_exec")) psi.ArgumentList.Add("powershell");
            psi.ArgumentList.Add("--disable-builtin-mcps");
            psi.ArgumentList.Add("--no-custom-instructions");
            psi.ArgumentList.Add("--no-config-plugins");
            psi.ArgumentList.Add("--no-aec");
            psi.ArgumentList.Add("--no-input-processing");
            if (!SupportsDirectAcp(ctx.Agent.AllowedTools) || ctx.Runtime.McpPolicy is not (null or "explicit_only"))
                throw new InvalidOperationException("Direct ACP only supports explicit filesystem and shell grants. Use a paired runner for managed operations.");
        }
        else
        {
            if (!psi.RedirectStandardInput)
            {
                psi.ArgumentList.Add("-p");
                psi.ArgumentList.Add(prompt);
            }
            psi.ArgumentList.Add("--output-format");
            psi.ArgumentList.Add("json");
            psi.ArgumentList.Add("--stream");
            psi.ArgumentList.Add("on");
            psi.ArgumentList.Add("--session-id");
            psi.ArgumentList.Add(runId);
            psi.ArgumentList.Add("-C");
            psi.ArgumentList.Add(workingDir);
        }
        psi.ArgumentList.Add("--no-ask-user");

        if (ctx.Runtime.DisableAutoUpdate != false) psi.ArgumentList.Add("--no-auto-update");
        if (ctx.Runtime.SandboxShell == true) psi.ArgumentList.Add("--sandbox");

        switch (ctx.Runtime.McpPolicy)
        {
            case "profile_only" when !string.IsNullOrWhiteSpace(ctx.Runtime.AgencyProfile):
                psi.ArgumentList.Add("--profile-only");
                psi.ArgumentList.Add(ctx.Runtime.AgencyProfile);
                break;
            case "base_config":
                break;
            default:
                psi.ArgumentList.Add("--no-default-mcps");
                break;
        }

        if (ctx.Agent.AllowedTools.Contains("ado_read") || ctx.Agent.AllowedTools.Contains("ado_write"))
        {
            psi.ArgumentList.Add("--mcp");
            psi.ArgumentList.Add("ado");
        }

        if (!string.IsNullOrWhiteSpace(ctx.Runtime.DefaultModel) && ctx.Runtime.DefaultModel != "auto")
        {
            psi.ArgumentList.Add("--model");
            psi.ArgumentList.Add(ctx.Runtime.DefaultModel);
        }

        if (ctx.Runtime.FilesystemScope.Contains("--allow-all-paths", StringComparison.OrdinalIgnoreCase) ||
            ctx.Runtime.FilesystemScope.Contains("Anywhere on local PC", StringComparison.OrdinalIgnoreCase))
        {
            psi.ArgumentList.Add("--allow-all-paths");
        }

        // Map explicit agent tool allowlist to Copilot CLI permission flags
        foreach (var flag in MapToolAllowFlags(ctx.Agent.AllowedTools))
        {
            psi.ArgumentList.Add("--allow-tool");
            psi.ArgumentList.Add(flag);
        }

        if (!acp)
        {
            psi.ArgumentList.Add("--share");
            psi.ArgumentList.Add(sharePath);
            psi.ArgumentList.Add("--usage-output-file");
            psi.ArgumentList.Add(usagePath);
        }

        psi.Environment["AGENT_TEAM_RUN_ID"] = runId;
        psi.Environment["AGENT_TEAM_ARTIFACT_DIR"] = stagingDir;

        await ctx.OnProgressAsync(new RunProgressUpdate
        {
            NextRunState = "running",
            NextAgentExecutionState = "running",
            LogLine = $"[{rtId}] Launching {fileName} {string.Join(' ', baseArgs)} ({(acp ? "ACP" : "JSONL")}) for {runId}",
            Event = NewEvent(runId, "started", rtId,
                $"Started agency copilot subprocess for {ctx.Agent.Name} v{ctx.Agent.CurrentVersion}",
                new() { ["cwd"] = workingDir, ["protocol"] = acp ? "acp" : "jsonl", ["launcher"] = ctx.Runtime.LauncherCommand ?? "agency copilot" })
        }, ct);

        var (standaloneOutput, exitCode, stderrLines) = acp
            ? await RunAcpAsync()
            : await RunJsonlAsync(ctx, handle, psi, prompt, ct);

        async Task<(string, int, List<string>)> RunAcpAsync()
        {
            await using var client = new AgencyAcp(psi, note => ctx.OnProgressAsync(new RunProgressUpdate
            {
                RunId = runId, LogLine = note.Message, Event = NewEvent(runId, note.Kind, rtId, note.Message, [])
            }, ct));
            await client.OpenAsync(workingDir, [], ct);
            var result = await client.PromptAsync($"{prompt}\n{ctx.MemoryContext}\n{AgencyAcp.OutcomeInstruction}", ct);
            return (result, 0, []);
        }

        await CaptureOutputAsync(ctx, stagingDir, sharePath, usagePath, standaloneOutput, exitCode, stderrLines, ct);
    }

    private async Task<(string, int, List<string>)> RunJsonlAsync(RuntimeExecutionContext ctx,
        ActiveExecutionHandle handle, ProcessStartInfo psi, string prompt, CancellationToken ct)
    {
        var runId = ctx.Run.Id;
        var rtId = ctx.Runtime.Id;
        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.Start();
        handle.AttachProcess(process);

        var finalAssistantMessage = new StringBuilder();
        string? taskCompleteSummary = null;
        var stderrLines = new List<string>();

        var stdoutTask = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var completedText = await HandleJsonlLineAsync(runId, rtId, ctx.Agent.Id, ctx.OnProgressAsync, line, finalAssistantMessage, ct);
                if (!string.IsNullOrWhiteSpace(completedText))
                {
                    taskCompleteSummary = completedText;
                }
            }
        }, ct);

        var stderrTask = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(ct) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                stderrLines.Add(line);
                await ctx.OnProgressAsync(new RunProgressUpdate
                {
                    RunId = runId,
                    LogLine = $"[stderr] {line}"
                }, ct);
            }
        }, ct);

        try
        {
            if (psi.RedirectStandardInput)
            {
                await using var stdin = process.StandardInput;
                await stdin.BaseStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes($"{prompt}\n{ctx.MemoryContext}\n"), ct);
            }
            await process.WaitForExitAsync(ct);
            await Task.WhenAll(stdoutTask, stderrTask);
        }
        finally
        {
            await EnsureStoppedAsync(process);
        }

        // Determine the primary standalone deliverable content (prefer task_complete summary over earlier narration)
        return (ChoosePrimaryOutput(taskCompleteSummary, finalAssistantMessage.ToString()), process.ExitCode, stderrLines);
    }

    private async Task CaptureOutputAsync(RuntimeExecutionContext ctx, string stagingDir, string sharePath,
        string usagePath, string standaloneOutput, int exitCode, List<string> stderrLines, CancellationToken ct)
    {
        var runId = ctx.Run.Id;
        var rtId = ctx.Runtime.Id;
        // Capture deliverables FIRST (custom files written to stagingDir + standalone output.md),
        // then diagnostic files (transcript.md and usage.json) so primary output is separate and prominent.
        var stagingFiles = Directory.Exists(stagingDir)
            ? Directory.EnumerateFiles(stagingDir, "*", SearchOption.TopDirectoryOnly).ToList()
            : [];

        var customDeliverables = stagingFiles
            .Where(p => !string.Equals(p, sharePath, StringComparison.OrdinalIgnoreCase)
                     && !string.Equals(p, usagePath, StringComparison.OrdinalIgnoreCase))
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var filePath in customDeliverables)
        {
            await EmitArtifactFromFileAsync(ctx, filePath, isPrimaryDeliverable: true, ct);
        }

        var blocker = ctx.Runtime.ExecutionProtocol == "acp" && exitCode == 0
            ? AgencyAcp.BlockedReason(standaloneOutput) : null;
        if (exitCode == 0 && !string.IsNullOrWhiteSpace(standaloneOutput) && (customDeliverables.Count == 0 || blocker != null))
        {
            var outputFileName = blocker == null ? InferStandaloneOutputFileName(ctx.Task) : $"{runId}-blocked.md";
            var outputArtId = $"art-{Guid.NewGuid().ToString("N")[..8]}";
            var outputBytes = Encoding.UTF8.GetByteCount(standaloneOutput);

            await ctx.OnProgressAsync(new RunProgressUpdate
            {
                RunId = runId,
                LogLine = $"[artifact] Saved primary deliverable {outputFileName} ({outputBytes} bytes)",
                Event = NewEvent(runId, "artifact_created", rtId,
                    $"Saved primary output artifact {outputFileName}",
                    new() { ["artifactId"] = outputArtId, ["name"] = outputFileName, ["kind"] = "deliverable", ["sizeBytes"] = outputBytes }),
                NewArtifact = new ArtifactRecord
                {
                    Id = outputArtId,
                    RunId = runId,
                    Name = outputFileName,
                    MimeType = "text/markdown",
                    SizeBytes = outputBytes,
                    CreatedAt = UtcNow(),
                    Content = standaloneOutput
                }
            }, ct);
        }

        // Capture diagnostic artifacts (transcript + usage) after primary deliverables
        if (File.Exists(sharePath))
            await EmitArtifactFromFileAsync(ctx, sharePath, isPrimaryDeliverable: false, ct);
        if (File.Exists(usagePath))
            await EmitArtifactFromFileAsync(ctx, usagePath, isPrimaryDeliverable: false, ct);

        if (blocker != null)
        {
            await ctx.OnProgressAsync(new RunProgressUpdate
            {
                RunId = runId,
                NextRunState = "blocked",
                NextAgentExecutionState = "idle",
                EndedAt = UtcNow(),
                ErrorMessage = blocker,
                LogLine = $"[{rtId}] Blocked: {blocker}",
                Event = NewEvent(runId, "blocked", rtId, blocker, new() { ["stopReason"] = "end_turn" })
            }, ct);
        }
        else if (exitCode == 0)
        {
            var outputSummary = !string.IsNullOrWhiteSpace(standaloneOutput)
                ? BuildConciseSummary(standaloneOutput, 900)
                : $"Completed \"{ctx.Task.Objective}\" cleanly via agency copilot (exit code 0).";

            await ctx.OnProgressAsync(new RunProgressUpdate
            {
                RunId = runId,
                NextRunState = "completed",
                NextAgentExecutionState = "idle",
                EndedAt = UtcNow(),
                Output = outputSummary,
                LogLine = ctx.Runtime.ExecutionProtocol == "acp" ? $"[{rtId}] Agency ACP turn completed" :
                    $"[{rtId}] agency copilot exited with code 0",
                Event = NewEvent(runId, "completed", rtId,
                    "Run completed cleanly via agency copilot", ctx.Runtime.ExecutionProtocol == "acp"
                        ? new() { ["stopReason"] = "end_turn" } : new() { ["exitCode"] = 0 })
            }, ct);
        }
        else
        {
            var errText = stderrLines.Count > 0
                ? string.Join(" | ", stderrLines.TakeLast(3))
                : $"agency copilot exited with code {exitCode}.";

            await ctx.OnProgressAsync(new RunProgressUpdate
            {
                NextRunState = "failed",
                NextAgentExecutionState = "failed",
                EndedAt = UtcNow(),
                ErrorMessage = errText,
                LogLine = $"[{rtId}] agency copilot exited with non-zero code {exitCode}",
                Event = NewEvent(runId, "failed", rtId,
                    $"agency copilot failed (exit code {exitCode})",
                    new() { ["exitCode"] = exitCode, ["error"] = errText })
            }, ct);
        }
    }

    public static Task EnsureStoppedAsync(Process process) => EnsureStoppedAsync(process, CancellationToken.None);

    internal static async Task<bool> EnsureStoppedAsync(Process process, CancellationToken ct)
    {
        if (process.HasExited) return false;
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (process.HasExited) { return false; }
        await process.WaitForExitAsync(ct);
        return true;
    }

    private async Task<string?> HandleJsonlLineAsync(
        string runId, string rtId, string agentId,
        Func<RunProgressUpdate, CancellationToken, Task> publish,
        string line,
        StringBuilder finalAssistantMessage,
        CancellationToken ct,
        bool brokerTurn = false, PipedAnswer? piped = null)
    {
        if (!line.TrimStart().StartsWith('{'))
        {
            // Non-JSON Agency banner / status lines go straight to console logs
            await publish(new RunProgressUpdate
            {
                RunId = runId,
                LogLine = $"[agency] {line}"
            }, ct);
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var rawType = root.TryGetProperty("type", out var tProp) ? tProp.GetString() ?? "" : "";
            var hasData = root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object;

            static string? GetStr(JsonElement el, string prop)
                => el.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

            if (brokerTurn && (GetStr(root, "agentId") != null || hasData && GetStr(data, "parentToolCallId") != null))
                return null;
            if (piped?.Observe(rawType, root, data) is { } answer) return answer;

            switch (rawType)
            {
                case "session.start":
                {
                    var model = hasData ? GetStr(data, "selectedModel") : null;
                    var cliVer = hasData ? GetStr(data, "copilotVersion") : null;
                    var summary = $"Copilot CLI session initialized{(model is not null ? $" (model: {model})" : "")}";
                    await publish(new RunProgressUpdate
                    {
                        RunId = runId,
                        LogLine = $"[session.start] {summary}{(cliVer is not null ? $" · CLI {cliVer}" : "")}",
                        Event = NewEvent(runId, "step_started", rtId, summary,
                            new() { ["selectedModel"] = model, ["copilotVersion"] = cliVer })
                    }, ct);
                    break;
                }

                case "session.model_change":
                {
                    var newModel = hasData ? GetStr(data, "newModel") : null;
                    if (!string.IsNullOrWhiteSpace(newModel))
                    {
                        await publish(new RunProgressUpdate
                        {
                            RunId = runId,
                            LogLine = $"[model] Active model: {newModel}"
                        }, ct);
                    }
                    break;
                }

                case "session.info":
                {
                    var msg = hasData ? GetStr(data, "message") : null;
                    if (!string.IsNullOrWhiteSpace(msg))
                    {
                        await publish(new RunProgressUpdate
                        {
                            RunId = runId,
                            LogLine = $"[info] {msg}"
                        }, ct);
                    }
                    break;
                }

                case "tool.execution_start":
                {
                    var toolName = hasData ? GetStr(data, "toolName") : null;
                    var toolTitle = hasData ? GetStr(data, "toolTitle") : null;
                    if (string.Equals(toolName, "task_complete", StringComparison.OrdinalIgnoreCase))
                        break;

                    var label = !string.IsNullOrWhiteSpace(toolTitle)
                        ? $"{toolTitle} ({toolName})"
                        : $"Invoked tool {toolName ?? "unknown"}";
                    await publish(new RunProgressUpdate
                    {
                        RunId = runId,
                        LogLine = $"[tool:start] {label}",
                        Event = NewEvent(runId, "tool_called", agentId, label,
                            new() { ["toolName"] = toolName, ["toolTitle"] = toolTitle })
                    }, ct);
                    break;
                }

                case "tool.execution_complete":
                {
                    var success = hasData && data.TryGetProperty("success", out var sProp) && sProp.ValueKind == JsonValueKind.True;
                    var toolCallId = hasData ? GetStr(data, "toolCallId") : null;
                    await publish(new RunProgressUpdate
                    {
                        RunId = runId,
                        LogLine = $"[tool:complete] {toolCallId ?? "call"} -> {(success ? "success" : "failed")}"
                    }, ct);
                    break;
                }

                case "assistant.message":
                {
                    var content = hasData ? GetStr(data, "content") : null;
                    if (!string.IsNullOrWhiteSpace(content))
                    {
                        if (!brokerTurn)
                        {
                            // Keep the latest assistant message as the candidate standalone deliverable.
                            finalAssistantMessage.Clear();
                            finalAssistantMessage.Append(content.Trim());
                        }

                        var preview = content.Trim();
                        if (preview.Length > 260) preview = preview[..260] + "…";
                        await publish(new RunProgressUpdate
                        {
                            RunId = runId,
                            LogLine = $"[assistant] {preview}",
                            Event = NewEvent(runId, "message", agentId, preview,
                                new() { ["model"] = hasData ? GetStr(data, "model") : null, ["length"] = content.Length })
                        }, ct);
                        if (brokerTurn && GetStr(data, "phase") == "final_answer" &&
                            (!data.TryGetProperty("toolRequests", out var tools) || tools.ValueKind == JsonValueKind.Null ||
                             tools.ValueKind == JsonValueKind.Array && tools.GetArrayLength() == 0))
                            return content.Trim();
                    }
                    break;
                }

                case "session.task_complete":
                {
                    var summary = hasData ? GetStr(data, "summary") : null;
                    if (!string.IsNullOrWhiteSpace(summary))
                    {
                        var trimmed = summary.Trim();
                        var preview = trimmed.Length > 260 ? trimmed[..260] + "…" : trimmed;
                        await publish(new RunProgressUpdate
                        {
                            RunId = runId,
                            LogLine = $"[task_complete] {preview}"
                        }, ct);
                        return trimmed;
                    }
                    break;
                }

                case "result":
                {
                    var exitCode = root.TryGetProperty("exitCode", out var ec) && ec.ValueKind == JsonValueKind.Number
                        ? ec.GetInt32()
                        : 0;
                    await publish(new RunProgressUpdate
                    {
                        RunId = runId,
                        LogLine = $"[result] Session finished (exitCode={exitCode})"
                    }, ct);
                    break;
                }

                default:
                    // Ignore high-frequency streaming deltas and noisy setup events to keep the timeline readable
                    break;
            }
        }
        catch (JsonException)
        {
            _logger.LogDebug("Non-JSON stdout line from agency copilot: {Line}", line);
            await publish(new RunProgressUpdate
            {
                RunId = runId,
                LogLine = line
            }, ct);
        }

        return null;
    }

    private static async Task EmitArtifactFromFileAsync(
        RuntimeExecutionContext ctx,
        string filePath,
        bool isPrimaryDeliverable,
        CancellationToken ct)
    {
        var fileNameOnly = Path.GetFileName(filePath);
        var content = await File.ReadAllTextAsync(filePath, ct);
        var mime = fileNameOnly.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            ? "application/json"
            : fileNameOnly.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                ? "text/markdown"
                : "text/plain";
        var artId = $"art-{Guid.NewGuid().ToString("N")[..8]}";
        var byteLen = Encoding.UTF8.GetByteCount(content);

        await ctx.OnProgressAsync(new RunProgressUpdate
        {
            RunId = ctx.Run.Id,
            LogLine = $"[artifact] Captured {(isPrimaryDeliverable ? "deliverable" : "diagnostic")} {fileNameOnly} ({byteLen} bytes)",
            Event = NewEvent(ctx.Run.Id, "artifact_created", ctx.Runtime.Id,
                $"Captured {(isPrimaryDeliverable ? "primary output" : "diagnostic")} artifact {fileNameOnly}",
                new() { ["artifactId"] = artId, ["name"] = fileNameOnly, ["kind"] = isPrimaryDeliverable ? "deliverable" : "diagnostic" }),
            NewArtifact = new ArtifactRecord
            {
                Id = artId,
                RunId = ctx.Run.Id,
                Name = fileNameOnly,
                MimeType = mime,
                SizeBytes = byteLen,
                CreatedAt = UtcNow(),
                Content = content
            }
        }, ct);
    }

    private static string ChoosePrimaryOutput(string? taskCompleteSummary, string lastAssistantMessage)
    {
        var tc = taskCompleteSummary?.Trim() ?? "";
        var msg = lastAssistantMessage.Trim();
        if (string.IsNullOrEmpty(tc)) return msg;
        if (string.IsNullOrEmpty(msg)) return tc;
        // Prefer whichever carries the fuller standalone deliverable (e.g., autopilot places full report in task_complete)
        return tc.Length >= msg.Length ? tc : msg;
    }

    private static string BuildConciseSummary(string fullOutput, int maxLen)
    {
        var trimmed = fullOutput.Trim();
        if (trimmed.Length <= maxLen) return trimmed;
        return trimmed[..maxLen].TrimEnd() + "\n\n… *(Full standalone output saved in the Deliverables / Artifacts tab)*";
    }

    private static string InferStandaloneOutputFileName(TaskRecord task)
    {
        // If the task explicitly requested a filename (e.g., "report.md" or "architecture.md"), preserve that name
        var match = ExplicitMarkdownFilePattern().Match(task.Objective);
        if (match.Success)
        {
            var requested = Path.GetFileName(match.Value);
            if (!string.IsNullOrWhiteSpace(requested)) return requested;
        }
        return $"{task.Id}-output.md";
    }

    private static string BuildAgentPrompt(AgentDefinition agent, TaskRecord task, string stagingDir)
    {
        var canWrite = agent.AllowedTools.Contains("fs_write", StringComparer.OrdinalIgnoreCase);
        var deliveryGuidance = canWrite
            ? $"If you create standalone deliverable files (such as a Markdown report), save them inside `{stagingDir}` and also summarize your findings in your final response."
            : "This agent runs in read-only mode (do not attempt to write files to disk). Provide the complete, standalone Markdown deliverable directly as your final output/summary so the platform automatically captures it as a standalone deliverable artifact.";

        return $"""
            You are {agent.Name} ({agent.Role}).
            Instructions: {agent.Instructions}

            Task Objective: {task.Objective}
            Inputs / Context: {(string.IsNullOrWhiteSpace(task.Inputs) ? "None" : task.Inputs)}

            Deliverable Output Rule:
            {deliveryGuidance}
            """;
    }

    private static IEnumerable<string> MapToolAllowFlags(IEnumerable<string> allowedTools)
    {
        foreach (var tool in allowedTools)
        {
            switch (tool)
            {
                case "fs_write":
                    yield return "write";
                    break;
                case "shell_exec":
                    yield return "shell";
                    break;
                case "git_read":
                    yield return "shell(git:*)";
                    break;
            }
        }
    }

    private static (string FileName, string[] Args) ParseLauncherCommand(string cmd)
    {
        var parts = cmd.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return ("agency", ["copilot"]);
        return (parts[0], parts.Skip(1).ToArray());
    }

    private static RunEvent NewEvent(
        string runId,
        string type,
        string actor,
        string summary,
        Dictionary<string, object?> payload) => new()
        {
            Id = $"evt-{Guid.NewGuid().ToString("N")[..8]}",
            RunId = runId,
            Sequence = 0,
            Timestamp = UtcNow(),
            Type = type,
            Actor = actor,
            Summary = summary,
            RawPayload = payload
        };

    private static string UtcNow() => DateTimeOffset.UtcNow.ToString("O");

    private static string? ExtractVersion(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var match = VersionPattern().Match(line);
        return match.Success ? match.Value : null;
    }

    private static string? DetectInstalledCopilotCliVersion()
    {
        try
        {
            var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var cliRoot = Path.Combine(userHome, ".copilot-cli");
            if (!Directory.Exists(cliRoot)) return null;

            var versions = Directory.GetDirectories(cliRoot)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrWhiteSpace(n) && !n.StartsWith('.'))
                .Select(n => (Name: n!, Parsed: Version.TryParse(n, out var v) ? v : null))
                .Where(x => x.Parsed is not null)
                .OrderByDescending(x => x.Parsed)
                .ToList();

            return versions.FirstOrDefault().Name;
        }
        catch
        {
            return null;
        }
    }

    private static bool DetectLocalAuthState()
    {
        try
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Directory.Exists(Path.Combine(home, ".copilot"))
                || File.Exists(Path.Combine(appData, "GitHub CLI", "hosts.yml"))
                || Directory.Exists(Path.Combine(appData, "agency"));
        }
        catch
        {
            return false;
        }
    }

    [GeneratedRegex(@"\d+\.\d+\.\d+(?:\.\d+)?")]
    private static partial Regex VersionPattern();

    [GeneratedRegex(@"\b[a-zA-Z0-9][a-zA-Z0-9._-]{0,60}\.md\b", RegexOptions.IgnoreCase)]
    private static partial Regex ExplicitMarkdownFilePattern();

    private sealed class ActiveExecutionHandle(CancellationTokenSource cts)
    {
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Process? _process;

        public CancellationTokenSource Cts { get; } = cts;
        public bool CancelRequested { get; set; }

        public void AttachProcess(Process process) => _process = process;

        public void KillProcessTree()
        {
            try
            {
                if (_process is not null && !_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Process may have exited concurrently
            }
        }

        public void MarkCompleted() => _done.TrySetResult();

        public async Task WaitForTerminationAsync(TimeSpan timeout, CancellationToken ct)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            await _done.Task.WaitAsync(timeoutCts.Token);
        }
    }
}
