using System.Diagnostics;
using System.Text;
using AgentTeam.Infrastructure.Local.Runners;

namespace AgentTeam.Runner;

internal sealed record ActionResult(int ExitCode, string Output);
internal delegate Task<ActionResult> RunCommand(string workspace, string tool, string[] arguments,
    CancellationToken ct, string? index = null);

internal static class ActionProcess
{
    private static string NpmCli(string node) =>
        Path.Combine(Path.GetDirectoryName(node)!, "node_modules", "npm", "bin", "npm-cli.js");

    internal static string? Find(string name, string workspace)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(Path.IsPathFullyQualified))
        {
            if (WorkspaceFiles.Within(workspace, dir)) continue;
            var path = Path.Combine(dir, name == "npm" ? "node.exe" : name + ".exe");
            if (File.Exists(path) && (name != "npm" || File.Exists(NpmCli(path)))) return path;
            if (name == "az" && File.Exists(Path.Combine(dir, "az.cmd")))
            {
                // Azure CLI for Windows ships a private Python entry point alongside wbin.
                var python = Path.GetFullPath(Path.Combine(dir, "..", "python.exe"));
                if (!WorkspaceFiles.Within(workspace, python) && File.Exists(python)) return python;
            }
        }
        return null;
    }

    internal static Task<ActionResult> RunAsync(string workspace, string tool, string[] arguments,
        CancellationToken ct, string? index = null) => ExecuteAsync(workspace, workspace, tool, arguments, ct, index);

    // Commands run in one checkout, but no sibling checkout may supply the executable.
    internal static RunCommand ForWorkspace(string workspace) => (checkout, tool, args, ct, index) =>
        ExecuteAsync(workspace, checkout, tool, args, ct, index);

    private static async Task<ActionResult> ExecuteAsync(string workspace, string checkout, string tool,
        string[] arguments, CancellationToken ct, string? index)
    {
        var isGit = tool is "git" or "gh" or "az";
        var info = new ProcessStartInfo
        {
            FileName = Find(tool, workspace) ?? throw new InvalidOperationException($"Missing {tool}."),
            WorkingDirectory = isGit ? AppContext.BaseDirectory : checkout, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        // Invoke npm through its Node installation, without a command shell or .cmd expansion.
        if (tool == "npm") info.ArgumentList.Add(NpmCli(info.FileName));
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
            if (index != null) info.Environment["GIT_INDEX_FILE"] = index;
        }
        if (tool == "gh")
        {
            info.Environment["GH_PROMPT_DISABLED"] = "1";
            info.Environment["GH_HOST"] = "github.com";
        }
        ct.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {tool}.");
        try
        {
            var output = TailAsync(process.StandardOutput, ct);
            var error = TailAsync(process.StandardError, ct);
            process.StandardInput.Close();
            await process.WaitForExitAsync(ct);
            var stdout = await output;
            var stderr = await error;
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
            if (result.Length > 8192) result.Remove(0, result.Length - 8192);
        }
        return result.ToString();
    }
}
