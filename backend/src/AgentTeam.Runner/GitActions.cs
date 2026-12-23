using System.Text.RegularExpressions;

namespace AgentTeam.Runner;

internal sealed record PullRequestDraft(string Title, string Description);

internal sealed class GitActions(string root, string runId, ExecutionPolicy policy, RunCommand run,
    Func<string, string, CancellationToken, Task> approve, Func<string, CancellationToken, Task> milestone,
    string? alias = null, IsolatedCheckout? isolated = null)
{
    private readonly string _branch = alias == null ? $"agentteam/{runId}" : $"agentteam/{runId}-{alias}";
    private string? _commit;
    private bool _pushed;
    private bool _opened;
    private bool _deployed;

    internal static async Task<(string Provider, string Repository)> ReadOriginAsync(string root, CancellationToken ct, RunCommand command)
    {
        var result = await command(root, "git",
            ["-C", root, "remote", "get-url", "--push", "--all", "origin"], ct);
        if (result.ExitCode != 0 || result.Output.Length >= ActionProcess.MaxOutputLength || result.Output.Any(char.IsControl) ||
            !Uri.TryCreate(result.Output, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.Query != "" || uri.Fragment != "" || uri.UserInfo.Contains(':'))
            throw new ArgumentException($"Use a single HTTPS origin for {Path.GetFileName(root)}.");

        var parts = uri.AbsolutePath.Trim('/').Split('/');
        var host = uri.Host;
        var (provider, repo) = host switch
        {
            "github.com" when parts.Length == 2 =>
                ("github", $"{parts[0]}/{Regex.Replace(parts[1], @"\.git\z", "")}"),
            "dev.azure.com" when parts is [var org, var project, "_git", var name] =>
                ("azure_devops", $"{org}/{project}/{name}"),
            _ when host.Count(c => c == '.') == 2 && host.EndsWith(".visualstudio.com", StringComparison.Ordinal) &&
                parts is ["DefaultCollection", var project, "_git", var name] =>
                ("azure_devops", $"{host.Split('.')[0]}/{project}/{name}"),
            _ => throw new ArgumentException($"Unexpected Git provider or origin for {Path.GetFileName(root)}.")
        };
        if (!ExecutionPolicy.ValidRepository(provider, repo))
            throw new ArgumentException($"Unsupported repository identifier for {Path.GetFileName(root)}.");
        return (provider, repo);
    }

    internal static async Task<string?> DefaultBranchAsync(string root, RunCommand command, CancellationToken ct)
    {
        const string prefix = "refs/remotes/origin/";
        var result = await command(root, "git", ["-C", root, "symbolic-ref", "--quiet", prefix + "HEAD"], ct);
        if (result.ExitCode != 0 || !result.Output.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var branch = result.Output[prefix.Length..];
        if (!AgentTeam.Core.Models.RunnerActions.ValidBranch(branch)) return null;
        var exists = await command(root, "git", ["-C", root, "show-ref", "--verify", "--quiet", result.Output], ct);
        return exists.ExitCode == 0 ? branch : null;
    }

    internal async Task VerifyOriginAsync(CancellationToken ct)
    {
        if (alias != null && await ReadOriginAsync(root, ct, run) != (policy.Provider, policy.Repository))
            throw new ActionDeniedException("Checkout origin changed. Review the repository before retrying.");
    }

    internal static async Task<string> RunGitAsync(string root, RunCommand run, string[] args, CancellationToken ct,
        string? index = null, IsolatedCheckout? isolated = null)
    {
        var metadata = Path.Combine(root, ".git");
        if (!Directory.Exists(metadata) || File.GetAttributes(metadata).HasFlag(FileAttributes.ReparsePoint))
            throw new ActionDeniedException("Use a dedicated Git clone, not a subdirectory, link or linked worktree.");
        isolated?.Validate();
        var path = isolated?.Path ?? root;
        string[] longPaths = isolated != null || args[0] == "worktree" ? ["-c", "core.longpaths=true"] : [];
        var result = await run(path, "git",
            ["-C", path, "-c", "core.hooksPath=NUL", "-c", "core.fsmonitor=false", .. longPaths,
                "--no-optional-locks", "--literal-pathspecs", "--no-pager", .. args], ct, new(GitIndex: index));
        if (result.ExitCode != 0) throw new InvalidOperationException($"Git {args[0]} failed. Check the local repository and identity.");
        return result.Output;
    }

    private Task<string> GitAsync(string[] args, CancellationToken ct, string? index = null) =>
        RunGitAsync(root, run, args, ct, index, isolated);

    private async Task<string> GitHubAsync(string[] args, CancellationToken ct)
    {
        var result = await run(root, "gh", ["api", "--hostname", "github.com", .. args], ct);
        if (result.ExitCode != 0) throw new InvalidOperationException("GitHub request failed. Check permissions and remote state before retrying.");
        return result.Output;
    }

    internal static string Sha(string value) => Regex.IsMatch(value, @"\A[a-f0-9]{40}\z")
        ? value : throw new InvalidOperationException("Expected an immutable Git commit or tree.");

    internal async Task<string> CheckoutContextAsync(CancellationToken ct)
    {
        if (isolated != null)
            return $"Provider: {policy.Provider}. Source branch: {isolated.Branch}. PR base: {policy.BaseBranch}. " +
                $"Isolated checkout of committed HEAD {isolated.Parent}; local changes are not included.";
        var branch = await GitAsync(["branch", "--show-current"], ct);
        var clean = await GitAsync(["status", "--porcelain"], ct) == "";
        return $"Provider: {policy.Provider}. Current branch: {(branch == "" ? "detached" : branch)}. " +
            $"PR base: {policy.BaseBranch}. Initial working tree: {(clean ? "clean" : "dirty")}.";
    }

    public async Task RequireCleanRootAsync(CancellationToken ct)
    {
        await VerifyOriginAsync(ct);
        if (alias != null && !File.Exists(Path.Combine(root, ".git", "index")))
            throw new ActionDeniedException($"Missing Git index for {alias}. Review the checkout before editing.");
        if (await GitAsync(["rev-parse", "--show-prefix"], ct) != "" ||
            await GitAsync(["status", "--porcelain"], ct) != "")
            throw new ActionDeniedException("Commit-enabled tasks require a clean repository root before editing.");
    }

    private async Task<string> ReviewCommitAsync(string parent, IReadOnlyCollection<string> edits, CancellationToken ct)
    {
        // Inspect the final working files without staging anything. Never pair a generated path
        // with an edited path as a rename: the commit index starts from the parent, not status.
        var tracked = await GitAsync(["diff", "--no-ext-diff", "--no-textconv", "--no-color", "--no-renames",
            "--numstat", "-z", parent], ct);
        var untracked = await GitAsync(["ls-files", "--others", "--exclude-standard", "-z"], ct);
        if (tracked.Length == 0 && untracked.Length == 0) return "";

        // Keep both sections within the broker's feedback limit, without splitting path names.
        static string ListChanges(IEnumerable<string> changes, int limit)
        {
            var text = string.Join('\n', changes);
            if (text.Length == 0) return "(none)";
            if (text.Length <= limit) return text;
            var end = text.LastIndexOf('\n', limit);
            return text[..Math.Max(0, end)] + "\n(more paths omitted)";
        }

        var eligible = edits.Select(file => file.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (tracked.Length >= ActionProcess.MaxOutputLength || untracked.Length >= ActionProcess.MaxOutputLength)
            return $"Git listing truncated. Only these fs_write paths are eligible for commit:\n{ListChanges(eligible, 3000)}\n" +
                "Review the exact tree at approval. Other paths are excluded.";
        var proposed = new List<string>();
        var excluded = new List<string>();
        foreach (var row in tracked.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var path = row[(row.LastIndexOf('\t') + 1)..];
            (eligible.Contains(path) ? proposed : excluded).Add(row);
        }
        foreach (var path in untracked.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            (eligible.Contains(path) ? proposed : excluded).Add($"new\t{path}");

        return $"Proposed commit (fs_write paths only; added/deleted lines or new file):\n{ListChanges(proposed, 2400)}\n" +
            $"Excluded working changes (including build outputs):\n{ListChanges(excluded, 1300)}";
    }

    private async Task<string> CommitAsync(IReadOnlyCollection<string> edits, CancellationToken ct)
    {
        if (_commit != null || edits.Count == 0) throw new InvalidOperationException("Commit requires unpublished edits from this run.");
        await VerifyOriginAsync(ct);
        var parent = isolated?.Parent ?? Sha(await GitAsync(["rev-parse", "--verify", "HEAD"], ct));
        if (isolated != null && await GitAsync(["rev-parse", "--verify", "HEAD"], ct) != parent)
            throw new ActionDeniedException("The isolated checkout changed commits during execution.");
        var index = Path.Combine(Path.GetTempPath(), $"agentteam-{Guid.NewGuid():N}.index");
        string tree;
        try
        {
            await GitAsync(["read-tree", parent], ct, index);
            foreach (var file in edits)
            {
                var path = WorkspaceFiles.Resolve(isolated?.Path ?? root, file);
                if (Directory.Exists(path))
                    throw new ActionDeniedException("An edited file became a directory. Refusing to stage its contents.");
                await GitAsync(["add", "--", file], ct, index);
            }
            tree = Sha(await GitAsync(["write-tree"], ct, index));
        }
        finally { File.Delete(index); }
        if (tree == await GitAsync(["rev-parse", $"{parent}^{{tree}}"], ct))
            throw new InvalidOperationException("No file changes to commit.");
        await approve("git_commit", $"Create {_branch} from {parent}, tree {tree}, {edits.Count} edited file(s). Review locally: git diff {parent} {tree}", ct);
        var commit = Sha(await GitAsync(["commit-tree", tree, "-p", parent, "-m", $"Agent Team run {runId}",
            "-m", "Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"], ct));
        await GitAsync(["update-ref", $"refs/heads/{_branch}", commit, new string('0', 40)], ct);
        _commit = commit;
        return $"Created local branch {_branch} at {commit}. Original branch and index unchanged.";
    }

    internal async Task<(string Changes, string? Warning)> DescribePullRequestAsync(CancellationToken ct)
    {
        if (_commit == null || isolated == null) throw new InvalidOperationException("No isolated commit for review.");
        Task<string> Stat(string from) => GitAsync(["diff", "--no-ext-diff", "--no-textconv", "--no-color",
            "--stat=100,70,12", from, _commit], ct);
        var changes = await Stat(isolated.Parent);
        var reference = $"refs/remotes/origin/{policy.BaseBranch}";
        var target = await GitAsync(["for-each-ref", "--format=%(refname) %(objectname)", reference], ct);
        if (!target.StartsWith(reference + " ", StringComparison.Ordinal)) return (changes, null);
        var sha = Sha(target[(reference.Length + 1)..]);
        if (sha == isolated.Parent) return (changes, null);

        var warning = $"The commit starts from `{isolated.Parent[..8]}`, not the locally recorded " +
            $"`origin/{policy.BaseBranch}` (`{sha[..8]}`). Review the full PR diff for additional changes.";
        return ($"{changes}\n{warning}\nComparison with the cached target:\n{await Stat(sha)}", warning);
    }

    public async Task<string> ExecuteAsync(string action, IReadOnlyCollection<string> edits, CancellationToken ct,
        PullRequestDraft? pullRequest = null)
    {
        if (policy.Git?.Contains(action) != true) throw new ArgumentException("Git action not configured.");
        var repo = policy.Repository;
        var api = $"repos/{repo}";
        var reference = $"refs/heads/{_branch}";
        var ado = policy.Provider == "azure_devops";
        var parts = repo?.Split('/');
        var targetRepo = ado ? $"dev.azure.com/{parts![0]}/{parts[1]}/_git/{parts[2]}" : $"github.com/{repo}";
        var url = ado ? $"https://{targetRepo}" : $"https://{targetRepo}.git";
        switch (action)
        {
            case "git_read" when isolated != null && _commit == null && policy.Git.Contains("git_commit"):
                return await ReviewCommitAsync(isolated.Parent, edits, ct);
            case "git_read":
                return await GitAsync(["status", "--short"], ct) + "\n" +
                    await GitAsync(["diff", "--no-ext-diff", "--no-textconv", "--stat", "HEAD"], ct);
            case "git_commit":
                return await CommitAsync(edits, ct);
            case "git_push" when _commit != null && !_pushed:
                await approve(action, $"Publish {_commit} as new branch {_branch} to {targetRepo}.", ct);
                await VerifyOriginAsync(ct);
                // An empty lease expectation requires that the destination branch does not exist.
                await GitAsync(["push", "--no-follow-tags", $"--force-with-lease={reference}:",
                    url, $"{_commit}:{reference}"], ct);
                _pushed = true;
                return $"Published {_branch} at {_commit}.";
            case "create_pr" when _pushed && !_opened:
                if (pullRequest == null) throw new ActionDeniedException("Provide a title and description for the PR.");
                await approve(action, $"Open PR on {targetRepo}: {_branch} ({_commit}) into {policy.BaseBranch}.\n" +
                    $"Title: {pullRequest.Title}\n\n{pullRequest.Description}", ct);
                await VerifyOriginAsync(ct);
                if (policy.DiscoveredBase && await DefaultBranchAsync(root, run, ct) != policy.BaseBranch)
                    throw new ActionDeniedException("Default branch changed. Review the checkout before opening a PR.");
                if (ado)
                {
                    if (await GitAsync(["ls-remote", "--refs", url, reference], ct) != $"{_commit}\t{reference}")
                        throw new ActionDeniedException("Published branch changed after approval.");
                    var created = await run(root, "az", ["repos", "pr", "create", "--detect", "false",
                        "--organization", $"https://dev.azure.com/{parts![0]}", "--project", parts[1],
                        "--repository", parts[2], "--source-branch", _branch, "--target-branch", policy.BaseBranch,
                        "--title", pullRequest.Title, "--description", pullRequest.Description,
                        "--query", "pullRequestId", "-o", "tsv"], ct);
                    if (created.ExitCode != 0 || !int.TryParse(created.Output, out var prId) || prId <= 0)
                        throw new InvalidOperationException("Unknown PR outcome. Check Azure DevOps before retrying.");
                    _opened = true;
                    return $"Created {url}/pullrequest/{prId}";
                }
                if (await GitHubAsync([$"{api}/git/ref/heads/{_branch}", "--jq", ".object.sha"], ct) != _commit)
                    throw new InvalidOperationException("Published branch changed after approval.");
                var number = await GitHubAsync([$"{api}/pulls", "-X", "POST", "-f", $"title={pullRequest.Title}",
                    "-f", $"body={pullRequest.Description}", "-f", $"head={_branch}", "-f", $"base={policy.BaseBranch}",
                    "--jq", ".number"], ct);
                if (!int.TryParse(number, out var pr) || pr <= 0) throw new InvalidOperationException("Unknown PR outcome. Check GitHub.");
                _opened = true;
                return $"Created https://github.com/{repo}/pull/{pr}";
            case "deploy" when !_deployed:
                var branch = $"{api}/git/ref/heads/{policy.BaseBranch}";
                var target = Sha(await GitHubAsync([branch, "--jq", ".object.sha"], ct));
                await approve(action, $"Request GitHub deployment of github.com/{repo} {policy.BaseBranch} at {target} to {policy.DeploymentEnvironment}. Not the local working tree.", ct);
                if (await GitHubAsync([branch, "--jq", ".object.sha"], ct) != target)
                    throw new InvalidOperationException("Deployment branch changed after approval.");
                var id = await GitHubAsync([$"{api}/deployments", "-X", "POST", "-f", $"ref={target}",
                    "-f", $"environment={policy.DeploymentEnvironment}", "-F", "auto_merge=false", "--jq", ".id"], ct);
                if (!long.TryParse(id, out var deployment) || deployment <= 0)
                    throw new InvalidOperationException("Unknown deployment outcome. Check GitHub.");
                _deployed = true;
                await milestone($"GitHub deployment {deployment} requested for {target}. Stopping the runner does not cancel the remote release.", ct);
                while (true)
                {
                    var status = await GitHubAsync([$"{api}/deployments/{deployment}/statuses", "--jq", ".[0].state // \"pending\""], ct);
                    switch (status)
                    {
                        case "success": return $"GitHub deployment {deployment} succeeded for {target}.";
                        case "queued" or "pending" or "in_progress":
                            await Task.Delay(TimeSpan.FromSeconds(10), ct);
                            break;
                        default: throw new ActionDeniedException($"GitHub deployment {deployment} did not succeed. Check its status before retrying.");
                    }
                }
            default:
                throw new InvalidOperationException("Use git_commit, git_push and create_pr once each in order. Deploy only once.");
        }
    }
}
