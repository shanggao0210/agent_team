using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentTeam.Core.Models;
using AgentTeam.Infrastructure.Local.Runners;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AgentTeam.Runner;

// Only the owner-supplied local file can introduce an executable or classify a tool.
internal sealed class ManagedCatalog
{
    private sealed record Config(string[]? SkillRoots = null, Dictionary<string, Server>? Servers = null,
        int ScratchReportDays = 30);
    private sealed record Server(string? Organization = null, string? Command = null, string[]? Arguments = null,
        string[]? Read = null, string[]? Approve = null);
    private sealed record Endpoint(string Alias, string Command, string[] Arguments, bool Agency, string BinaryHash)
    {
        public Task<McpClient> ConnectAsync(CancellationToken ct)
        {
            if (HashFile(Command) != BinaryHash)
                throw new ActionDeniedException($"Executable changed for {Alias}. Review and restart the runner.");
            return McpClient.CreateAsync(new StdioClientTransport(new()
            {
                Name = Alias, Command = Command, Arguments = Arguments,
                WorkingDirectory = Path.GetDirectoryName(Command),
                ShutdownTimeout = TimeSpan.FromSeconds(3)
            }), cancellationToken: ct);
        }
    }

    private sealed record Operation(Endpoint Endpoint, string Name, string Access, string Definition);
    private readonly Dictionary<string, (string Path, string Text)> _skills = [];
    private readonly Dictionary<string, Operation> _operations = [];
    private readonly string? _configFile;
    private readonly string? _configHash;
    public int ScratchReportDays { get; } = 30;
    public string[] Grants => [.. _skills.Keys.Concat(_operations.Keys).Order(StringComparer.Ordinal)];

    public ManagedCatalog() { }
    private ManagedCatalog(string file, Config config)
    {
        _configFile = file;
        _configHash = HashFile(file);
        ScratchReportDays = config.ScratchReportDays;
    }

    private static string HashFile(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static string Digest(object value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private static string TrustedPath(string path, IEnumerable<string> workspaces)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\"))
            throw new ArgumentException("Use an absolute local path for managed capabilities.");
        path = Path.GetFullPath(path);
        if (workspaces.Any(root => WorkspaceFiles.Within(root, path)))
            throw new ArgumentException("Keep capabilities, skill files and executables outside registered workspaces.");
        for (string? part = path; part != null; part = Path.GetDirectoryName(part))
            if (File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint))
                throw new ArgumentException("Managed paths cannot contain links.");
        return path;
    }

    public static async Task<ManagedCatalog> LoadAsync(string file, IEnumerable<string> workspaces, bool preview, CancellationToken ct)
    {
        file = TrustedPath(file, workspaces);
        if (new FileInfo(file).Length > 65536) throw new ArgumentException("Capability file exceeds 64 KiB.");
        using var stream = File.OpenRead(file);
        var config = JsonSerializer.Deserialize<Config>(stream, ExecutionPolicy.Json);
        if (config == null || config.ScratchReportDays is < 1 or > 365 || config.Servers?.Count > 16)
            throw new ArgumentException("Use 1-365 scratch report days and at most 16 servers.");
        var result = new ManagedCatalog(file, config);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in config.SkillRoots ?? [])
        {
            foreach (var folder in Directory.EnumerateDirectories(TrustedPath(root, workspaces)))
            {
                ct.ThrowIfCancellationRequested();
                var path = Path.Combine(folder, "SKILL.md");
                if (!File.Exists(path)) continue;
                TrustedPath(path, workspaces);
                var name = Path.GetFileName(folder);
                if (!names.Add(name) || new FileInfo(path).Length > 65536)
                    throw new ArgumentException($"Duplicate skill or SKILL.md exceeds 64 KiB: {name}.");
                var text = File.ReadAllText(path, new UTF8Encoding(false, true));
                var grant = $"skill:{name}:{Digest(new { path, text })}";
                if (!RunnerActions.IsManaged(grant) || string.IsNullOrWhiteSpace(text))
                    throw new ArgumentException($"Invalid skill name or empty instructions: {name}.");
                result._skills.Add(grant, (path, text));
                if (preview) Console.WriteLine($"Skill: {name} (instructions only)");
            }
        }

        foreach (var (alias, server) in config.Servers ?? [])
        {
            if (!RunnerActions.ValidAlias(alias) || server == null)
                throw new ArgumentException("Use a valid server alias and configuration.");
            var command = server.Command;
            var arguments = server.Arguments ?? [];
            if (server.Organization is { } org)
            {
                if (!Regex.IsMatch(org, @"\A[a-zA-Z0-9][a-zA-Z0-9-]{0,49}\z") || command != null || server.Arguments != null)
                    throw new ArgumentException("Use only an organization for the built-in Agency ADO server.");
                command = LocalPcRuntimeAdapter.FindAgency();
                // Agency installs CurrentVersion as a junction. Pin the resolved installation, not its moving alias.
                if (command != null && Directory.ResolveLinkTarget(Path.GetDirectoryName(command)!, true) is { } install)
                    command = Path.Combine(install.FullName, "agency.exe");
                arguments = ["mcp", "ado", "--organization", org, "--no-aec", "--transport", "stdio"];
            }
            if (command == null || !command.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || arguments.Any(a => a == null))
                throw new ArgumentException($"Expected an installed local executable and fixed arguments for {alias}.");
            command = TrustedPath(command, workspaces);
            var endpoint = new Endpoint(alias, command, arguments, server.Organization != null, HashFile(command));
            var read = server.Read ?? [];
            var approve = server.Approve ?? [];
            var selected = read.Concat(approve).ToArray();
            if (selected.Distinct().Count() != selected.Length)
                throw new ArgumentException($"Duplicate or conflicting tool policies for {alias}.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(60));
            await using var client = await endpoint.ConnectAsync(deadline.Token);
            var tools = await client.ListToolsAsync(cancellationToken: deadline.Token);
            var available = tools.ToDictionary(t => t.ProtocolTool.Name, t => t.ProtocolTool);
            if (preview)
                foreach (var tool in available.Values)
                    Console.WriteLine($"{alias}/{tool.Name}: {(CanRead(endpoint, tool) ? "read eligible" : "approval only")} " +
                        $"({(read.Contains(tool.Name) ? "read" : approve.Contains(tool.Name) ? "approve" : "denied")})");
            foreach (var name in selected)
            {
                var access = read.Contains(name) ? "read" : "approve";
                if (name == null || !available.TryGetValue(name, out var tool) || access == "read" && !CanRead(endpoint, tool))
                    throw new ArgumentException($"Missing tool or unsafe read grant: {alias}/{name}. Review with inspect.");
                var op = Describe(endpoint, tool, access);
                var grant = $"mcp:{alias}:{name}:{access}:{Digest(op)}";
                if (!RunnerActions.IsManaged(grant)) throw new ArgumentException($"Unsupported tool name: {name}.");
                result._operations.Add(grant, op);
            }
        }
        if (result.Grants.Length > 128 || result.Grants.Sum(g => g.Length) > 20000)
            throw new ArgumentException("Managed inventory exceeds 128 grants or 20,000 characters. Narrow the capability file.");
        return result;
    }

    // Never infer read safety from a name prefix. Some Agency versions omit annotations on known ADO queries.
    private static bool CanRead(Endpoint endpoint, Tool tool) =>
        tool.Annotations?.DestructiveHint != true && (tool.Annotations?.ReadOnlyHint == true ||
            endpoint.Agency && tool.Annotations?.ReadOnlyHint == null && IsBoardQuery(tool.Name));

    internal static bool IsBoardQuery(string name) => name is
        "wit_get_work_item" or "wit_get_work_items_batch_by_ids" or "wit_get_work_items_for_query" or
        "wit_list_backlog_work_items" or "search_workitem";

    private static Operation Describe(Endpoint endpoint, Tool tool, string access) =>
        new(endpoint, tool.Name, access, JsonSerializer.Serialize(new { tool.Description, tool.InputSchema, tool.Annotations }));

    private void VerifyConfig()
    {
        if (_configFile != null && HashFile(_configFile) != _configHash)
            throw new ActionDeniedException("Local capability configuration changed. Review and restart the runner.");
    }

    public string Context(IEnumerable<string> grants)
    {
        VerifyConfig();
        var context = new StringBuilder();
        foreach (var grant in grants)
        {
            if (_skills.TryGetValue(grant, out var skill))
            {
                if (File.ReadAllText(skill.Path, new UTF8Encoding(false, true)) != skill.Text)
                    throw new ActionDeniedException("Skill changed. Review and restart the runner.");
                context.AppendLine($"Selected instructions ({grant.Split(':')[1]}): {skill.Text}");
            }
            else if (_operations.TryGetValue(grant, out var op))
                context.AppendLine($"MCP {op.Endpoint.Alias}/{op.Name} ({op.Access}): {op.Definition}");
            else throw new ActionDeniedException("Managed grant unavailable. Review the agent configuration.");
            if (context.Length > 100_000) throw new ActionDeniedException("Narrow the selected skills or MCP tools.");
        }
        return context.ToString();
    }

    public async Task<string> CallAsync(string grant, JsonElement arguments, CancellationToken ct)
    {
        VerifyConfig();
        if (!_operations.TryGetValue(grant, out var op)) throw new ActionDeniedException("Unknown MCP grant.");
        await using var client = await op.Endpoint.ConnectAsync(ct);
        var tools = await client.ListToolsAsync(cancellationToken: ct);
        var tool = tools.SingleOrDefault(t => t.ProtocolTool.Name == op.Name)?.ProtocolTool;
        if (tool == null || Describe(op.Endpoint, tool, op.Access) != op ||
            op.Access == "read" && !CanRead(op.Endpoint, tool))
            throw new ActionDeniedException("MCP definition changed. Review and restart the runner.");
        var values = arguments.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        ct.ThrowIfCancellationRequested();
        var result = await client.CallToolAsync(op.Name, values, cancellationToken: ct);
        if (result.IsError == true)
            throw new ActionDeniedException($"MCP error from {op.Endpoint.Alias}/{op.Name}. Check the operation before retrying.");
        var text = result.StructuredContent?.GetRawText() ??
            string.Join('\n', result.Content.OfType<TextContentBlock>().Select(t => t.Text));
        if (text.Length > 16000) text = text[..16000] + " [truncated; narrow the query]";
        return text;
    }
}
