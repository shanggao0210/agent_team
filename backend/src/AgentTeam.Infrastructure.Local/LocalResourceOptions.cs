namespace AgentTeam.Infrastructure.Local;

public sealed class LocalResourceOptions
{
    public const string SectionName = "LocalResources";

    public string DataDirectory { get; set; } = "./data";
    public string SqliteFileName { get; set; } = "agent-team.db";
    public string ArtifactsSubdirectory { get; set; } = "artifacts";
    public string SecretsFileName { get; set; } = "secrets.json";

    public string GetResolvedDataDirectory()
        => Path.GetFullPath(DataDirectory);

    public string GetSqlitePath()
        => Path.Combine(GetResolvedDataDirectory(), SqliteFileName);

    public string GetArtifactsDirectory()
        => Path.Combine(GetResolvedDataDirectory(), ArtifactsSubdirectory);

    public string GetSecretsPath()
        => Path.Combine(GetResolvedDataDirectory(), SecretsFileName);
}
