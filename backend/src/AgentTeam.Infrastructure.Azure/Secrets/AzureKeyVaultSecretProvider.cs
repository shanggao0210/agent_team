using System.Text.RegularExpressions;
using AgentTeam.Core.Contracts;
using Azure;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;
using Microsoft.Extensions.Options;

namespace AgentTeam.Infrastructure.Azure.Secrets;

/// <summary>
/// Azure Key Vault implementation of ISecretProvider authenticated via DefaultAzureCredential.
/// </summary>
public sealed partial class AzureKeyVaultSecretProvider : ISecretProvider
{
    private readonly AzureKeyVaultOptions _options;
    private readonly Lazy<SecretClient> _client;

    public string ProviderName => "Azure Key Vault";

    public AzureKeyVaultSecretProvider(IOptions<AzureResourceOptions> options)
    {
        _options = options.Value.KeyVault;
        _client = new Lazy<SecretClient>(() =>
        {
            if (string.IsNullOrWhiteSpace(_options.VaultUri))
            {
                throw new InvalidOperationException(
                    "Configure AzureResources:KeyVault:VaultUri when using the Azure Key Vault secret provider.");
            }
            return new SecretClient(new Uri(_options.VaultUri), new DefaultAzureCredential());
        });
    }

    public async Task<string?> GetSecretAsync(string key, CancellationToken ct = default)
    {
        try
        {
            var resp = await _client.Value.GetSecretAsync(NormalizeName(key), cancellationToken: ct);
            return resp.Value.Value;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    public async Task SetSecretAsync(string key, string value, CancellationToken ct = default)
    {
        await _client.Value.SetSecretAsync(NormalizeName(key), value, ct);
    }

    public async Task DeleteSecretAsync(string key, CancellationToken ct = default)
    {
        try
        {
            await _client.Value.StartDeleteSecretAsync(NormalizeName(key), ct);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            // Already absent
        }
    }

    private static string NormalizeName(string key)
        => NonKeyVaultChars().Replace(key.Trim(), "-").Trim('-');

    [GeneratedRegex("[^a-zA-Z0-9-]+")]
    private static partial Regex NonKeyVaultChars();
}
