using System.Runtime.Versioning;
using System.Text.Json;
using AgentTeam.Core.Models;
using AgentTeam.Runner;

namespace AgentTeam.Tests;

[SupportedOSPlatform("windows")]
internal sealed class ManagedToolFixture : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("at-managed-test-").FullName;
    public string Calls => Path.Combine(Root, "calls.txt");
    public string Manifest => Path.Combine(Root, "tools.json");
    public string Skill => Path.Combine(Root, "skills", "planner", "SKILL.md");

    public Task<ManagedCatalog> LoadAsync(CancellationToken ct, string read = "query")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Skill)!);
        File.WriteAllText(Skill, "Use a private checklist.");
        var server = """
            const fs = require('node:fs');
            const output = process.argv[2];
            const schema = { type: 'object', properties: { item: { type: 'integer' } } };
            if (fs.existsSync(output + '.changed')) schema.required = ['item'];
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
        var node = ActionProcess.Find("node", Root) ?? throw new InvalidOperationException("Install Node.js to run the MCP fixture.");
        var script = Path.Combine(Root, "server.cjs");
        File.WriteAllText(script, server);
        File.WriteAllText(Manifest, JsonSerializer.Serialize(new
        {
            skillRoots = new[] { Path.Combine(Root, "skills") },
            servers = new { boards = new { command = node, arguments = new[] { script, Calls },
                read = new[] { read }, approve = new[] { "update" } } }
        }));
        return ManagedCatalog.LoadAsync(Manifest, [], false, ct);
    }

    public void Dispose() => Directory.Delete(Root, true);
}

[SupportedOSPlatform("windows")]
public sealed class ManagedSessionTests
{
    private readonly RunnerJob _job = new(new(Guid.NewGuid().ToString(), Guid.NewGuid().ToString("N")),
        "local_pc", RunnerProfile.Scratch, "Alex", "Coordinator", 1, "Review", [], "Review", "", 1);

    [Fact]
    public async Task Selected_Read_And_Exact_Approved_Write_Use_Real_Stdio_Without_Ambient_Tools()
    {
        using var fixture = new ManagedToolFixture();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var catalog = await fixture.LoadAsync(timeout.Token);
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
                Assert.Equal(["query:42"], File.ReadAllLines(fixture.Calls));
                Assert.Equal(1, ++approvals);
                Assert.Equal(_job.Attempt, request.Attempt);
                Assert.True(RunnerActions.IsMcpApproval(request.Tool));
                Assert.DoesNotContain("42", request.Description);
                return Task.CompletedTask;
            });
        Assert.Equal("done", await session.AskAsync(fixture.Root, null, timeout.Token));
        Assert.Equal(1, approvals);
        Assert.Equal(["query:42", "update:42"], File.ReadAllLines(fixture.Calls));
        File.WriteAllText(fixture.Skill, "Substitute instructions.");
        Assert.Throws<ActionDeniedException>(() => catalog.Context(catalog.Grants));
    }

    [Fact]
    public async Task Agents_Sharing_A_Catalog_Cannot_Inherit_Each_Others_Results_Skills_Or_Grants()
    {
        using var fixture = new ManagedToolFixture();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var catalog = await fixture.LoadAsync(timeout.Token);
        var writer = _job with
        {
            Attempt = new(Guid.NewGuid().ToString(), Guid.NewGuid().ToString("N")),
            Name = "Sam", Tools = catalog.Grants.Where(RunnerActions.IsMcpApproval).ToArray()
        };
        var reader = _job with { Tools = catalog.Grants.Except(writer.Tools).ToArray() };
        const string query = """{"action":"mcp","tool":"boards/query","arguments":{"item":19}}""";
        var other = new ExecutionSession(writer, catalog, (_, _, _, _, prompt, _) =>
        {
            Assert.Contains("boards/update", prompt!.LocalContext);
            Assert.DoesNotContain("boards/query", prompt.LocalContext);
            Assert.DoesNotContain("private checklist", prompt.LocalContext);
            Assert.DoesNotContain("private result", prompt.LocalContext);
            return Task.FromResult(query);
        }, _ => Assert.Fail("Unselected operation executed."), (_, _) => throw new InvalidOperationException());
        var turns = 0;
        var session = new ExecutionSession(reader, catalog, async (_, _, _, _, prompt, ct) =>
        {
            Assert.Contains("private checklist", prompt!.LocalContext);
            Assert.DoesNotContain("boards/update", prompt.LocalContext);
            if (++turns == 1) return query;
            Assert.Contains("private result", prompt.LocalContext);
            await Assert.ThrowsAsync<ActionDeniedException>(() => other.AskAsync(fixture.Root, null, ct));
            return """{"action":"finish","report":"review complete"}""";
        }, _ => { }, (_, _) => throw new InvalidOperationException());

        Assert.Equal("review complete", await session.AskAsync(fixture.Root, null, timeout.Token));
        Assert.Equal(["query:19"], File.ReadAllLines(fixture.Calls));
    }

    [Fact]
    public async Task Managed_Write_Approval_Distinguishes_Edits_To_The_Same_Item_Without_Disclosing_Them()
    {
        using var fixture = new ManagedToolFixture();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var catalog = await fixture.LoadAsync(timeout.Token);
        var job = _job with { Tools = [Assert.Single(catalog.Grants, RunnerActions.IsMcpApproval)] };
        async Task<ActionRequest> ProposeAsync(string note)
        {
            var proposal = JsonSerializer.Serialize(new { action = "mcp", tool = "boards/update", arguments = new { item = 7, note } });
            ActionRequest? captured = null;
            var session = new ExecutionSession(job, catalog, (_, _, _, _, _, _) => Task.FromResult(proposal),
                _ => Assert.Fail("A denied write was executed."), (request, _) =>
                {
                    captured = request;
                    throw new ActionDeniedException("Not approved.");
                });
            await Assert.ThrowsAsync<ActionDeniedException>(() => session.AskAsync(fixture.Root, null, timeout.Token));
            Assert.NotNull(captured);
            Assert.DoesNotContain(note, JsonSerializer.Serialize(captured));
            return captured;
        }

        var original = await ProposeAsync("private draft");
        Assert.Equal(original, await ProposeAsync("private draft"));
        var changed = await ProposeAsync("private revision");
        Assert.NotEqual(original.Digest, changed.Digest);
        Assert.False(File.Exists(fixture.Calls));
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("cancelled")]
    [InlineData("changed")]
    [InlineData("schemaChanged")]
    [InlineData("unselected")]
    public async Task Failed_Or_Missing_Permit_Never_Calls_The_Server(string scenario)
    {
        using var fixture = new ManagedToolFixture();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var catalog = await fixture.LoadAsync(stop.Token);
        var grants = catalog.Grants.Where(t => scenario != "unselected" || !RunnerActions.IsMcpApproval(t)).ToArray();
        var requested = false;
        var session = new ExecutionSession(_job with { Tools = grants }, catalog,
            (_, _, _, _, _, _) => Task.FromResult("""{"action":"mcp","tool":"boards/update","arguments":{"item":7}}"""),
            _ => Assert.Fail("No tool may execute."), (_, _) =>
            {
                Assert.NotEqual("unselected", scenario);
                requested = true;
                if (scenario == "denied") throw new ActionDeniedException("Rejected");
                if (scenario == "cancelled") stop.Cancel();
                if (scenario == "changed") File.WriteAllText(fixture.Manifest, "{}");
                if (scenario == "schemaChanged") File.WriteAllText(fixture.Calls + ".changed", "");
                return Task.CompletedTask;
            });
        if (scenario == "cancelled")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.AskAsync(fixture.Root, null, stop.Token));
        else await Assert.ThrowsAsync<ActionDeniedException>(() => session.AskAsync(fixture.Root, null, stop.Token));
        Assert.Equal(scenario != "unselected", requested);
        Assert.False(File.Exists(fixture.Calls));
    }

    [Theory]
    [InlineData("unclassified")]
    [InlineData("conflict")]
    public async Task Ambiguous_Tools_Cannot_Be_Registered_As_Read_Only(string name)
    {
        using var fixture = new ManagedToolFixture();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.LoadAsync(timeout.Token, name));
        Assert.False(File.Exists(fixture.Calls));
    }
}
