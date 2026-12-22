using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AgentTeam.Core.Models;

namespace AgentTeam.Runner;

internal sealed record NativeCommand(string Action, string[] Args, string? Target = null);

// Loaded once at pairing, then stored with the local protected registration. Never loaded from a job.
internal sealed record ExecutionPolicy(string Name, NativeCommand[]? Commands = null,
    string[]? Git = null, string? Repository = null, string BaseBranch = "main", string? DeploymentEnvironment = null,
    string Provider = "github", Dictionary<string, ExecutionPolicy>? Repositories = null, bool DiscoveredBase = false)
{
    private sealed record ProfileFile(string Name, Dictionary<string, string[]>? Commands = null,
        string[]? Git = null, string? Repository = null, string BaseBranch = "main", string? DeploymentEnvironment = null,
        Dictionary<string, RepositoryFile>? Repositories = null);

    private sealed record RepositoryFile(string Provider, string BaseBranch, string? Solution = null,
        Dictionary<string, string[]>? Commands = null);

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    public string[] Actions() => Repositories == null
        ? [.. (Commands ?? []).Select(c => c.Action).Distinct(), .. Git ?? []]
        : Repositories.Values.SelectMany(repo => repo.Actions()).Distinct().ToArray();

    public RunnerRepository[]? Grants() => Repositories?.Select(pair =>
        new RunnerRepository(pair.Key, pair.Value.Provider, pair.Value.Actions())).ToArray();

    public static async Task<ExecutionPolicy> LoadAsync(string path, string workspace, CancellationToken ct)
    {
        if (new FileInfo(path).Length > 32768) throw new ArgumentException("Profile exceeds 32 KiB.");
        var file = JsonSerializer.Deserialize<ProfileFile>(File.ReadAllBytes(path), Json)
            ?? throw new ArgumentException("Missing execution profile.");
        var policy = new ExecutionPolicy(file.Name, file.Commands?.Select(c => new NativeCommand(c.Key, c.Value)).ToArray(),
            file.Git, file.Repository, file.BaseBranch, file.DeploymentEnvironment);
        if (file.Repositories != null)
        {
            if (file.Repositories.Count is < 1 or > RunnerActions.MaxRepositories ||
                file.Commands != null || file.Repository != null || file.DeploymentEnvironment != null ||
                file.Git is not { Length: > 0 } || file.Git.Contains("deploy"))
                throw new ArgumentException("A repository group requires 1-32 checkouts, per-repository commands and shared Git actions without deploy.");
            var repos = new Dictionary<string, ExecutionPolicy>(StringComparer.OrdinalIgnoreCase);
            var run = ActionProcess.ForWorkspace(workspace);
            foreach (var (alias, entry) in file.Repositories)
            {
                if (entry == null || !RunnerActions.ValidAlias(alias) || repos.ContainsKey(alias))
                    throw new ArgumentException("Use distinct, nonempty repository folder aliases.");
                var root = WorkspaceFiles.RepositoryRoot(workspace, alias);
                var (provider, remote) = await GitActions.ReadOriginAsync(root, ct, run);
                if (provider != entry.Provider) throw new ArgumentException($"Unexpected Git provider for {alias}.");
                var commands = entry.Commands?.Select(c => new NativeCommand(c.Key, c.Value)).ToList() ?? [];
                if (entry.Solution != null)
                {
                    if (entry.Commands?.Keys.Any(k => k is "build_project" or "run_tests") == true ||
                        Path.GetExtension(entry.Solution).ToLowerInvariant() is not (".sln" or ".slnx" or ".csproj" or ".slnf") ||
                        !File.Exists(WorkspaceFiles.Resolve(root, entry.Solution)))
                        throw new ArgumentException($"Check the solution path and conflicting build/test commands for {alias}.");
                    commands.Add(new("build_project", ["dotnet", "build", entry.Solution, "-c", "Release"]));
                    commands.Add(new("run_tests", ["dotnet", "test", entry.Solution, "-c", "Release"]));
                }
                repos.Add(alias, new(alias, [.. commands], file.Git, remote, entry.BaseBranch, Provider: entry.Provider));
            }
            policy = new(file.Name, Repositories: repos);
        }
        policy.Validate();
        return policy;
    }

    public static ExecutionPolicy DetectChecks(string workspace)
    {
        var commands = new List<NativeCommand>();
        foreach (var directory in new[] { workspace, WorkspaceFiles.Resolve(workspace, "backend") })
        {
            if (!Directory.Exists(directory)) continue;
            var projects = Directory.GetFiles(directory)
                .Where(p => Path.GetExtension(p).ToLowerInvariant() is ".sln" or ".slnx" or ".csproj" or ".fsproj" or ".vbproj")
                .ToArray();
            var solutions = projects.Where(p => Path.GetExtension(p).StartsWith(".sln", StringComparison.OrdinalIgnoreCase)).ToArray();
            var targets = solutions.Length > 0 ? solutions : projects;
            if (targets.Length == 0) continue;
            if (targets.Length > 1) throw new ArgumentException("Multiple .NET targets found. Select one in a local profile.");
            var target = Path.GetRelativePath(workspace, targets[0]);
            WorkspaceFiles.Resolve(workspace, target);
            commands.Add(new("build_project", ["dotnet", "build", @".\" + target]));
            commands.Add(new("run_tests", ["dotnet", "test", @".\" + target]));
            break;
        }

        foreach (var directory in new[] { ".", "web" })
        {
            var path = WorkspaceFiles.Resolve(workspace, directory == "." ? "package.json" : @"web\package.json");
            if (!File.Exists(path)) continue;
            var npm = NpmChecks(path, directory);
            if (npm == null) continue;
            commands.AddRange(npm);
            break;
        }
        if (commands.Count == 0)
            throw new ArgumentException("No .NET target or npm build, test or lint scripts found. Use a local profile instead.");
        var policy = new ExecutionPolicy("native-checks", [.. commands]);
        policy.Validate();
        return policy;
    }

    internal static NativeCommand[]? NpmChecks(string path, string directory, string? target = null)
    {
        if (new FileInfo(path).Length > 2 * 1024 * 1024) throw new ArgumentException("Package manifest exceeds 2 MiB.");
        using var package = JsonDocument.Parse(File.ReadAllBytes(path));
        if (package.RootElement.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Expected a package manifest object.");
        if (!package.RootElement.TryGetProperty("scripts", out var scripts)) return null;
        if (scripts.ValueKind != JsonValueKind.Object) throw new ArgumentException("Invalid npm scripts object.");
        var commands = new List<NativeCommand>();
        foreach (var (script, action) in new[] { ("build", "build_project"), ("test", "run_tests"), ("lint", "run_lint") })
            if (scripts.TryGetProperty(script, out var value) && value.ValueKind == JsonValueKind.String)
                commands.Add(new(action, ["npm", "--prefix", directory, "run", script], target));
        if (target != null && !scripts.TryGetProperty("lint", out _) &&
            scripts.TryGetProperty("validate", out var validate) && validate.ValueKind == JsonValueKind.String)
            commands.Add(new("run_lint", ["npm", "--prefix", directory, "run", "validate"], target));
        return [.. commands];
    }

    internal void Validate()
    {
        var actions = Actions();
        if (!Regex.IsMatch(Name ?? "", @"\A[A-Za-z0-9_-]{1,40}\z") ||
            actions.Length is < 1 or > 24 || actions.Distinct().Count() != actions.Length)
            throw new ArgumentException("Use a short profile name and 1-24 distinct actions.");
        if (Repositories != null)
        {
            if (Repositories.Count is < 1 or > RunnerActions.MaxRepositories || Commands != null || Git != null ||
                Repositories.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != Repositories.Count)
                throw new ArgumentException("Invalid repository group.");
            foreach (var (alias, repo) in Repositories)
            {
                if (!RunnerActions.ValidAlias(alias) || repo.Name != alias || repo.Repositories != null ||
                    repo.Git == null || repo.Git.Contains("deploy") ||
                    !RunnerActions.HasPrerequisites(["fs_read", "fs_write", .. repo.Actions()]))
                    throw new ArgumentException("Check repository names and publishing prerequisites.");
                repo.Validate();
            }
            return;
        }
        foreach (var (name, args, _) in Commands ?? [])
        {
            if (!(RunnerActions.IsCheck(name) || RunnerActions.IsScript(name)) ||
                args is not { Length: > 0 and <= 16 } ||
                args.Any(a => a is not { Length: > 0 and <= 120 } || a.Any(char.IsControl)) ||
                JsonSerializer.Serialize(args).Length > 192)
                throw new ArgumentException("Use build_project, run_tests, run_lint or script:NAME with a short fixed argument list.");
            if (!RunnerActions.IsNativeTool(args[0]))
                throw new ArgumentException("Use dotnet, node, npm, pwsh or powershell from the device PATH.");
        }
        if (Git == null) return;
        if (Provider is not ("github" or "azure_devops") || !Git.All(RunnerActions.IsGit) ||
            !RunnerActions.ValidBranch(BaseBranch) ||
            Git.Any(t => t is "git_push" or "create_pr" or "deploy") &&
            !ValidRepository(Provider, Repository) ||
            Git.Contains("deploy") && (Provider != "github" || !Regex.IsMatch(DeploymentEnvironment ?? "", @"\A[a-zA-Z0-9_-]{1,40}\z")))
            throw new ArgumentException("Check Git actions, repository, base branch and deployment environment.");
    }

    internal static bool ValidRepository(string provider, string? repository)
    {
        var parts = (repository ?? "").Split('/');
        return parts.Length == (provider == "azure_devops" ? 3 : 2) &&
            parts.All(p => Regex.IsMatch(p, @"\A[A-Za-z0-9][a-zA-Z0-9_.-]{0,99}\z"));
    }

    public RunnerDependency[] CheckTools(string workspace, Func<string, string, string?> find)
    {
        IEnumerable<ExecutionPolicy> policies = Repositories == null ? [this] : Repositories.Values;
        return policies.SelectMany(p => p.Commands ?? []).Select(c => c.Args[0]).Distinct().Order(StringComparer.Ordinal)
            .Concat(RunnerActions.RequiredGitTools(Actions(), Grants()))
            .Select(tool => new RunnerDependency(tool, find(tool, workspace) == null ? "missing" : "found"))
            .ToArray();
    }
}
