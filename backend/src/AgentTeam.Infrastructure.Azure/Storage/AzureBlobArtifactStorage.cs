using System.Text;
using AgentTeam.Core.Contracts;
using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.Options;

namespace AgentTeam.Infrastructure.Azure.Storage;

/// <summary>
/// Azure Blob Storage implementation of IArtifactStorage.
/// Supports Managed Identity (ServiceUri + DefaultAzureCredential) or ConnectionString.
/// </summary>
public sealed class AzureBlobArtifactStorage : IArtifactStorage
{
    private readonly AzureBlobStorageOptions _options;
    private readonly Lazy<BlobContainerClient> _container;

    public string ProviderName => $"Azure Blob Storage ({_options.ContainerName})";

    public AzureBlobArtifactStorage(IOptions<AzureResourceOptions> options)
    {
        _options = options.Value.BlobStorage;
        _container = new Lazy<BlobContainerClient>(CreateContainerClient);
    }

    private BlobContainerClient CreateContainerClient()
    {
        BlobServiceClient serviceClient;
        if (!string.IsNullOrWhiteSpace(_options.ConnectionString))
        {
            serviceClient = new BlobServiceClient(_options.ConnectionString);
        }
        else if (!string.IsNullOrWhiteSpace(_options.ServiceUri))
        {
            serviceClient = new BlobServiceClient(new Uri(_options.ServiceUri), new DefaultAzureCredential());
        }
        else
        {
            throw new InvalidOperationException(
                "Configure AzureResources:BlobStorage:ServiceUri or ConnectionString when using Azure Blob Storage.");
        }

        return serviceClient.GetBlobContainerClient(_options.ContainerName);
    }

    public async Task<StoredArtifactInfo> PutTextAsync(
        string runId,
        string artifactId,
        string fileName,
        string mimeType,
        string content,
        CancellationToken ct = default)
    {
        var container = _container.Value;
        await container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: ct);

        var storageKey = $"{SanitizeSegment(runId)}/{SanitizeSegment(artifactId)}_{SanitizeSegment(fileName)}";
        var blob = container.GetBlobClient(storageKey);

        var bytes = Encoding.UTF8.GetBytes(content);
        using var stream = new MemoryStream(bytes);
        await blob.UploadAsync(
            stream,
            new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = mimeType }
            },
            ct);

        return new StoredArtifactInfo(storageKey, bytes.LongLength, mimeType);
    }

    public async Task<string?> GetTextAsync(string storageKey, CancellationToken ct = default)
    {
        var bytes = await GetBytesAsync(storageKey, ct);
        return bytes is null ? null : Encoding.UTF8.GetString(bytes);
    }

    public async Task<byte[]?> GetBytesAsync(string storageKey, CancellationToken ct = default)
    {
        var blob = _container.Value.GetBlobClient(storageKey);
        if (!await blob.ExistsAsync(ct)) return null;
        var download = await blob.DownloadContentAsync(ct);
        return download.Value.Content.ToArray();
    }

    public async Task DeleteRunArtifactsAsync(string runId, CancellationToken ct = default)
    {
        var prefix = $"{SanitizeSegment(runId)}/";
        var container = _container.Value;
        try
        {
            await foreach (var blob in container.GetBlobsAsync(BlobTraits.None, BlobStates.None, prefix, ct))
                await container.DeleteBlobIfExistsAsync(blob.Name, cancellationToken: ct);
        }
        catch (global::Azure.RequestFailedException ex) when (ex.ErrorCode == BlobErrorCode.ContainerNotFound)
        {
            // A workspace with no uploaded artifacts may not have a container yet.
            return;
        }
        catch (global::Azure.RequestFailedException ex)
        {
            throw new IOException($"Failed to remove blob artifacts for run {runId}.", ex);
        }
    }

    private static string SanitizeSegment(string input)
    {
        var cleaned = new string(input.Trim().Select(c => c is '/' or '\\' or '?' or '#' ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "artifact" : cleaned;
    }
}
