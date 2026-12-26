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

    private AgencyAcp ScriptedAcp(ManagedToolFixture fixture, Action<RunnerNote> observe,
        Func<AcpPermission, CancellationToken, Task>? approval = null)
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
            let opened = false, turns = 0, pending, review;
            function requestBoard(id, name, kind, args) {
              const toolCall = {toolCallId:id, title:name, kind:'other', status:'pending', rawInput:args};
              emit({method:'session/update',params:{sessionId:'isolated',update:{
                ...toolCall,sessionUpdate:'tool_call',title:`azure-devops-${name}`,kind}}});
              emit({id,method:'session/request_permission',params:{sessionId:'isolated',toolCall,
                options:[{kind:'allow_always',optionId:'persistent'},{kind:'allow_once',optionId:'only-this-call'}]}});
            }
            require('node:readline').createInterface({input:process.stdin}).on('line', line => {
              const {id,method,params,result} = JSON.parse(line);
              if (method === 'initialize') return emit({id,result:{protocolVersion:1}});
              if (method === 'session/new' && !opened) { opened=true; return emit({id,result:{sessionId:'isolated'}}); }
              if (method === 'session/cancel') return process.exit(0);
              if (!method && result?.outcome?.outcome === 'cancelled') return;
              if (!method && review && id === 'read-1') {
                if (result?.outcome?.optionId !== 'only-this-call') process.exit(3);
                return requestBoard('ask-1','wit_update_work_item','edit',{project:'Demo',id:42,body:'PRIVATE',token:'PRIVATE'});
              }
              if (!method && pending && id === 'ask-1') {
                if (result?.outcome?.outcome !== 'selected' || result.outcome.optionId !== 'only-this-call') process.exit(3);
                emit({method:'session/update',params:{sessionId:'isolated',update:{sessionUpdate:'agent_message_chunk',
                  content:{type:'text',text:'executed once'}}}});
                return emit({id:pending,result:{stopReason:'end_turn'}});
              }
              if (method !== 'session/prompt' || params.sessionId !== 'isolated') process.exit(2);
              const question = params.prompt[0].text;
              if (question === 'boards') {
                review = true; pending = id;
                return requestBoard('read-1','wit_get_work_item','read',{project:'Demo',id:42});
              }
              const update = (sessionUpdate, text, sessionId='isolated') => emit({method:'session/update',
                params:{sessionId,update:{sessionUpdate,content:{type:'text',text}}}});
              if (question.startsWith('clarify-') || question.startsWith('Owner clarification')) {
                const finish = text => {
                  update('agent_message_chunk',text);
                  emit({id,result:{stopReason:'end_turn'}});
                };
                const marker = '## Clarification needed: ';
                if (question.startsWith('clarify-unsafe')) return finish(marker + 'Token: PRIVATE');
                if (question.startsWith('clarify-invalid')) return finish(marker + 'Scope?\nreport text');
                if (question.startsWith('clarify-quoted')) return finish('Example:\n' + marker + 'Scope?');
                if (turns++ === 0 && question.includes(marker)) return finish(marker + 'Scope?\n- All\n- One\n- secret=PRIVATE');
                if (turns === 2 && question.includes('"All"')) return finish(marker + 'Which format?');
                if (turns !== 3 || !question.includes('"Summary"')) process.exit(4);
                pending = id;
                return requestBoard('ask-1','wit_update_work_item','edit',{project:'Demo',id:42});
              }
              if (question === 'permission') return emit({id:43,method:'session/request_permission',params:{sessionId:'isolated'}});
              if (question.startsWith('ask')) {
                pending = id;
                const options = [{kind:'allow_always',optionId:'persistent'}, {kind:'reject_once',optionId:'deny'}];
                if (question !== 'ask-always') options.push({kind:'allow_once',optionId:question==='ask-duplicate'?'persistent':'only-this-call'});
                return emit({id:'ask-1',method:'session/request_permission',params:{
                  sessionId:question==='ask-foreign'?'other':'isolated',options,
                  toolCall:{toolCallId:'call-1',kind:'other',title:'PRIVATE title',rawInput:{message:'PRIVATE'}}}});
              }
              if (question === 'foreign') return update('agent_message_chunk','other answer','other');
              if (question === 'linger') setTimeout(() => process.exit(3), 20000);
              if (question === 'bad-exit') process.exitCode = 7;
              if (question === 'held-stderr') {
                require('node:child_process').spawn(process.execPath, ['-e', 'setTimeout(() => {}, 10000)'],
                  {cwd:require('node:path').dirname(process.execPath), stdio:['ignore','ignore','inherit'], detached:true, windowsHide:true}).unref();
              }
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
        return new AgencyAcp(info, note => { observe(note); return Task.CompletedTask; }, approval);
    }

    [Fact]
    public async Task WorkCenter_Correlates_Qualified_Acp_Read_Then_Reviews_Only_The_Write()
    {
        using var fixture = new ManagedToolFixture();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var job = _job with { Delegated = true, RepositoryBinding = RunnerProfile.WorkCenterProfile };
        var requests = new List<ActionRequest>();
        var notes = new List<RunnerNote>();
        var session = new ExecutionSession(job, new(), null, notes.Add,
            (request, _) => { requests.Add(request); return Task.CompletedTask; });
        await using var client = ScriptedAcp(fixture, notes.Add, session.ApproveCopilotAsync);
        await client.OpenAsync(fixture.Root, [], timeout.Token);
        Assert.Equal("executed once", await client.PromptAsync("boards", timeout.Token));
        Assert.Contains(notes, n => n.Message.Contains("Automatically allowed once"));
        var action = Assert.Single(requests);
        Assert.Equal(1, action.Number);
        Assert.Contains("azure-devops-wit_update_work_item", action.Description);
        Assert.Contains("project: Demo", action.Details);
        Assert.Contains("id: 42", action.Details);
        Assert.DoesNotContain("PRIVATE", JsonSerializer.Serialize(new { requests, notes }));
    }

    [Fact]
    public async Task WorkCenter_Requires_Matching_Read_Evidence_And_Never_Runs_A_Command_Automatically()
    {
        var read = new { toolCallId = "call", kind = "other", title = "wit_get_work_item", status = "pending", rawInput = new { id = 42 } };
        var start = read with { kind = "read", title = "azure-devops-wit_get_work_item" };
        static Task<CopilotReview> Review(object call, object? update = null) =>
            CopilotReview.InspectAsync(new(JsonSerializer.SerializeToElement(new { @params = new { toolCall = call } }),
                "once", JsonSerializer.SerializeToElement(update), ""), true, CancellationToken.None);
        Assert.False((await Review(read)).Routine);
        Assert.False((await Review(read, start with { toolCallId = "another" })).Routine);
        Assert.False((await Review(read, start with { rawInput = new { id = 43 } })).Routine);
        Assert.False((await Review(read, start with { kind = "edit" })).Routine);
        Assert.False((await Review(read, start with { title = "unknown-wit_get_work_item" })).Routine);
        Assert.False((await Review(read with { kind = "delete" }, start)).Routine);
        var shell = new { kind = "execute", title = "PRIVATE", rawInput = new { command = "git push origin topic" } };
        var preview = await Review(shell);
        Assert.False(preview.Routine);
        Assert.Contains("git push origin topic", preview.Details);
        var sensitive = await Review(shell with { rawInput = new { command = "example --token PRIVATE" } });
        Assert.DoesNotContain("PRIVATE", JsonSerializer.Serialize(sensitive));
        Assert.Contains("withheld", sensitive.Details);
    }

    [Fact]
    public async Task WorkCenter_Verifies_Action_Based_Boards_Reads_Against_Pending_Copilot_Permissions()
    {
        using var fixture = new ManagedToolFixture();
        var sessionId = Guid.NewGuid().ToString();
        var directory = Directory.CreateDirectory(Path.Combine(fixture.Root, "session-state", sessionId));
        var path = Path.Combine(directory.FullName, "events.jsonl");
        var requests = new List<(AcpPermission Permission, string Event)>();
        void Add(object args, bool query = false)
        {
            var title = query ? "Get and run work item queries" : "Get work items";
            var toolName = query ? "ado-wit_query" : "ado-wit_work_item";
            var toolCallId = $"call_{requests.Count}";
            var toolCall = new { toolCallId, kind = "other", status = "pending", title, rawInput = args };
            var frame = JsonSerializer.SerializeToElement(new { @params = new { sessionId, toolCall } });
            var start = JsonSerializer.SerializeToElement(toolCall with { title = toolName });
            var permissionRequest = new { kind = "mcp", toolCallId, serverName = "ado", toolName, toolTitle = title, args, readOnly = true };
            var data = new { ownerSessionId = sessionId, permissionRequest };
            requests.Add((new(frame, "once", start, fixture.Root), JsonSerializer.Serialize(new { type = "permission.requested", data })));
        }
        Add(new { project = "Demo", action = "get", id = 42, expand = "Relations" });
        Add(new { project = "Demo", action = "get_batch", ids = new[] { 1, 2 }, fields = new[] { "System.Id" } });
        Add(new { project = "Demo", action = "list_comments", workItemId = 1, top = 20 });
        Add(new { project = "Demo", action = "list_revisions", workItemId = 2, top = 200 });
        Add(new { project = "Demo", action = "get_type", workItemType = "Task" });
        Add(new { project = "Demo", action = "wiql", wiql = "SELECT [System.Id] FROM WorkItems WHERE [System.Title] = 'PRIVATE'", top = 1000 }, true);
        var query = Guid.NewGuid().ToString();
        Add(new { project = "Demo", action = "get", query }, true);
        Add(new { project = "Demo", action = "get", query, expand = "Wiql" }, true);
        var routineCount = requests.Count;
        Add(new { project = "Demo", action = "get", query = "PRIVATE" }, true);
        Add(new { project = "Demo", action = "get", query, expand = "Unknown" }, true);
        Add(new { project = "Demo", action = "get", query, patch = "PRIVATE" }, true);
        Add(new { project = "Demo", action = "update", id = 42 });
        Add(new { project = "Demo", action = "get", id = 42, patch = "PRIVATE" });
        Add(new { project = "Demo", action = "get_batch", ids = new object[] { 42, new { id = 1 } } });
        Add(new { project = "Demo", action = "wiql", wiql = "SELECT [System.Id] FROM WorkItems; PRIVATE" }, true);

        Task<CopilotReview> Review(AcpPermission permission) =>
            CopilotReview.InspectAsync(permission, true, CancellationToken.None, fixture.Root);
        var pending = Review(requests[0].Permission);
        File.WriteAllLines(path, requests.Select(r => r.Event));
        Assert.True((await pending).Routine);
        for (var i = 1; i < requests.Count; i++)
        {
            var review = await Review(requests[i].Permission);
            Assert.Equal(i < routineCount, review.Routine);
            Assert.DoesNotContain("PRIVATE", JsonSerializer.Serialize(review));
        }

        var savedQuery = requests[routineCount - 1];
        File.WriteAllText(path, savedQuery.Event.Replace("\"readOnly\":true", "\"readOnly\":false") + "\n");
        Assert.False((await Review(savedQuery.Permission)).Routine);

        var (permission, evidence) = requests[0];
        foreach (var invalid in new[]
        {
            evidence.Replace("true", "false"), evidence.Replace(sessionId, Guid.NewGuid().ToString()),
            evidence.Replace("\"id\":42", "\"id\":43"), evidence.Replace("\"ado\"", "\"unknown\""),
            evidence.Replace("ado-wit_work_item", "ado-wit_work_item_write"), evidence + "\n" + evidence,
            evidence + "\n" + """{"type":"permission.completed","data":{"toolCallId":"call_0"}}""",
            """{"type":"permission.requested","data":""", ""
        })
        {
            File.WriteAllText(path, invalid + "\n");
            var review = await Review(permission);
            Assert.False(review.Routine);
            Assert.Contains("could not confirm", review.Description);
        }
    }

    [Fact]
    public async Task WorkCenter_All_Mcp_Reads_Requires_Consistent_Local_Inventory_Prompt_And_Permission()
    {
        using var fixture = new ManagedToolFixture();
        var sessionId = Guid.NewGuid().ToString();
        var directory = Directory.CreateDirectory(Path.Combine(fixture.Root, "session-state", sessionId));
        var path = Path.Combine(directory.FullName, "events.jsonl");

        async Task<bool> Routine(string server, string name, object args, bool enabled = true,
            string? origin = null, bool readOnly = true, bool allowed = true, string? startKind = null,
            object? promptArgs = null, bool completed = false, bool destructive = false, string originKind = "mcp")
        {
            var toolName = $"{server}-{name}";
            var toolTitle = name == "wit_query" ? "Get and run work item queries" : "Find documents";
            var toolCallId = Guid.NewGuid().ToString();
            var toolCall = new { toolCallId, kind = "other", status = "pending", title = toolTitle, rawInput = args };
            var frame = JsonSerializer.SerializeToElement(new { @params = new { sessionId, toolCall } });
            var start = JsonSerializer.SerializeToElement(toolCall with { title = toolName, kind = startKind ?? "other" });
            var toolOrigins = new Dictionary<string, object> { [toolName] = new { kind = originKind, server = origin ?? server } };
            var permissionRequest = new { kind = "mcp", toolCallId, serverName = server, toolName, toolTitle, args, readOnly, destructiveHint = destructive };
            var promptRequest = new { kind = "mcp", toolCallId, serverName = server, toolName = name, toolTitle, args = promptArgs ?? args };
            var data = new { ownerSessionId = sessionId, permissionRequest, promptRequest, approvalPolicy = new { hostAutoApprovalAllowed = allowed } };
            File.WriteAllLines(path, [
                JsonSerializer.Serialize(new { type = "session.start", data = new { sessionId } }),
                JsonSerializer.Serialize(new { type = "session.tool_baseline", data = new { toolOrigins } }),
                JsonSerializer.Serialize(new { type = "permission.requested", data })
            ]);
            if (completed)
                File.AppendAllText(path, JsonSerializer.Serialize(new { type = "permission.completed", data = new { toolCallId } }) + "\n");
            var review = await CopilotReview.InspectAsync(new(frame, "once", start, fixture.Root), true,
                CancellationToken.None, fixture.Root, enabled);
            Assert.DoesNotContain("PRIVATE", JsonSerializer.Serialize(review));
            return review.Routine;
        }

        var results = new { action = "get_results", project = "Demo", id = Guid.NewGuid().ToString(), top = 200 };
        Assert.False(await Routine("ado", "wit_query", results, enabled: false));
        Assert.True(await Routine("ado", "wit_query", results));
        var search = new { query = "PRIVATE", action = "find_related" };
        Assert.True(await Routine("new-provider", "lookup", search));
        Assert.False(await Routine("new-provider", "lookup", search, enabled: false));
        Assert.False(await Routine("new-provider", "lookup", search, origin: "different"));
        Assert.False(await Routine("new-provider", "lookup", search, originKind: "local"));
        Assert.False(await Routine("new-provider", "lookup", search, readOnly: false));
        Assert.False(await Routine("new-provider", "lookup", search, allowed: false));
        Assert.False(await Routine("new-provider", "lookup", search, destructive: true));
        Assert.False(await Routine("new-provider", "lookup", search, promptArgs: new { query = "different" }));
        Assert.False(await Routine("new-provider", "lookup", search, completed: true));
        Assert.False(await Routine("new-provider", "lookup", search, startKind: "edit"));
        Assert.False(await Routine("new-provider", "deleteRecord", search));
        Assert.False(await Routine("new-provider", "run_command", search));
        Assert.False(await Routine("new-provider", "lookup", new { action = "create_item" }));
        Assert.False(await Routine("new-provider", "lookup", new { requests = new[] { new { operation = "sendMessage" } } }));
        Assert.False(await Routine("new-provider", "lookup", new { method = "POST" }));
        Assert.False(await Routine("new-provider", "lookup", new { script = "PRIVATE" }));
        Assert.False(await Routine("ado", "wit_query", new { action = "wiql", wiql = "SELECT A FROM B; PRIVATE" }));
    }

    [Fact]
    public async Task WorkCenter_Does_Not_Treat_An_Unverified_Mcp_Search_As_A_Local_File_Search()
    {
        using var fixture = new ManagedToolFixture();
        var sessionId = Guid.NewGuid().ToString();
        var directory = Directory.CreateDirectory(Path.Combine(fixture.Root, "session-state", sessionId));
        var path = fixture.Root;
        var toolCall = new { toolCallId = "search", kind = "search", status = "pending", title = "Search files",
            rawInput = new { path, pattern = "*.md" }, locations = new[] { new { path } } };
        var toolOrigins = new { glob = new { kind = "local" }, provider_search = new { kind = "mcp", server = "provider" } };
        File.WriteAllLines(Path.Combine(directory.FullName, "events.jsonl"), [
            JsonSerializer.Serialize(new { type = "session.start", data = new { sessionId } }),
            JsonSerializer.Serialize(new { type = "session.tool_baseline", data = new { toolOrigins } }),
            JsonSerializer.Serialize(new { type = "permission.requested", data = new {
                ownerSessionId = sessionId, permissionRequest = new { toolCall.toolCallId, kind = "mcp", readOnly = false }
            } })
        ]);

        Task<CopilotReview> Review(string name)
        {
            var call = toolCall with { toolCallId = name == "glob" ? "local" : toolCall.toolCallId };
            var frame = JsonSerializer.SerializeToElement(new { @params = new { sessionId, toolCall = call } });
            return CopilotReview.InspectAsync(new(frame, "once", JsonSerializer.SerializeToElement(call with { title = name }),
                fixture.Root), false, CancellationToken.None, fixture.Root, allMcpReads: true);
        }
        Assert.False((await Review("provider_search")).Routine);
        Assert.False((await Review("unknown")).Routine);
        Assert.True((await Review("glob")).Routine);
    }

    [Fact]
    public async Task WorkCenter_Mcp_Read_Opt_In_Is_Local_Reversible_And_Does_Not_Change_Pairing()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new ManagedToolFixture();
        var file = Path.Combine(fixture.Root, "device.bin");
        var device = new Registration(new("https://example.invalid/api/"), "local_pc", new() { ["demo"] = fixture.Root },
            false, 1, 60, new("fixture", "synthetic", "fingerprint"), Delegated: true);
        Task<int> Change(string policy) => AgentTeam.Runner.Program.RunAsync(["mcp-reads", policy], fixture.Root);
        AgentTeam.Runner.Program.Write(file, device);
        Assert.Equal(1, await Change("all"));
        device = device with { WorkCenter = true, ShareReports = true };
        AgentTeam.Runner.Program.Write(file, device);
        var pending = Path.Combine(fixture.Root, "fixture-run.pending");
        File.WriteAllText(pending, "pending");
        Assert.Equal(1, await Change("all"));
        File.Delete(pending);
        Assert.Equal(0, await Change("all"));
        var saved = AgentTeam.Runner.Program.Read<Registration>(file);
        Assert.Equal(device.Workspaces, saved.Workspaces);
        Assert.Equal(device with { Workspaces = saved.Workspaces, AllMcpReads = true }, saved);
        Assert.Equal(0, await Change("standard"));
        Assert.False(AgentTeam.Runner.Program.Read<Registration>(file).AllMcpReads);
    }

    [Fact]
    public async Task WorkCenter_Matches_Local_Search_Locations_And_Rejects_Path_Traversal()
    {
        using var fixture = new ManagedToolFixture();
        async Task<bool> Routine(string pattern, string path)
        {
            var toolCall = new { toolCallId = "search", kind = "search", status = "pending", title = "Search files",
                rawInput = new { path, pattern }, locations = new[] { new { path } } };
            var review = await CopilotReview.InspectAsync(new(JsonSerializer.SerializeToElement(new { @params = new { toolCall } }),
                "only-once", JsonSerializer.SerializeToElement(toolCall), fixture.Root), false, CancellationToken.None);
            return review.Routine;
        }
        Assert.True(await Routine("*.md", fixture.Root));
        Assert.False(await Routine(@"..\*.md", fixture.Root));
        Assert.False(await Routine("*.md", Path.GetTempPath()));
    }

    [Fact]
    public async Task WorkCenter_Only_Creates_New_Plain_Scratch_Notes_Without_Review()
    {
        using var fixture = new ManagedToolFixture();
        var path = Path.Combine(fixture.Root, "note.md");
        var locations = new[] { new { path } };
        var call = new { toolCallId = "create", kind = "edit", status = "pending", title = "Create file",
            rawInput = new { fileName = path, diff = "PRIVATE" }, locations };
        var start = new { call.toolCallId, call.kind, call.status, title = "Creating note.md",
            rawInput = new { path, file_text = "PRIVATE" }, locations };
        var permission = new AcpPermission(JsonSerializer.SerializeToElement(new { @params = new { toolCall = call } }),
            "once", JsonSerializer.SerializeToElement(start), fixture.Root);
        Assert.True((await CopilotReview.InspectAsync(permission, true, CancellationToken.None)).Routine);
        var registered = await CopilotReview.InspectAsync(permission, false, CancellationToken.None);
        Assert.False(registered.Routine);
        Assert.Contains("note.md", registered.Details);
        Assert.DoesNotContain("PRIVATE", registered.Details);
        var outside = permission with { Directory = Path.Combine(fixture.Root, "elsewhere") };
        Assert.False((await CopilotReview.InspectAsync(outside, true, CancellationToken.None)).Routine);
        File.WriteAllText(path, "existing");
        Assert.False((await CopilotReview.InspectAsync(permission, true, CancellationToken.None)).Routine);
    }

    [Fact]
    public async Task Delegated_Acp_Binds_One_Permit_To_The_Exact_Call_And_Keeps_Arguments_Local()
    {
        using var fixture = new ManagedToolFixture();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var job = _job with { Delegated = true };
        var requests = new List<ActionRequest>();
        var session = new ExecutionSession(job, new(), null, _ => { },
            (request, _) => { requests.Add(request); return Task.CompletedTask; });
        await using var client = ScriptedAcp(fixture, note => Assert.DoesNotContain("PRIVATE", note.Message),
            session.ApproveCopilotAsync);
        await client.OpenAsync(fixture.Root, [], timeout.Token);
        Assert.Equal("executed once", await client.PromptAsync("ask", timeout.Token));
        await Assert.ThrowsAsync<AgencyAcpException>(() => client.PromptAsync("ask", timeout.Token));
        var action = Assert.Single(requests);
        Assert.Equal(job.Attempt, action.Attempt);
        Assert.Equal(RunnerActions.CopilotPermission, action.Tool);
        Assert.DoesNotContain("PRIVATE", JsonSerializer.Serialize(action));
    }

    [Theory]
    [InlineData("ask-always")]
    [InlineData("ask-duplicate")]
    [InlineData("ask-foreign")]
    [InlineData("permission")]
    [InlineData("ask-denied")]
    [InlineData("ask-cancel")]
    public async Task Delegated_Acp_Cannot_Proceed_Without_A_Valid_Owner_Decision(string scenario)
    {
        using var fixture = new ManagedToolFixture();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var asked = false;
        await using var client = ScriptedAcp(fixture, _ => { }, (_, _) =>
        {
            asked = true;
            if (scenario == "ask-cancel") timeout.Cancel();
            if (scenario == "ask-denied") throw new ActionDeniedException("Rejected.");
            return Task.CompletedTask;
        });
        await client.OpenAsync(fixture.Root, [], timeout.Token);
        Task<string> Ask() => client.PromptAsync(scenario, timeout.Token);
        if (scenario == "ask-denied") await Assert.ThrowsAsync<ActionDeniedException>(Ask);
        else if (scenario == "ask-cancel") await Assert.ThrowsAnyAsync<OperationCanceledException>(Ask);
        else await Assert.ThrowsAsync<AgencyAcpException>(Ask);
        Assert.Equal(scenario is "ask-denied" or "ask-cancel", asked);
    }

    [Fact]
    public void Delegated_Pairing_Does_Not_Reinterpret_Legacy_Flags_Or_Grant_Blanket_Approval()
    {
        Assert.True(AgentTeam.Runner.Program.DelegatedPairing("local_pc", [], 1));
        Assert.False(AgentTeam.Runner.Program.DelegatedPairing("devbox", [], 1));
        Assert.False(AgentTeam.Runner.Program.DelegatedPairing("local_pc", ["--mode=managed", "--read"], 1));
        Assert.Throws<ArgumentException>(() => AgentTeam.Runner.Program.DelegatedPairing("local_pc", ["--share-reports"], 1));
        Assert.Throws<ArgumentException>(() => AgentTeam.Runner.Program.DelegatedPairing("local_pc", ["--git", "--read"], 1));
        var info = LocalPcRuntimeAdapter.DelegatedStartInfo(Path.GetTempPath());
        Assert.Contains("--acp", info.ArgumentList);
        Assert.DoesNotContain(info.ArgumentList, a => a.StartsWith("--allow") || a.StartsWith("--deny") ||
            a is "--no-default-mcps" or "--no-config-plugins" or "--available-tools" or "--no-custom-instructions");
        Assert.False(info.Environment.ContainsKey("COPILOT_ALLOW_ALL"));
    }

    [Fact]
    public void Delegated_Workspace_Results_Stay_Private_Except_For_Explicit_Redacted_Uploads()
    {
        var job = _job with { Workspace = "demo", Delegated = true, SupportsBlocked = true };
        const string report = "PRIVATE\npassword=synthetic";
        foreach (var result in new[] { Worker.TaskReport(job, report, null, null),
            Worker.TaskReport(job, report, "PRIVATE", null), Worker.TaskReport(job, report, null, "PRIVATE") })
        {
            Assert.Null(result.Report);
            Assert.DoesNotContain("PRIVATE", result.Message);
        }
        var shared = job with { Tools = [RunnerActions.ShareReport] };
        var output = Worker.TaskReport(shared, report, null, null);
        Assert.Contains("PRIVATE", output.Report);
        Assert.DoesNotContain("synthetic", output.Report);
        Assert.Null(Worker.TaskReport(shared with { Workspace = RunnerProfile.Scratch }, report, null, null).Report);
    }

    [Fact]
    public async Task Acp_Preserves_The_Last_Validated_Turn_Through_Slow_Shutdown()
    {
        using var fixture = new ManagedToolFixture();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var notes = new List<RunnerNote>();
        async Task<string> Run(string scenario)
        {
            await using var client = ScriptedAcp(fixture, notes.Add);
            await client.OpenAsync(fixture.Root, [], timeout.Token);
            await client.PromptAsync("private draft", timeout.Token);
            return await client.PromptAsync(scenario, timeout.Token);
        }

        Assert.Equal("turn 2: ready", await Run("ready"));
        Assert.DoesNotContain(notes, n => n.Message.Contains("warning"));
        Assert.Equal("turn 2: linger", await Run("linger"));
        Assert.Contains(notes, n => n.Message.Contains("shutdown warning"));
        Assert.Equal("turn 2: held-stderr", await Run("held-stderr").WaitAsync(TimeSpan.FromSeconds(8)));
        Assert.Contains(notes, n => n.Message.Contains("stderr"));
        Assert.All(notes, n => Assert.DoesNotContain("private", n.Message));
    }

    [Fact]
    public async Task Acp_Rejects_A_Nonzero_Exit_And_Never_Falls_Back_To_An_Earlier_Turn()
    {
        using var fixture = new ManagedToolFixture();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        async Task<string> Run(string scenario)
        {
            await using var client = ScriptedAcp(fixture, _ => { });
            await client.OpenAsync(fixture.Root, [], timeout.Token);
            await client.PromptAsync("draft", timeout.Token);
            return await client.PromptAsync(scenario, timeout.Token);
        }

        Assert.Contains("code 7", (await Assert.ThrowsAnyAsync<IOException>(() => Run("bad-exit"))).Message);
        Assert.Contains("did not complete", (await Assert.ThrowsAsync<InvalidOperationException>(() => Run("partial"))).Message);
    }

    [Fact]
    public async Task Acp_Clarifications_Continue_In_One_Session_Without_Granting_A_Tool_Permit()
    {
        using var fixture = new ManagedToolFixture();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var notes = new List<RunnerNote>();
        var approvals = new List<ActionRequest>();
        var session = new ExecutionSession(_job with { Delegated = true }, new(), null, notes.Add,
            (request, _) => { approvals.Add(request); return Task.CompletedTask; });
        Assert.Equal(1, session.NextApproval());
        await using var client = ScriptedAcp(fixture, notes.Add, session.ApproveCopilotAsync);
        await client.OpenAsync(fixture.Root, [], timeout.Token);
        var questions = new List<string>();
        var report = await client.PromptForReportAsync("clarify-report", (question, choices, _) =>
        {
            questions.Add(question);
            Assert.Empty(approvals);
            if (questions.Count == 1) Assert.Equal(["All", "One"], choices);
            else Assert.Empty(choices);
            return Task.FromResult(questions.Count == 1 ? "All" : "Summary");
        }, timeout.Token);
        Assert.Equal(["Scope?", "Which format?"], questions);
        Assert.Equal(2, Assert.Single(approvals).Number);
        Assert.Equal("executed once", report);
        Assert.DoesNotContain("PRIVATE", JsonSerializer.Serialize(notes));
    }

    [Fact]
    public async Task Acp_Clarification_Requires_A_Safe_Whole_Turn_And_Can_Be_Cancelled_While_Waiting()
    {
        using var fixture = new ManagedToolFixture();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var client = ScriptedAcp(fixture, _ => { });
        await client.OpenAsync(fixture.Root, [], timeout.Token);
        Task<string> Reject(string question, string[] choices, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected owner prompt.");
        foreach (var scenario in new[] { "clarify-invalid", "clarify-unsafe" })
        {
            var result = await client.PromptForReportAsync(scenario, Reject, timeout.Token);
            Assert.NotNull(AgencyAcp.BlockedReason(result));
            Assert.DoesNotContain("PRIVATE", result);
        }
        Assert.StartsWith("Example:", await client.PromptForReportAsync("clarify-quoted", Reject, timeout.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.PromptForReportAsync("clarify-report", (_, _, ct) =>
            {
                timeout.Cancel();
                return Task.FromCanceled<string>(ct);
            }, timeout.Token));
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
        if (scenario == "permission")
            Assert.Contains("Unapproved", (await Assert.ThrowsAsync<AgencyAcpException>(() => client.PromptAsync(scenario, timeout.Token))).Message);
        else if (scenario == "foreign")
            await Assert.ThrowsAsync<IOException>(() => client.PromptAsync(scenario, timeout.Token));
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => client.PromptAsync(scenario, timeout.Token));
    }

    [Fact]
    public void Acp_Blockers_Are_Explicit_Redacted_And_Compatible_With_Older_Apis()
    {
        const string report = "## Blocked: password=synthetic\n\nNo changes made.";
        var blocker = AgencyAcp.BlockedReason(report);
        Assert.NotNull(blocker);
        var job = _job with { Workspace = "demo" };
        var legacy = Worker.TaskReport(job, report, null, blocker);
        Assert.Equal("failed", legacy.Kind);
        Assert.StartsWith("Blocked:", legacy.Message);
        Assert.DoesNotContain("synthetic", legacy.Message);
        Assert.Contains("No changes made", legacy.Report);
        var scratch = Worker.TaskReport(_job with { SupportsBlocked = true }, report, null, "private reason");
        Assert.Equal("blocked", scratch.Kind);
        Assert.Null(scratch.Report);
        Assert.DoesNotContain("private", scratch.Message);
        var failed = Worker.TaskReport(job with { SupportsBlocked = true }, report, "Tests failed.", blocker);
        Assert.Equal("failed", failed.Kind);
        Assert.Equal("Tests failed.", failed.Message);
        Assert.Null(AgencyAcp.BlockedReason("## Done\n\n## Blocked: old issue resolved"));
        Assert.Null(AgencyAcp.BlockedReason("> ## Blocked: quoted text"));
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
