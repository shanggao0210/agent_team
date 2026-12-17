using System.Text;
using AgentTeam.Core.Contracts;
using Microsoft.Extensions.Options;

namespace AgentTeam.Infrastructure.Local.Storage;

/// <summary>
/// Local filesystem implementation of IArtifactStorage.
/// Stores artifacts under {DataDirectory}/artifacts/{runId}/{artifactId}_{safeFileName}.
/// </summary>
public sealed class LocalFileArtifactStorage : IArtifactStorage
{
    private readonly string _rootDir;

    public string ProviderName => $"Local Filesystem ({_rootDir})";

    public LocalFileArtifactStorage(IOptions<LocalResourceOptions> options)
    {
        _rootDir = options.Value.GetArtifactsDirectory();
        Directory.CreateDirectory(_rootDir);
    }

    public async Task<StoredArtifactInfo> PutTextAsync(
        string runId,
        string artifactId,
        string fileName,
        string mimeType,
        string content,
        CancellationToken ct = default)
    {
        var safeRunId = SanitizeSegment(runId);
        var safeArtifactId = SanitizeSegment(artifactId);
        var safeFileName = SanitizeSegment(fileName);

        var storageKey = $"{safeRunId}/{safeArtifactId}_{safeFileName}";
        var fullPath = ResolveAndValidatePath(storageKey);

        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var bytes = Encoding.UTF8.GetBytes(content);
        await File.WriteAllBytesAsync(fullPath, bytes, ct);

        return new StoredArtifactInfo(storageKey, bytes.LongLength, mimeType);
    }

    public async Task<string?> GetTextAsync(string storageKey, CancellationToken ct = default)
    {
        var bytes = await GetBytesAsync(storageKey, ct);
        return bytes is null ? null : Encoding.UTF8.GetString(bytes);
    }

    public async Task<byte[]?> GetBytesAsync(string storageKey, CancellationToken ct = default)
    {
        var fullPath = ResolveAndValidatePath(storageKey);
        if (!File.Exists(fullPath)) return null;
        return await File.ReadAllBytesAsync(fullPath, ct);
    }

    public Task DeleteRunArtifactsAsync(string runId, CancellationToken ct = default)
    {
        var safeRunId = SanitizeSegment(runId);
        var runDir = ResolveAndValidatePath(safeRunId);
        if (Directory.Exists(runDir))
        {
            Directory.Delete(runDir, recursive: true);
        }
        return Task.CompletedTask;
    }

    private string ResolveAndValidatePath(string relativeKey)
    {
        var normalizedRoot = Path.GetFullPath(_rootDir);
        var combined = Path.GetFullPath(Path.Combine(normalizedRoot, relativeKey.Replace('/', Path.DirectorySeparatorChar)));

        if (!combined.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Invalid artifact storage path outside artifact root.");
        }

        return combined;
    }

    private static string SanitizeSegment(string input)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(input.Trim().Select(c => invalid.Contains(c) || c is '/' or '\\' ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "artifact" : cleaned;
    }
}
