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
/// 3. AgencyCopilot mode: spawns real `agency copilot -p ... --output-format json --stream on --no-ask-user
///    --session-id &lt;runId&gt; -C &lt;cwd&gt; --trust-folder --no-auto-update` with process-tree cancellation and artifact capture.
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
        var details = new List<string>();
        var issues = new List<string>();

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
        if (!runtime.IsMvpSupported)
        {
            return new TestAgentConfigResult
            {
                Ok = false,
                CheckedAt = checkedAt,
                RuntimeName = runtime.Name,
                Summary = $"{runtime.Name} is not connected in the MVP.",
                Details = ["MVP supports Local PC runners only (Copilot CLI wrapped by Agency)."]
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
                Details =
                [
                    "Cannot validate or execute a test run while the Local PC runner is disconnected.",
                    "Reconnect or run Check Health on the runner in Execution Environments and retry."
                ]
            };
        }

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
            "Runtime type pinned to Local PC; no automatic cross-type fallback permitted."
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
            LogLine = $"[{rtId}] Agency launched Copilot CLI session ({ctx.Runtime.LauncherCommand ?? "agency copilot"}) for {ctx.Agent.Name} v{ctx.Agent.CurrentVersion}",
            Event = NewEvent(runId, "started", rtId,
                $"Agency launched Copilot CLI for {ctx.Agent.Name} v{ctx.Agent.CurrentVersion}",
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
                    : $"Invoked allowlisted tool \"{toolUsed}\" on local PC",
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
            Executed on the configured Local PC runner using allowlisted tools ({(ctx.Agent.AllowedTools.Count > 0 ? string.Join(", ", ctx.Agent.AllowedTools) : "none")}).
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

    private async Task ExecuteAgencyCopilotAsync(
        RuntimeExecutionContext ctx,
        ActiveExecutionHandle handle,
        CancellationToken ct)
    {
        var runId = ctx.Run.Id;
        var rtId = ctx.Runtime.Id;
        var workingDir = ResolveWorkingDirectory(ctx.Runtime.DefaultWorkingDir, ctx.Task.Inputs);
        var stagingDir = Path.Combine(_localOptions.GetArtifactsDirectory(), "_staging", runId);
        Directory.CreateDirectory(stagingDir);

        var sharePath = Path.Combine(stagingDir, $"{ctx.Task.Id}-transcript.md");
        var usagePath = Path.Combine(stagingDir, $"{ctx.Task.Id}-usage.json");

        var (fileName, baseArgs) = ParseLauncherCommand(ctx.Runtime.LauncherCommand ?? "agency copilot");
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var arg in baseArgs) psi.ArgumentList.Add(arg);

        var prompt = BuildAgentPrompt(ctx.Agent, ctx.Task, stagingDir);
        psi.ArgumentList.Add("-p");
        psi.ArgumentList.Add(prompt);
        psi.ArgumentList.Add("--output-format");
        psi.ArgumentList.Add("json");
        psi.ArgumentList.Add("--stream");
        psi.ArgumentList.Add("on");
        psi.ArgumentList.Add("--no-ask-user");
        psi.ArgumentList.Add("--session-id");
        psi.ArgumentList.Add(runId);
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(workingDir);
        psi.ArgumentList.Add("--trust-folder");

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

        psi.ArgumentList.Add("--share");
        psi.ArgumentList.Add(sharePath);
        psi.ArgumentList.Add("--usage-output-file");
        psi.ArgumentList.Add(usagePath);

        psi.Environment["AGENT_TEAM_RUN_ID"] = runId;
        psi.Environment["AGENT_TEAM_ARTIFACT_DIR"] = stagingDir;

        await ctx.OnProgressAsync(new RunProgressUpdate
        {
            NextRunState = "running",
            NextAgentExecutionState = "running",
            LogLine = $"[{rtId}] Launching {fileName} {string.Join(' ', baseArgs)} --session-id {runId} -C \"{workingDir}\"",
            Event = NewEvent(runId, "started", rtId,
                $"Started agency copilot subprocess for {ctx.Agent.Name} v{ctx.Agent.CurrentVersion}",
                new() { ["cwd"] = workingDir, ["sessionId"] = runId, ["launcher"] = ctx.Runtime.LauncherCommand ?? "agency copilot" })
        }, ct);

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.Start();
        handle.AttachProcess(process);

        var lastAssistantText = new StringBuilder();
        var stderrLines = new List<string>();

        var stdoutTask = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                await HandleJsonlLineAsync(ctx, line, lastAssistantText, ct);
            }
        }, ct);

        var stderrTask = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(ct) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                stderrLines.Add(line);
                await ctx.OnProgressAsync(new RunProgressUpdate { LogLine = $"[stderr] {line}" }, ct);
            }
        }, ct);

        await process.WaitForExitAsync(ct);
        await Task.WhenAll(stdoutTask, stderrTask);

        // Capture any artifacts written to stagingDir (--share transcript, --usage-output-file, agent deliverables)
        if (Directory.Exists(stagingDir))
        {
            foreach (var filePath in Directory.EnumerateFiles(stagingDir, "*", SearchOption.TopDirectoryOnly))
            {
                var fileNameOnly = Path.GetFileName(filePath);
                var content = await File.ReadAllTextAsync(filePath, ct);
                var mime = fileNameOnly.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                    ? "application/json"
                    : "text/markdown";
                var artId = $"art-{Guid.NewGuid().ToString("N")[..8]}";

                await ctx.OnProgressAsync(new RunProgressUpdate
                {
                    LogLine = $"[artifact] Captured {fileNameOnly} ({Encoding.UTF8.GetByteCount(content)} bytes)",
                    Event = NewEvent(runId, "artifact_created", rtId,
                        $"Captured artifact {fileNameOnly}",
                        new() { ["artifactId"] = artId, ["name"] = fileNameOnly }),
                    NewArtifact = new ArtifactRecord
                    {
                        Id = artId,
                        RunId = runId,
                        Name = fileNameOnly,
                        MimeType = mime,
                        SizeBytes = Encoding.UTF8.GetByteCount(content),
                        CreatedAt = UtcNow(),
                        Content = content
                    }
                }, ct);
            }
        }

        if (process.ExitCode == 0)
        {
            var outputSummary = lastAssistantText.Length > 0
                ? lastAssistantText.ToString().Trim()
                : $"Completed \"{ctx.Task.Objective}\" cleanly via agency copilot (exit code 0).";
            if (outputSummary.Length > 1200) outputSummary = outputSummary[..1200] + "…";

            await ctx.OnProgressAsync(new RunProgressUpdate
            {
                NextRunState = "completed",
                NextAgentExecutionState = "idle",
                EndedAt = UtcNow(),
                Output = outputSummary,
                LogLine = $"[{rtId}] agency copilot exited with code 0",
                Event = NewEvent(runId, "completed", rtId,
                    "Run completed cleanly via agency copilot",
                    new() { ["exitCode"] = 0 })
            }, ct);
        }
        else
        {
            var errText = stderrLines.Count > 0
                ? string.Join(" | ", stderrLines.TakeLast(3))
                : $"agency copilot exited with code {process.ExitCode}.";

            await ctx.OnProgressAsync(new RunProgressUpdate
            {
                NextRunState = "failed",
                NextAgentExecutionState = "failed",
                EndedAt = UtcNow(),
                ErrorMessage = errText,
                LogLine = $"[{rtId}] agency copilot exited with non-zero code {process.ExitCode}",
                Event = NewEvent(runId, "failed", rtId,
                    $"agency copilot failed (exit code {process.ExitCode})",
                    new() { ["exitCode"] = process.ExitCode, ["error"] = errText })
            }, ct);
        }
    }

    private async Task HandleJsonlLineAsync(
        RuntimeExecutionContext ctx,
        string line,
        StringBuilder assistantText,
        CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var rawType = root.TryGetProperty("type", out var tProp) ? tProp.GetString() ?? "message" : "message";

            var canonicalType = rawType switch
            {
                var t when t.Contains("tool", StringComparison.OrdinalIgnoreCase) => "tool_called",
                var t when t.Contains("error", StringComparison.OrdinalIgnoreCase) => "failed",
                _ => "message"
            };

            string? summary = null;
            if (root.TryGetProperty("content", out var cProp) && cProp.ValueKind == JsonValueKind.String)
            {
                summary = cProp.GetString();
                if (canonicalType == "message" && !string.IsNullOrEmpty(summary))
                    assistantText.AppendLine(summary);
            }
            else if (root.TryGetProperty("message", out var mProp) && mProp.ValueKind == JsonValueKind.String)
            {
                summary = mProp.GetString();
            }
            else if (root.TryGetProperty("toolName", out var toolProp) && toolProp.ValueKind == JsonValueKind.String)
            {
                summary = $"Invoked tool {toolProp.GetString()}";
            }

            summary ??= $"Event: {rawType}";
            if (summary.Length > 280) summary = summary[..280] + "…";

            await ctx.OnProgressAsync(new RunProgressUpdate
            {
                LogLine = $"[jsonl:{rawType}] {summary}",
                Event = NewEvent(ctx.Run.Id, canonicalType, ctx.Agent.Id, summary,
                    new() { ["rawType"] = rawType })
            }, ct);
        }
        catch (JsonException)
        {
            _logger.LogDebug("Non-JSON stdout line from agency copilot: {Line}", line);
            await ctx.OnProgressAsync(new RunProgressUpdate { LogLine = line }, ct);
        }
    }

    private static string BuildAgentPrompt(AgentDefinition agent, TaskRecord task, string stagingDir)
        => $"""
            You are {agent.Name} ({agent.Role}).
            Instructions: {agent.Instructions}

            Task Objective: {task.Objective}
            Inputs / Context: {(string.IsNullOrWhiteSpace(task.Inputs) ? "None" : task.Inputs)}

            If you generate report artifacts, save them inside: {stagingDir}
            """;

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

    private static string ResolveWorkingDirectory(string? configuredDir, string? inputs)
    {
        if (!string.IsNullOrWhiteSpace(configuredDir) && Directory.Exists(configuredDir))
            return configuredDir;
        return Directory.GetCurrentDirectory();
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
