using System.Text.Json;
using AgentTeam.Core.Contracts;
using Microsoft.Extensions.Options;

namespace AgentTeam.Infrastructure.Local.Secrets;

/// <summary>
/// Local secret provider reading environment variables first, falling back to a local JSON file under DataDirectory.
/// Never exposed to browser responses.
/// </summary>
public sealed class LocalFileSecretProvider : ISecretProvider
{
    private readonly string _secretsFilePath;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public string ProviderName => "Local Secret Store (Env + Local File)";

    public LocalFileSecretProvider(IOptions<LocalResourceOptions> options)
    {
        var opts = options.Value;
        Directory.CreateDirectory(opts.GetResolvedDataDirectory());
        _secretsFilePath = opts.GetSecretsPath();
    }

    public async Task<string?> GetSecretAsync(string key, CancellationToken ct = default)
    {
        var envValue = Environment.GetEnvironmentVariable(key);
        if (!string.IsNullOrEmpty(envValue)) return envValue;

        await _lock.WaitAsync(ct);
        try
        {
            var dict = await ReadAllAsync(ct);
            return dict.TryGetValue(key, out var val) ? val : null;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SetSecretAsync(string key, string value, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var dict = await ReadAllAsync(ct);
            dict[key] = value;
            await WriteAllAsync(dict, ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task DeleteSecretAsync(string key, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var dict = await ReadAllAsync(ct);
            if (dict.Remove(key))
            {
                await WriteAllAsync(dict, ct);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<Dictionary<string, string>> ReadAllAsync(CancellationToken ct)
    {
        if (!File.Exists(_secretsFilePath)) return new(StringComparer.OrdinalIgnoreCase);
        var json = await File.ReadAllTextAsync(_secretsFilePath, ct);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new(StringComparer.OrdinalIgnoreCase);
    }

    private async Task WriteAllAsync(Dictionary<string, string> dict, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(dict, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(_secretsFilePath, json, ct);
    }
}
