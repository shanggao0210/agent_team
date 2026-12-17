namespace AgentTeam.Core.Contracts;

/// <summary>
/// Secret storage abstraction implemented by Local Secret Store and Azure Key Vault.
/// Secrets are resolved server-side / inside trusted boundaries and never returned to the browser.
/// </summary>
public interface ISecretProvider
{
    string ProviderName { get; }

    Task<string?> GetSecretAsync(string key, CancellationToken ct = default);
    Task SetSecretAsync(string key, string value, CancellationToken ct = default);
    Task DeleteSecretAsync(string key, CancellationToken ct = default);
}
