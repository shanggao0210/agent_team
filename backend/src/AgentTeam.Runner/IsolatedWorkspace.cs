namespace AgentTeam.Runner;

internal sealed record IsolatedCheckout(string Path, string Parent, string Branch, string GitFile)
{
    internal void Validate()
    {
        var file = new FileInfo(System.IO.Path.Combine(Path, ".git"));
        if (file.Directory!.Parent!.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            file.Directory.Attributes.HasFlag(FileAttributes.ReparsePoint) || !file.Exists ||
            file.Length > 4096 || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || File.ReadAllText(file.FullName) != GitFile)
            throw new ActionDeniedException("The runner's isolated checkout was moved or replaced.");
    }
}

internal sealed class IsolatedWorkspace : IAsyncDisposable
{
    private readonly Dictionary<string, IsolatedCheckout> _checkouts = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Source, string Path)> _created = [];
    // Share the delay budget across checkouts and their parent, not per repository.
    private int _remainingDeleteDelayMs = 15_000;
    internal string Root { get; }
    internal RunCommand Run { get; }

    internal IsolatedWorkspace(string workspace, string runnerData)
    {
        var temp = Path.GetTempPath();
        if (WorkspaceFiles.Within(workspace, temp) || WorkspaceFiles.Within(runnerData, temp))
            throw new ActionDeniedException("Use a local TEMP directory outside the registered workspace and runner data.");
        Root = Directory.CreateTempSubdirectory("at-").FullName;
        try { WorkspaceFiles.CheckRoot(Root, runnerData, null); }
        catch (ArgumentException) { Directory.Delete(Root); throw; }
        Run = ActionProcess.ForWorkspace(workspace, Root);
    }

    internal async Task<IsolatedCheckout> PrepareAsync(string source, string? alias, CancellationToken ct)
    {
        if (_checkouts.TryGetValue(source, out var existing))
        {
            existing.Validate();
            return existing;
        }
        var path = WorkspaceFiles.Resolve(Root, alias ?? "repo");
        if (Path.Exists(path)) throw new ActionDeniedException("The temporary checkout path is already in use.");
        Task<string> Git(string[] args) => GitActions.RunGitAsync(source, Run, args, ct);
        var parent = GitActions.Sha(await Git(["rev-parse", "--verify", "HEAD"]));
        var branch = await Git(["branch", "--show-current"]);
        ct.ThrowIfCancellationRequested();
        // Don't interrupt Git while it holds the new worktree's initialization lock.
        // Populate files separately so a cancelled checkout can still be removed.
        using var registration = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _created.Add((source, path));
        await GitActions.RunGitAsync(source, Run, ["worktree", "add", "--quiet", "--detach", "--no-checkout", path, parent],
            registration.Token);
        var gitFile = Path.Combine(path, ".git");
        var checkout = new IsolatedCheckout(path, parent, branch == "" ? "detached" : branch,
            await File.ReadAllTextAsync(gitFile, registration.Token));
        _checkouts.Add(source, checkout);
        var top = await GitActions.RunGitAsync(source, Run, ["rev-parse", "--show-toplevel"], ct, isolated: checkout);
        if (!string.Equals(Path.GetFullPath(top), path, StringComparison.OrdinalIgnoreCase))
            throw new ActionDeniedException("Git did not select the runner's temporary checkout.");
        await GitActions.RunGitAsync(source, Run, ["read-tree", "-m", "-u", "--no-sparse-checkout", parent], ct,
            isolated: checkout);
        return checkout;
    }

    internal static Task CopyDependenciesAsync(string source, string path, CancellationToken ct) => Task.Run(() =>
    {
        foreach (var manifest in WorkspaceDiscovery.Manifests(path, ct))
        {
            if (!Path.GetFileName(manifest).Equals("package.json", StringComparison.OrdinalIgnoreCase)) continue;
            var directory = Path.GetDirectoryName(manifest);
            var original = string.IsNullOrEmpty(directory) ? source : WorkspaceFiles.Resolve(source, directory);
            var modules = new DirectoryInfo(Path.Combine(original, "node_modules"));
            if (!modules.Exists) continue;
            var destination = Path.Combine(path, directory ?? "", "node_modules");
            if (Path.Exists(destination))
                throw new ActionDeniedException("Cannot overlay installed dependencies on committed node_modules.");
            CopyDirectory(modules, destination, ct);
        }
    }, ct);

    private static void CopyDirectory(DirectoryInfo directory, string destination, CancellationToken ct)
    {
        if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new ActionDeniedException("Cannot copy linked npm dependencies into an isolated checkout.");
        Directory.CreateDirectory(destination);
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            ct.ThrowIfCancellationRequested();
            var target = Path.Combine(destination, entry.Name);
            if (entry is DirectoryInfo child) CopyDirectory(child, target, ct);
            else if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new ActionDeniedException("Cannot copy linked npm dependencies into an isolated checkout.");
            else File.Copy(entry.FullName, target);
        }
    }

    private async Task RemoveCheckoutAsync(string source, string path, CancellationToken ct)
    {
        _checkouts.TryGetValue(source, out var checkout);
        checkout?.Validate();
        if (!Directory.Exists(path)) return;
        try
        {
            await GitActions.RunGitAsync(source, Run, ["worktree", "remove", "--force", path], ct);
        }
        catch (InvalidOperationException ex) when (ex is not ActionDeniedException && checkout != null && Directory.Exists(path))
        {
            // Git for Windows can unregister the checkout but fail to remove its busy, empty directory.
            // Require the original clone as the first record so a truncated list cannot prove removal.
            var list = await GitActions.RunGitAsync(source, Run, ["worktree", "list", "--porcelain", "-z"], ct);
            if (!list.StartsWith($"worktree {source.Replace('\\', '/')}\0", StringComparison.OrdinalIgnoreCase) ||
                list.Split('\0').Contains($"worktree {path.Replace('\\', '/')}", StringComparer.OrdinalIgnoreCase))
                throw;
            Console.WriteLine($"Git unregistered {path}. Retrying empty directory cleanup.");
        }
        if (Directory.Exists(path)) await DeleteEmptyDirectoryAsync(path);
    }

    private async Task DeleteEmptyDirectoryAsync(string path)
    {
        const int sharingViolation = unchecked((int)0x80070020);
        const int lockViolation = unchecked((int)0x80070021);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (File.GetAttributes(Root).HasFlag(FileAttributes.ReparsePoint) ||
                    File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new ActionDeniedException("Refusing to remove a linked temporary directory.");
                Directory.Delete(path, recursive: false);
                return;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Windows can hold a directory open well after Git has removed the last file.
                if (attempt >= 6 && ex.HResult is not (sharingViolation or lockViolation)) throw;
                var delay = Math.Min(_remainingDeleteDelayMs, attempt < 6 ? 50 << attempt : 500);
                if (delay == 0) throw;
                _remainingDeleteDelayMs -= delay;
                await Task.Delay(delay);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        var failed = false;
        foreach (var (source, path) in _created)
        {
            try
            {
                // Cleanup must still run after the execution deadline or cancellation.
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                await RemoveCheckoutAsync(source, path, timeout.Token);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or
                System.ComponentModel.Win32Exception or OperationCanceledException)
            {
                failed = true;
                Console.Error.WriteLine($"Could not remove isolated checkout {path} (0x{ex.HResult:X8}): {ex.Message}");
            }
        }
        if (failed) throw new ActionDeniedException("Could not remove an isolated checkout. Check the runner console.");
        await DeleteEmptyDirectoryAsync(Root);
    }
}
