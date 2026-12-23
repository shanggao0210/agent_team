using System.Diagnostics;
using System.Text;
using AgentTeam.Core.Models;
using AgentTeam.Infrastructure.Local.Runners;

namespace AgentTeam.Runner;

internal sealed record ActionResult(int ExitCode, string Output);
internal readonly record struct CommandOptions(string? GitIndex = null, bool IsTest = false);
internal delegate Task<ActionResult> RunCommand(string workspace, string tool, string[] arguments,
    CancellationToken ct, CommandOptions options = default);

internal static class ActionProcess
{
    internal const int MaxOutputLength = 8192;

    private static string NpmCli(string node) =>
        Path.Combine(Path.GetDirectoryName(node)!, "node_modules", "npm", "bin", "npm-cli.js");

    internal static string? Find(string name, string workspace) => Find(name, workspace, workspace);

    private static string? Find(string name, string workspace, string executionRoot)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(Path.IsPathFullyQualified))
        {
            if (WorkspaceFiles.Within(workspace, dir) || WorkspaceFiles.Within(executionRoot, dir)) continue;
            var path = Path.Combine(dir, name == "npm" ? "node.exe" : name + ".exe");
            if (File.Exists(path) && (name != "npm" || File.Exists(NpmCli(path)))) return path;
            if (name == "az" && File.Exists(Path.Combine(dir, "az.cmd")))
            {
                // Azure CLI for Windows ships a private Python entry point alongside wbin.
                var python = Path.GetFullPath(Path.Combine(dir, "..", "python.exe"));
                if (!WorkspaceFiles.Within(workspace, python) && !WorkspaceFiles.Within(executionRoot, python) && File.Exists(python)) return python;
            }
        }
        return null;
    }

    internal static Task<ActionResult> RunAsync(string workspace, string tool, string[] arguments,
        CancellationToken ct, CommandOptions options = default) => ExecuteAsync(workspace, workspace, workspace, tool, arguments, ct, options);

    // Commands run in one checkout, but no sibling checkout may supply the executable.
    internal static RunCommand ForWorkspace(string workspace, string? executionRoot = null) => (checkout, tool, args, ct, options) =>
        ExecuteAsync(workspace, executionRoot ?? workspace, checkout, tool, args, ct, options);

    internal static int RunNativeCheck(string workspace, string executionRoot, string checkout, string tool, string[] arguments)
    {
        if (!RunnerActions.IsNativeTool(tool) || !Path.IsPathFullyQualified(workspace) ||
            !Path.IsPathFullyQualified(executionRoot) || !Path.IsPathFullyQualified(checkout) ||
            !WorkspaceFiles.Within(executionRoot, checkout) ||
            !Console.IsInputRedirected || Console.ReadLine() != "start")
            throw new InvalidOperationException("Invalid native check launch.");

        var info = new ProcessStartInfo
        {
            FileName = Find(tool, workspace, executionRoot) ?? throw new InvalidOperationException($"Missing {tool}."),
            WorkingDirectory = checkout, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true
        };
        // Invoke npm through its Node installation, without a command shell or .cmd expansion.
        if (tool == "npm") info.ArgumentList.Add(NpmCli(info.FileName));
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {tool}.");
        process.StandardInput.Close();
        process.WaitForExit();
        return process.ExitCode;
    }

    private static async Task<ActionResult> ExecuteAsync(string workspace, string executionRoot, string checkout, string tool,
        string[] arguments, CancellationToken ct, CommandOptions options)
    {
        var isGit = tool is "git" or "gh" or "az";
        var rawGitPaths = tool == "git" && arguments.Contains("-z");
        var info = new ProcessStartInfo
        {
            FileName = isGit ? Find(tool, workspace, executionRoot) ?? throw new InvalidOperationException($"Missing {tool}.")
                : Path.Combine(AppContext.BaseDirectory, "agentteam-runner.exe"),
            WorkingDirectory = AppContext.BaseDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = rawGitPaths ? Encoding.UTF8 : null
        };
        if (!isGit)
        {
            info.ArgumentList.Add("--native-check");
            info.ArgumentList.Add(workspace);
            info.ArgumentList.Add(executionRoot);
            info.ArgumentList.Add(checkout);
            info.ArgumentList.Add(tool);
            info.Environment["MSBUILDDISABLENODEREUSE"] = "1";
            if (tool == "npm" && options.IsTest) info.Environment["CI"] = "true";
        }
        if (tool == "az")
        {
            info.Environment["AZURE_EXTENSION_USE_DYNAMIC_INSTALL"] = "no";
            if (Path.GetFileName(info.FileName).Equals("python.exe", StringComparison.OrdinalIgnoreCase))
                foreach (var arg in new[] { "-I", "-B", "-m", "azure.cli" }) info.ArgumentList.Add(arg);
        }
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        if (tool == "git")
        {
            foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                info.Environment.Remove(key);
            info.Environment["GIT_TERMINAL_PROMPT"] = "0";
            info.Environment["GCM_INTERACTIVE"] = "never";
            if (options.GitIndex != null) info.Environment["GIT_INDEX_FILE"] = options.GitIndex;
        }
        if (tool == "gh")
        {
            info.Environment["GH_PROMPT_DISABLED"] = "1";
            info.Environment["GH_HOST"] = "github.com";
        }
        ct.ThrowIfCancellationRequested();
        using var job = isGit ? null : new NativeCheckJob();
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {tool}.");
        try
        {
            Task<string> output, error;
            try
            {
                job?.Start(process, ct);
                output = TailAsync(process.StandardOutput, ct);
                error = TailAsync(process.StandardError, ct);
                process.StandardInput.Close();
                await process.WaitForExitAsync(ct);
            }
            finally
            {
                // Even a successful command can leave workers holding the checkout or output pipes.
                if (job != null) await job.TerminateAsync();
            }
            var stdout = await output.WaitAsync(ct);
            var stderr = await error.WaitAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (rawGitPaths && process.ExitCode == 0) return new(0, stdout);
            return new(process.ExitCode, (isGit && process.ExitCode == 0 ? stdout : $"{stdout}\n{stderr}").Trim());
        }
        finally { await LocalPcRuntimeAdapter.EnsureStoppedAsync(process); }
    }

    private static async Task<string> TailAsync(StreamReader reader, CancellationToken ct)
    {
        var result = new StringBuilder();
        var buffer = new char[4096];
        while (await reader.ReadAsync(buffer, ct) is var n && n > 0)
        {
            result.Append(buffer, 0, n);
            if (result.Length > MaxOutputLength) result.Remove(0, result.Length - MaxOutputLength);
        }
        return result.ToString();
    }
}
