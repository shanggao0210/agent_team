using System.Text;
using System.Text.RegularExpressions;

namespace AgentTeam.Runner;

internal sealed record TextEdit(string Path, string OldText, string NewText);

internal sealed class TemporaryDirectoryCleanup
{
    private int _remainingDeleteDelayMs = 15_000;

    internal async Task DeleteAsync(string root, string path, bool recursive = false)
    {
        const int sharingViolation = unchecked((int)0x80070020);
        const int lockViolation = unchecked((int)0x80070021);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint) ||
                    File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new ActionDeniedException("Refusing to remove a linked temporary directory.");
                Directory.Delete(path, recursive);
                return;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Windows may hold a working directory open after Git or Copilot has exited.
                if (attempt >= 6 && ex.HResult is not (sharingViolation or lockViolation)) throw;
                var delay = Math.Min(_remainingDeleteDelayMs, attempt < 6 ? 50 << attempt : 500);
                if (delay == 0) throw;
                _remainingDeleteDelayMs -= delay;
                await Task.Delay(delay);
            }
        }
    }
}

internal static class WorkspaceFiles
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
        { "bin", "obj", "node_modules", "dist", "vendor", "target", "out", "packages", "publish" };

    internal static bool Within(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar);
    }

    internal static string RepositoryRoot(string workspace, string alias)
    {
        if (!AgentTeam.Core.Models.RunnerActions.ValidAlias(alias))
            throw new ArgumentException("Select a registered repository folder.");
        var root = Resolve(workspace, alias);
        var metadata = new DirectoryInfo(Path.Combine(root, ".git"));
        if (!metadata.Exists || metadata.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new ArgumentException($"Expected an independent Git checkout for {alias}, not a link or worktree.");
        return root;
    }

    internal static void CheckRoot(string workspace, string runnerData, string? profile)
    {
        var dir = new DirectoryInfo(workspace);
        if (!dir.Exists || dir.Parent == null || dir.FullName.StartsWith(@"\\") ||
            Within(workspace, AppContext.BaseDirectory) || Within(workspace, runnerData) || Within(runnerData, workspace) ||
            profile != null && Within(workspace, profile))
            throw new ArgumentException("Use a dedicated local workspace separate from the runner, registration and profile.");
        for (; dir != null; dir = dir.Parent)
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new ArgumentException("Workspace paths cannot contain links.");
    }

    internal static bool AllowedName(string name) =>
        name.Length is > 0 and <= 255 && !name.StartsWith('.') && !name.EndsWith('.') && !name.EndsWith(' ') &&
        !name.Contains('~') && !name.Contains(':') && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        !Regex.IsMatch(name, @"\A(?:CON|PRN|AUX|NUL|COM[0-9\u00b9\u00b2\u00b3]|LPT[0-9\u00b9\u00b2\u00b3]) *(?:\.|\z)", RegexOptions.IgnoreCase) &&
        !Excluded.Contains(name);

    internal static string Resolve(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Length > 512)
            throw new ArgumentException("Expected a workspace-relative path.");
        var path = root;
        foreach (var part in relative.Split(['/', '\\']))
        {
            if (!AllowedName(part)) throw new ArgumentException("Protected or invalid workspace path.");
            path = Path.Combine(path, part);
            if (!Within(root, path) || new FileInfo(path).LinkTarget != null ||
                (Path.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)))
                throw new ArgumentException("Workspace edits cannot follow links.");
        }
        return path;
    }

    internal static async Task<string> ReadAsync(string root, string relative, int offset, CancellationToken ct)
    {
        if (offset < 0 || offset > 2 * 1024 * 1024) throw new ArgumentException("Invalid read offset.");
        var path = relative == "." ? root : Resolve(root, relative);
        if (Directory.Exists(path))
        {
            var entries = new DirectoryInfo(path).EnumerateFileSystemInfos()
                .Where(f => AllowedName(f.Name) && !f.Attributes.HasFlag(FileAttributes.ReparsePoint))
                .Select(f => f.Name + (f is DirectoryInfo ? "/" : "")).Order(StringComparer.Ordinal)
                .Skip(offset).Take(101).ToArray();
            return string.Join('\n', entries.Take(100)) + (entries.Length > 100 ? $"\nNext offset: {offset + 100}" : "");
        }
        if (!File.Exists(path)) return "No file at this path.";
        if (new FileInfo(path).Length > 2 * 1024 * 1024) throw new ArgumentException("Read a file up to 2 MiB.");
        var text = Utf8.GetString(await File.ReadAllBytesAsync(path, ct));
        if (text.Contains('\0') || offset > text.Length) throw new ArgumentException("Invalid text file or offset.");
        var end = Math.Min(text.Length, offset + 16000);
        if (end < text.Length && char.IsHighSurrogate(text[end - 1])) end--;
        return text[offset..end] + (end < text.Length ? $"\nNext offset: {end}" : "");
    }

    internal static async Task<string> EditAsync(string root, TextEdit edit, CancellationToken ct)
    {
        var path = Resolve(root, edit.Path);
        if (edit.OldText == null || string.IsNullOrEmpty(edit.NewText) || edit.NewText.Contains('\0') ||
            edit.NewText.Length > 131072 || Directory.Exists(path))
            throw new ArgumentException("Only nonempty UTF-8 text edits are supported.");
        var create = edit.OldText.Length == 0;
        string? original = null;
        var result = edit.NewText;
        if (!create)
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 2 * 1024 * 1024)
                throw new ArgumentException("Edit an existing text file up to 2 MiB.");
            original = Utf8.GetString(await File.ReadAllBytesAsync(path, ct));
            var start = original.IndexOf(edit.OldText, StringComparison.Ordinal);
            if (original.Contains('\0') || start < 0 || original.LastIndexOf(edit.OldText, StringComparison.Ordinal) != start)
                throw new ArgumentException("Old text must match exactly once.");
            result = original[..start] + edit.NewText + original[(start + edit.OldText.Length)..];
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = Path.Combine(Path.GetDirectoryName(path)!, $".agentteam-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temp, Utf8.GetBytes(result), ct);
            Resolve(root, edit.Path);
            if (!create && Utf8.GetString(await File.ReadAllBytesAsync(path, ct)) != original)
                throw new IOException("File changed during edit.");
            ct.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: !create);
        }
        finally { File.Delete(temp); }
        return Path.GetRelativePath(root, path);
    }
}
