using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using AgentTeam.Core.Models;

namespace AgentTeam.Infrastructure.Local.Runners;

public sealed partial class LocalPcRuntimeAdapter
{
    // A paired task is data, never a command, executable, absolute path or CLI flag.
    internal static ProcessStartInfo PairedStartInfo(RunnerJob job, string workspace, bool allowRead, string? actionPrompt = null)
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
        string[] args = [
            "copilot", "--no-aec", "--no-input-processing", "--no-config-plugins", "--no-default-mcps",
            "--disable-builtin-mcps", "--no-custom-instructions", "--no-auto-update", "--no-ask-user",
            "--disallow-temp-dir", "--sync-session=off",
            "--deny-tool", "shell", "--deny-tool", "write", "--available-tools", "task_complete"
        ];
        foreach (var arg in args) info.ArgumentList.Add(arg);
        if (job.Tools.Contains("fs_read"))
            foreach (var tool in new[] { "view", "glob", "grep" }) info.ArgumentList.Add(tool);
        foreach (var arg in new[] { "--session-id", job.Attempt.RunId, "-C", workspace, "--output-format", "json", "--stream", "on", "-p" })
            info.ArgumentList.Add(arg);
        info.ArgumentList.Add($"""
            You are {job.Name} ({job.Role}). {job.Instructions}
            Objective: {job.Objective}
            Context: {job.Inputs}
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
        var info = PairedStartInfo(job, workspace, allowRead, actionPrompt);
        info.FileName = FindAgency() ?? throw new InvalidOperationException("Install agency.exe on PATH.");
        return RunPairedProcessAsync(info, job.Attempt.RunId, publish, ct);
    }

    internal async Task<string> RunPairedProcessAsync(ProcessStartInfo info, string runId,
        Action<RunnerNote> publish, CancellationToken ct)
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
                }, line, last, ct);
                if (!string.IsNullOrWhiteSpace(output)) summary = output;
            }
            await process.WaitForExitAsync(ct);
            await errors;
            if (process.ExitCode != 0) throw new InvalidOperationException($"Agency exited with code {process.ExitCode}.");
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
