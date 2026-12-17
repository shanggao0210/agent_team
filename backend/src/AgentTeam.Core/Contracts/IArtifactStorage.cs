namespace AgentTeam.Core.Contracts;

public sealed record StoredArtifactInfo(
    string StorageKey,
    long SizeBytes,
    string MimeType
);

/// <summary>
/// Artifact/blob storage abstraction implemented by Local Filesystem and Azure Blob Storage.
/// </summary>
public interface IArtifactStorage
{
    string ProviderName { get; }

    Task<StoredArtifactInfo> PutTextAsync(
        string runId,
        string artifactId,
        string fileName,
        string mimeType,
        string content,
        CancellationToken ct = default);

    Task<string?> GetTextAsync(string storageKey, CancellationToken ct = default);

    Task<byte[]?> GetBytesAsync(string storageKey, CancellationToken ct = default);

    Task DeleteRunArtifactsAsync(string runId, CancellationToken ct = default);
}
