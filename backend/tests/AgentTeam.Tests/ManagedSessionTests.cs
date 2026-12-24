using System.Runtime.Versioning;
using System.Text.Json;
using AgentTeam.Core.Models;
using AgentTeam.Runner;

namespace AgentTeam.Tests;

[SupportedOSPlatform("windows")]
public sealed class ManagedSessionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("at-managed-test-").FullName;
    private string Calls => Path.Combine(_root, "calls.txt");
    private string Manifest => Path.Combine(_root, "tools.json");
    private string Skill => Path.Combine(_root, "skills", "planner", "SKILL.md");
    private readonly RunnerJob _job = new(new(Guid.NewGuid().ToString(), Guid.NewGuid().ToString("N")),
        "local_pc", RunnerProfile.Scratch, "Alex", "Coordinator", 1, "Review", [], "Review", "", 1);

    private void Configure(string read = "query")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Skill)!);
        File.WriteAllText(Skill, "Use a private checklist.");
        var server = """
            const fs = require('node:fs');
            const output = process.argv[2];
            const schema = { type: 'object', properties: { item: { type: 'integer' } } };
            require('node:readline').createInterface({ input: process.stdin }).on('line', line => {
              const { id, method, params } = JSON.parse(line);
              if (id == null) return;
              let result;
              if (method === 'initialize') result = {
                protocolVersion: params.protocolVersion, capabilities: { tools: {} }, serverInfo: { name: 'fixture', version: '1' }
              };
              if (method === 'tools/list') result = { tools: [
                { name: 'query', inputSchema: schema, annotations: { readOnlyHint: true } },
                { name: 'update', inputSchema: schema, annotations: { readOnlyHint: false } },
                { name: 'unclassified', inputSchema: schema },
                { name: 'conflict', inputSchema: schema, annotations: { readOnlyHint: true, destructiveHint: true } }
              ] };
              if (method === 'tools/call') {
                fs.appendFileSync(output, `${params.name}:${params.arguments.item}\n`);
                result = { content: [{ type: 'text', text: 'private result' }] };
              }
              console.log(JSON.stringify({ jsonrpc: '2.0', id, result }));
            });
            """;
        var node = ActionProcess.Find("node", _root) ?? throw new InvalidOperationException("Install Node.js to run the MCP fixture.");
        var script = Path.Combine(_root, "server.cjs");
        File.WriteAllText(script, server);
        File.WriteAllText(Manifest, JsonSerializer.Serialize(new
        {
            skillRoots = new[] { Path.Combine(_root, "skills") },
            servers = new { boards = new { command = node, arguments = new[] { script, Calls },
                read = new[] { read }, approve = new[] { "update" } } }
        }));
    }

    [Fact]
    public async Task Selected_Read_And_Exact_Approved_Write_Use_Real_Stdio_Without_Ambient_Tools()
    {
        Configure();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var catalog = await ManagedCatalog.LoadAsync(Manifest, [], false, timeout.Token);
        Assert.Equal(3, catalog.Grants.Length);
        Assert.All(catalog.Grants, id => Assert.True(RunnerActions.IsManaged(id)));
        var replies = new Queue<string>([
            """{"action":"mcp","tool":"boards/query","arguments":{"item":42}}""",
            """{"action":"mcp","tool":"boards/update","arguments":{"item":42}}""",
            """{"action":"finish","report":"done"}"""
        ]);
        var approvals = 0;
        var session = new ExecutionSession(_job with { Tools = catalog.Grants }, catalog,
            (job, _, read, _, prompt, _) =>
            {
                Assert.False(read);
                Assert.Empty(job.Tools);
                Assert.Contains("private checklist", prompt!.LocalContext);
                Assert.Contains("boards/query", prompt.LocalContext);
                Assert.DoesNotContain("unclassified", prompt.LocalContext);
                if (replies.Count < 3) Assert.Contains("private result", prompt.LocalContext);
                Assert.DoesNotContain("private", prompt.Action);
                return Task.FromResult(replies.Dequeue());
            }, note => Assert.DoesNotContain("private", note.Message), (request, _) =>
            {
                Assert.Equal(["query:42"], File.ReadAllLines(Calls));
                Assert.Equal(1, ++approvals);
                Assert.Equal(_job.Attempt, request.Attempt);
                Assert.True(RunnerActions.IsMcpApproval(request.Tool));
                Assert.DoesNotContain("42", request.Description);
                return Task.CompletedTask;
            });
        Assert.Equal("done", await session.AskAsync(_root, null, timeout.Token));
        Assert.Equal(1, approvals);
        Assert.Equal(["query:42", "update:42"], File.ReadAllLines(Calls));
        File.WriteAllText(Skill, "Substitute instructions.");
        Assert.Throws<ActionDeniedException>(() => catalog.Context(catalog.Grants));
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("cancelled")]
    [InlineData("changed")]
    [InlineData("unselected")]
    public async Task Failed_Or_Missing_Permit_Never_Calls_The_Server(string scenario)
    {
        Configure();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var catalog = await ManagedCatalog.LoadAsync(Manifest, [], false, stop.Token);
        var grants = catalog.Grants.Where(t => scenario != "unselected" || !RunnerActions.IsMcpApproval(t)).ToArray();
        var session = new ExecutionSession(_job with { Tools = grants }, catalog,
            (_, _, _, _, _, _) => Task.FromResult("""{"action":"mcp","tool":"boards/update","arguments":{"item":7}}"""),
            _ => Assert.Fail("No tool may execute."), (_, _) =>
            {
                Assert.NotEqual("unselected", scenario);
                if (scenario == "denied") throw new ActionDeniedException("Rejected");
                if (scenario == "cancelled") stop.Cancel();
                if (scenario == "changed") File.WriteAllText(Manifest, "{}");
                return Task.CompletedTask;
            });
        if (scenario == "cancelled")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.AskAsync(_root, null, stop.Token));
        else await Assert.ThrowsAsync<ActionDeniedException>(() => session.AskAsync(_root, null, stop.Token));
        Assert.False(File.Exists(Calls));
    }

    [Theory]
    [InlineData("unclassified")]
    [InlineData("conflict")]
    public async Task Ambiguous_Tools_Cannot_Be_Registered_As_Read_Only(string name)
    {
        Configure(name);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await Assert.ThrowsAsync<ArgumentException>(() => ManagedCatalog.LoadAsync(Manifest, [], false, timeout.Token));
        Assert.False(File.Exists(Calls));
    }

    public void Dispose() => Directory.Delete(_root, true);
}
