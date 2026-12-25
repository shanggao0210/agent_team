using System.Runtime.Versioning;
using System.Text.Json;
using AgentTeam.Core.Models;
using AgentTeam.Infrastructure.Local.Runners;
using AgentTeam.Runner;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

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

    private AgencyAcp ScriptedAcp(ManagedToolFixture fixture, Action<RunnerNote> observe)
    {
        var (info, input) = LocalPcRuntimeAdapter.PairedStartInfo(_job with { MemoryContext = "private context" },
            fixture.Root, false, acp: true, gateway: true);
        Assert.Contains("--acp", info.ArgumentList);
        Assert.DoesNotContain("-p", info.ArgumentList);
        Assert.DoesNotContain("--session-id", info.ArgumentList);
        Assert.DoesNotContain("private context", info.ArgumentList);
        Assert.Contains("private context", input);
        Assert.Contains("agentteam(perform)", info.ArgumentList);
        Assert.DoesNotContain("view", info.ArgumentList);
        var file = Path.Combine(fixture.Root, "acp.cjs");
        File.WriteAllText(file, """
            const emit = m => console.log(JSON.stringify({jsonrpc:'2.0', ...m}));
            let opened = false, turns = 0;
            require('node:readline').createInterface({input:process.stdin}).on('line', line => {
              const {id,method,params,result} = JSON.parse(line);
              if (method === 'initialize') return emit({id,result:{protocolVersion:1}});
              if (method === 'session/new' && !opened) { opened=true; return emit({id,result:{sessionId:'isolated'}}); }
              if (method === 'session/cancel') return process.exit(0);
              if (!method && result?.outcome?.outcome === 'cancelled') return;
              if (method !== 'session/prompt' || params.sessionId !== 'isolated') process.exit(2);
              const question = params.prompt[0].text;
              const update = (sessionUpdate, text, sessionId='isolated') => emit({method:'session/update',
                params:{sessionId,update:{sessionUpdate,content:{type:'text',text}}}});
              if (question === 'permission') return emit({id:43,method:'session/request_permission',params:{sessionId:'isolated'}});
              if (question === 'foreign') return update('agent_message_chunk','other answer','other');
              update('agent_thought_chunk','private thought');
              update('agent_message_chunk','before tool');
              update('tool_call','private arguments');
              update('agent_message_chunk',`turn ${++turns}: `);
              if (question === 'wait') return;
              update('agent_message_chunk',question);
              emit({id,result:{stopReason:question === 'partial' ? 'max_tokens' : 'end_turn'}});
            });
            """);
        info.FileName = ActionProcess.Find("node", fixture.Root) ?? throw new InvalidOperationException("Node is required.");
        info.ArgumentList.Clear();
        info.ArgumentList.Add(file);
        return new AgencyAcp(info, note => { observe(note); return Task.CompletedTask; });
    }

    [Fact]
    public async Task Acp_Streams_One_Session_Across_Turns_Without_Exposing_Local_Data_And_Cancels()
    {
        using var fixture = new ManagedToolFixture();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var notes = new List<RunnerNote>();
        await using var client = ScriptedAcp(fixture, note =>
        {
            notes.Add(note);
            if (notes.Count(n => n.Kind == "tool_called") == 3) timeout.Cancel();
        });
        await client.OpenAsync(fixture.Root, [], timeout.Token);
        Assert.Equal("turn 1: private input", await client.PromptAsync("private input", timeout.Token));
        Assert.Equal("turn 2: next", await client.PromptAsync("next", timeout.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.PromptAsync("wait", timeout.Token));
        Assert.Equal(3, notes.Count(n => n.Kind == "tool_called"));
        Assert.All(notes, n => Assert.DoesNotContain("private", n.Message));
    }

    [Theory]
    [InlineData("permission")]
    [InlineData("partial")]
    [InlineData("foreign")]
    public async Task Acp_Fails_Closed_On_Permission_Escalation_Truncation_Or_Session_Mismatch(string scenario)
    {
        using var fixture = new ManagedToolFixture();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var client = ScriptedAcp(fixture, _ => { });
        await client.OpenAsync(fixture.Root, [], timeout.Token);
        if (scenario == "foreign")
            await Assert.ThrowsAsync<IOException>(() => client.PromptAsync(scenario, timeout.Token));
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => client.PromptAsync(scenario, timeout.Token));
    }

    [Fact]
    public async Task Acp_Gateway_Relays_Only_The_Granted_Schema_And_Returns_Actual_Check_Results()
    {
        using var fixture = new ManagedToolFixture();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var job = _job with { Workspace = "demo", Tools = ["fs_read", "fs_write", "run_tests"] };
        var broker = new DevelopmentBroker(job, fixture.Root, new("checks", [new("run_tests", ["node", "unit.js"])]),
            (_, _, _, _, _) => Task.FromResult(new ActionResult(0, "verified by unit tests")),
            (_, _) => throw new InvalidOperationException("Unexpected approval."), (_, _) => Task.CompletedTask);
        await broker.OpenAsync(timeout.Token);
        var answer = await CapabilityGateway.RunAsync(["fs_write", "run_tests"], broker.PerformAsync, async (servers, token) =>
        {
            var server = JsonSerializer.SerializeToElement(Assert.Single(servers));
            var transport = new StdioClientTransport(new()
            {
                Name = "gateway", Command = server.GetProperty("command").GetString()!,
                Arguments = server.GetProperty("args").Deserialize<string[]>()!
            });
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: token);
            var tool = Assert.Single(await client.ListToolsAsync(cancellationToken: token)).ProtocolTool;
            Assert.DoesNotContain("git_push", tool.InputSchema.GetRawText());
            await client.CallToolAsync(tool.Name, new Dictionary<string, object?>
            {
                ["action"] = "fs_write", ["edit"] = new { path = "sample.txt", oldText = "", newText = "sample" }
            }, cancellationToken: token);
            Assert.NotNull(broker.PendingChecks());
            Assert.Equal("sample", await broker.ReadAsync("sample.txt", 0, token));
            var result = await client.CallToolAsync(tool.Name, new Dictionary<string, object?> { ["action"] = "run_tests" },
                cancellationToken: token);
            Assert.Contains("verified by unit tests", Assert.Single(result.Content.OfType<TextContentBlock>()).Text);
            return "done";
        }, timeout.Token);
        Assert.Null(broker.Finish(answer).Failure);
        Assert.Equal(["run_tests"], broker.PassedChecks());
        await Assert.ThrowsAsync<ActionDeniedException>(() => broker.PerformAsync("""{"action":"git_push"}""", timeout.Token));
        await Assert.ThrowsAsync<ArgumentException>(() => broker.ReadAsync(@"..\outside", 0, timeout.Token));
    }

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
