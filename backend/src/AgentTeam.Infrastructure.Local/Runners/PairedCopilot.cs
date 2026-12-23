using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentTeam.Core.Models;

namespace AgentTeam.Infrastructure.Local.Runners;

public sealed partial class LocalPcRuntimeAdapter
{
    public bool RestrictPairedTools { get; init; }

    // A paired task is data, never a command, executable, absolute path or CLI flag.
    internal static ProcessStartInfo PairedStartInfo(RunnerJob job, string workspace, bool allowRead,
        string? actionPrompt = null, bool restricted = false)
    {
        if (!Guid.TryParseExact(job.Attempt.RunId, "D", out _) || !Path.IsPathFullyQualified(workspace) ||
            !Directory.Exists(workspace) || job.Tools.Any(tool => tool != "fs_read" || !allowRead))
            throw new ArgumentException("Workspace or tool not approved on this device.");

        var info = new ProcessStartInfo
        {
            WorkingDirectory = workspace, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        info.Environment.Remove("COPILOT_ALLOW_ALL");
        info.Environment.Remove("COPILOT_ASSISTED_APPROVAL");
        void Add(params string[] args)
        {
            foreach (var arg in args) info.ArgumentList.Add(arg);
        }

        var localTools = job.Type == "local_pc" && !restricted;
        var read = job.Tools.Contains("fs_read");
        Add("copilot", "--no-input-processing");
        if (localTools)
        {
            // mcp:* selects tools, not permissions. Keep auto-approval paired with the allowlist below.
            Add("--enable-all-github-mcp-tools", "--allow-all-tools", "--deny-tool", "memory", "--deny-tool", "url");
            if (!read) Add("--deny-tool", "read");
        }
        else Add("--no-aec", "--no-config-plugins", "--no-default-mcps", "--disable-builtin-mcps");
        Add("--no-custom-instructions", "--no-auto-update", "--no-ask-user", "--disallow-temp-dir", "--sync-session=off",
            "--deny-tool", "shell", "--deny-tool", "write", "--available-tools", "task_complete");
        if (localTools) Add("skill", "mcp:*");
        if (read) Add("view", "glob", "grep");
        if (actionPrompt != null)
        {
            // Agency enables autopilot. Only the broker can continue after executing a proposed step.
            Add("--max-autopilot-continues", "0");
        }
        Add("--session-id", job.Attempt.RunId, "-C", workspace, "--output-format", "json", "--stream", "on", "-p");
        var guidance = localTools ? """
            You may invoke available skills and MCP tools directly before returning your answer. Use them only within
            the requested task. Do not repeat external writes or use MCPs to bypass runner grants or approvals.
            Use only the runner's broker for workspace edits, checks, scripts, commits, pushes, PR creation and deployment.
            """ : "";
        info.ArgumentList.Add($"""
            You are {job.Name} ({job.Role}). {job.Instructions}
            Objective: {job.Objective}
            Context: {job.Inputs}
            {guidance}
            {actionPrompt ?? "Return a standalone Markdown report."}
            Do not include secrets or credentials.
            """);
        return info;
    }

    public static string? FindAgency() => Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator)
        .Where(Path.IsPathFullyQualified).Select(dir => Path.Combine(dir, "agency.exe")).FirstOrDefault(File.Exists);

    public Task<string> ExecutePairedAsync(RunnerJob job, string workspace, bool allowRead,
        Action<RunnerNote> publish, string? actionPrompt, CancellationToken ct)
    {
        var info = PairedStartInfo(job, workspace, allowRead, actionPrompt, RestrictPairedTools);
        info.FileName = FindAgency() ?? throw new InvalidOperationException("Install agency.exe on PATH.");
        return RunPairedProcessAsync(info, job.Attempt.RunId, publish, ct, brokerTurn: actionPrompt != null);
    }

    internal async Task<string> RunPairedProcessAsync(ProcessStartInfo info, string runId,
        Action<RunnerNote> publish, CancellationToken ct, bool brokerTurn = false)
    {
        using var process = new Process { StartInfo = info };
        ct.ThrowIfCancellationRequested();
        process.Start();
        var last = new StringBuilder();
        string? summary = null;
        try
        {
            process.StandardInput.Close();
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
            while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                var output = await HandleJsonlLineAsync(runId, "runner", "agent", (progress, _) =>
                {
                    // Do not send CLI stdout, tool arguments, local paths or transcripts to the control plane.
                    if (progress.Event is { } evt)
                        publish(evt.Type switch
                        {
                            "tool_called" => new("tool_called", "Copilot invoked a tool."),
                            "step_started" => new("message", "Copilot session initialized."),
                            _ => new("message", "Copilot produced a response.")
                        });
                    return Task.CompletedTask;
                }, line, last, ct, brokerTurn);
                if (string.IsNullOrWhiteSpace(output)) continue;
                if (!brokerTurn) summary = output;
                else if (summary == null && output.StartsWith('{') &&
                         JsonElement.Parse(output).TryGetProperty("action", out var action) && action.ValueKind == JsonValueKind.String)
                    summary = output;
            }
            await process.WaitForExitAsync(ct);
            await errors;
            if (process.ExitCode != 0) throw new InvalidOperationException($"Agency exited with code {process.ExitCode}.");
            if (brokerTurn)
                return summary ?? throw new JsonException("Agency did not return a standalone JSON broker action.");
            var report = ChoosePrimaryOutput(summary, last.ToString());
            if (report.Length == 0) throw new InvalidOperationException("Agency returned no report.");
            return report;
        }
        finally
        {
            await EnsureStoppedAsync(process);
        }
    }

    public static string RedactReport(string text)
    {
        if (text.Contains("PRIVATE KEY-----", StringComparison.OrdinalIgnoreCase))
            return "[Report withheld: possible private key material.]";
        return SensitiveLine().Replace(text, "[redacted]");
    }

    [GeneratedRegex(@"^.*(?:\bbearer\s+|password\s*[:=]|(?:secret|token|api[_-]?key|accountkey|sharedaccesskey)['""]?\s*[:=]|gh[pousr]_|github_pat_|[?&]sig=|\b[A-Z]:[\\/]).*$",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.NonBacktracking)]
    private static partial Regex SensitiveLine();
}
