using System.Security.Cryptography;
using System.Text.Json;
using AgentTeam.Core.Models;

namespace AgentTeam.Runner;

internal sealed record WorkspaceDiscovery(bool Checks, bool Publish, string? Overrides = null)
{
    private sealed record CheckoutOverride(string? BaseBranch = null, string? Solution = null,
        Dictionary<string, string[]>? Commands = null);

    public string[] ValidateOverrides(string workspace) => [.. ReadOverrides(workspace).Keys];

    private Dictionary<string, CheckoutOverride> ReadOverrides(string workspace)
    {
        if (Overrides == null) return [];
        var file = new FileInfo(Overrides);
        if (file.FullName.StartsWith(@"\\") || WorkspaceFiles.Within(workspace, file.FullName) ||
            !file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            file.Length > 32768) throw new ArgumentException("Use a local overrides file outside the workspace, up to 32 KiB.");
        for (var dir = file.Directory; dir != null; dir = dir.Parent)
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new ArgumentException("Overrides paths cannot contain links.");
        var entries = JsonSerializer.Deserialize<Dictionary<string, CheckoutOverride>>(File.ReadAllBytes(file.FullName), ExecutionPolicy.Json)
            ?? throw new ArgumentException("Expected overrides keyed by checkout folder.");
        foreach (var (alias, entry) in entries)
        {
            if (!RunnerActions.ValidAlias(alias) || entry == null ||
                entry.BaseBranch != null && !RunnerActions.ValidBranch(entry.BaseBranch) ||
                !Checks && (entry.Commands != null || entry.Solution != null) ||
                entry.Commands != null && (entry.Commands.Count == 0 || !entry.Commands.Keys.All(RunnerActions.IsCheck)) ||
                entry.Solution != null && entry.Commands?.Keys.Any(k => k is "build_project" or "run_tests") == true)
                throw new ArgumentException($"Invalid branch or native check override for {alias}.");
            if (entry.Commands != null)
                new ExecutionPolicy(alias, entry.Commands.Select(c => new NativeCommand(c.Key, c.Value)).ToArray()).Validate();
        }
        return entries;
    }

    private static async Task<(RunnerRepository Grant, string Remote)> IdentifyAsync(string workspace, string alias,
        string[] actions, CheckoutOverride? entry, CancellationToken ct)
    {
        var root = WorkspaceFiles.RepositoryRoot(workspace, alias);
        var run = ActionProcess.ForWorkspace(workspace);
        var (provider, remote) = await GitActions.ReadOriginAsync(root, ct, run);
        var branch = entry?.BaseBranch ?? await GitActions.DefaultBranchAsync(root, run, ct);
        var grants = actions.Where(a => a != "create_pr" || branch != null).ToArray();
        // Bind trust to this clone and destination, not to the movable HEAD commit or folder name alone.
        var created = Directory.GetCreationTimeUtc(Path.Combine(root, ".git")).Ticks;
        var identity = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { alias, provider, remote, created, branch, grants, entry })));
        return (new(alias, provider, grants, identity, branch, entry != null), remote);
    }

    public async Task<RunnerRepository[]> ScanAsync(string workspace, string[] actions, CancellationToken ct)
    {
        var entries = ReadOverrides(workspace);
        var inventory = new List<RunnerRepository>();
        foreach (var dir in new DirectoryInfo(workspace).EnumerateDirectories().OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint) || !Directory.Exists(Path.Combine(dir.FullName, ".git"))) continue;
            if (inventory.Count == RunnerActions.MaxRepositories)
            {
                Console.Error.WriteLine($"Discovery limit of {RunnerActions.MaxRepositories} checkouts reached. Additional folders are unavailable.");
                break;
            }
            try
            {
                var checkout = await IdentifyAsync(workspace, dir.Name, actions, entries.GetValueOrDefault(dir.Name), ct);
                inventory.Add(checkout.Grant);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Skipped {dir.Name}: {ex.Message}");
            }
        }
        return [.. inventory];
    }

    public async Task<ExecutionPolicy> ResolveAsync(string workspace, RunnerProfile profile, string[] selected,
        bool checks, CancellationToken ct, IsolatedWorkspace? isolated = null)
    {
        if (!profile.DiscoverRepositories || !profile.AllowsRepositories(selected))
            throw new ActionDeniedException("Select discovered checkouts for this task.");
        var entries = ReadOverrides(workspace);
        var policies = new Dictionary<string, ExecutionPolicy>();
        foreach (var alias in selected)
        {
            var entry = entries.GetValueOrDefault(alias);
            var (grant, remote) = await IdentifyAsync(workspace, alias, profile.Actions!, entry, ct);
            if (!profile.Repositories!.Any(grant.SameCheckout))
                throw new ActionDeniedException($"Checkout {alias} changed since discovery. Refresh and review it before retrying.");
            var root = WorkspaceFiles.RepositoryRoot(workspace, alias);
            if (isolated != null) root = (await isolated.PrepareAsync(root, alias, ct)).Path;
            var commands = Checks && checks ? DetectTargets(root, entry, ct) : [];
            policies.Add(alias, new(alias, commands, grant.Actions.Where(RunnerActions.IsGit).ToArray(),
                remote, grant.BaseBranch ?? "", Provider: grant.Provider, DiscoveredBase: entry?.BaseBranch == null));
        }
        return new("workspace", Repositories: policies);
    }

    private static bool IsSolution(string file) =>
        Path.GetExtension(file).ToLowerInvariant() is ".sln" or ".slnx" or ".slnf";

    private static bool IsProject(string file) =>
        Path.GetExtension(file).ToLowerInvariant() is ".csproj" or ".vbproj" or ".fsproj";

    internal static IEnumerable<string> Manifests(string root, CancellationToken ct)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new(root));
        while (pending.TryPop(out var directory))
        {
            ct.ThrowIfCancellationRequested();
            if (directory.FullName != root && Path.Exists(Path.Combine(directory.FullName, ".git"))) continue;
            foreach (var item in directory.EnumerateFileSystemInfos())
            {
                if (item.Attributes.HasFlag(FileAttributes.ReparsePoint) || !WorkspaceFiles.AllowedName(item.Name)) continue;
                if (item is DirectoryInfo child) pending.Push(child);
                else if (IsSolution(item.Name) || IsProject(item.Name) || item.Name.Equals("package.json", StringComparison.OrdinalIgnoreCase))
                    yield return Path.GetRelativePath(root, item.FullName);
            }
        }
    }

    private static NativeCommand[] DetectTargets(string root, CheckoutOverride? entry, CancellationToken ct)
    {
        var commands = new List<NativeCommand>();
        var files = Manifests(root, ct).Order(StringComparer.Ordinal).ToArray();
        var solutions = files.Where(IsSolution).ToArray();
        var targets = solutions.Length > 0 ? solutions : files.Where(IsProject).ToArray();
        if (entry?.Solution is { } solution)
        {
            if ((!IsSolution(solution) && !IsProject(solution)) || !File.Exists(WorkspaceFiles.Resolve(root, solution)))
                throw new ArgumentException("Check the local solution override.");
            targets = [solution];
        }
        foreach (var target in targets)
        {
            WorkspaceFiles.Resolve(root, target);
            commands.Add(new("build_project", ["dotnet", "build", @".\" + target, "-c", "Release"], target));
            commands.Add(new("run_tests", ["dotnet", "test", @".\" + target, "-c", "Release"], target));
        }
        foreach (var file in files.Where(f => Path.GetFileName(f).Equals("package.json", StringComparison.OrdinalIgnoreCase)))
        {
            var path = WorkspaceFiles.Resolve(root, file);
            var dir = Path.GetDirectoryName(file);
            commands.AddRange(ExecutionPolicy.NpmChecks(path, string.IsNullOrEmpty(dir) ? "." : @".\" + dir, file) ?? []);
        }
        foreach (var (action, args) in entry?.Commands ?? [])
        {
            commands.RemoveAll(c => c.Action == action);
            commands.Add(new(action, args));
        }
        return [.. commands];
    }
}
