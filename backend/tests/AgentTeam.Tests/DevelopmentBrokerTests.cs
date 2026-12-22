using System.Text.Json;
using AgentTeam.Core.Models;
using AgentTeam.Runner;

namespace AgentTeam.Tests;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class DevelopmentBrokerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("agentteam-broker-").FullName;
    private readonly RunnerJob _job = new(new(Guid.NewGuid().ToString(), Guid.NewGuid().ToString("N")),
        "local_pc", "demo", "Dev", "Dev", 1, "Implement", ["fs_read", "fs_write", "run_tests", "script:check"], "Test", "", 1);
    private static readonly ExecutionPolicy Policy = new("dev",
        [new("run_tests", ["dotnet", "test"]), new("script:check", ["pwsh", "-File", "check.ps1"])]);

    [Fact]
    public async Task Profile_Checks_Only_Required_Native_Executables()
    {
        var git = new ExecutionPolicy("review", Git: ["git_read"]);
        var local = git.CheckTools(_root, (tool, _) => tool);
        Assert.Equal(new RunnerDependency("git", "found"), Assert.Single(local));
        var release = git with { Git = ["deploy"] };
        var missing = release.CheckTools(_root, (tool, _) => tool == "gh" ? null : tool);
        Assert.Equal([new RunnerDependency("git", "found"), new RunnerDependency("gh", "missing")], missing);

        var path = Path.Combine(_root, "profile.json");
        File.WriteAllText(path, """
            {"name":"dev","commands":{"build_project":["dotnet","build"],"run_tests":["dotnet","test"],
            "script:check":["pwsh","-File","check.ps1"]},"git":["git_read"]}
            """);
        var checks = (await ExecutionPolicy.LoadAsync(path, _root, default)).CheckTools(_root, (tool, _) => tool == "dotnet" ? null : tool);
        Assert.Equal([new RunnerDependency("dotnet", "missing"), new("pwsh", "found"), new("git", "found")], checks);
        File.WriteAllText(path, """{"name":"old","image":"legacy","commands":{"run_tests":["dotnet","test"]}}""");
        await Assert.ThrowsAsync<JsonException>(() => ExecutionPolicy.LoadAsync(path, _root, default));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ExecutionPolicy>(
            """{"Name":"old","Commands":{"run_tests":["dotnet","test"]}}"""));
    }

    [Fact]
    public async Task Detected_Build_Runs_Dotnet_And_Npm_In_The_Live_Checkout()
    {
        if (!OperatingSystem.IsWindows()) return;
        var backend = Directory.CreateDirectory(Path.Combine(_root, "backend")).FullName;
        var web = Directory.CreateDirectory(Path.Combine(_root, "web")).FullName;
        await File.WriteAllTextAsync(Path.Combine(backend, "Sample project.csproj"), """
            <Project DefaultTargets="Build">
              <Target Name="Restore" />
              <Target Name="Build">
                <WriteLinesToFile File="built.txt" Lines="compiled" Overwrite="true" />
              </Target>
            </Project>
            """);
        await File.WriteAllTextAsync(Path.Combine(web, "package.json"), """
            {"scripts":{"build":"node build.cjs","lint":"node lint.cjs","other":"node other.cjs"}}
            """);
        await File.WriteAllTextAsync(Path.Combine(web, "build.cjs"), """
            const fs = require('node:fs');
            fs.writeFileSync('result.txt', fs.readFileSync('../backend/built.txt', 'utf8').trim() + ':' + fs.readFileSync('../edit.txt', 'utf8'));
            """);
        var policy = ExecutionPolicy.DetectChecks(_root);
        Assert.Equal(["build_project", "run_tests", "run_lint"], policy.Actions());
        Assert.Equal(["dotnet", "npm"], policy.CheckTools(_root, ActionProcess.Find).Select(d => d.Name));
        var replies = new Queue<string>([
            """{"action":"fs_write","edit":{"path":"edit.txt","oldText":"","newText":"updated"}}""",
            """{"action":"build_project"}""",
            """{"action":"finish","report":"Built"}"""
        ]);
        var broker = new DevelopmentBroker(_job with { Tools = ["fs_read", "fs_write", "build_project"] }, _root,
            policy, async (workspace, tool, args, token, index) =>
            {
                var result = await ActionProcess.RunAsync(workspace, tool, args, token, index);
                Assert.True(result.ExitCode == 0, $"{tool}: {result.Output}");
                return result;
            }, (_, _) => throw new Exception("Unexpected approval"), (_, _) => Task.CompletedTask);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await broker.RunAsync((_, _, _) => Task.FromResult(replies.Dequeue()), timeout.Token);
        Assert.Equal("compiled:updated", await File.ReadAllTextAsync(Path.Combine(web, "result.txt")));
    }

    [Fact]
    public void Detection_Requires_An_Unambiguous_Target()
    {
        Assert.Throws<ArgumentException>(() => ExecutionPolicy.DetectChecks(_root));
        File.WriteAllText(Path.Combine(_root, "a.slnx"), "");
        File.WriteAllText(Path.Combine(_root, "b.sln"), "");
        Assert.Throws<ArgumentException>(() => ExecutionPolicy.DetectChecks(_root));
    }

    [Fact]
    public async Task Cancelling_A_Native_Action_Stops_The_Workspace_Process()
    {
        if (!OperatingSystem.IsWindows()) return;
        var marker = Path.Combine(_root, "started.txt");
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var running = ActionProcess.RunAsync(_root, "powershell",
            ["-NoProfile", "-NonInteractive", "-Command", "Set-Content pid.tmp $PID; Move-Item pid.tmp started.txt; Start-Sleep -Seconds 60"], cancel.Token);
        while (!running.IsCompleted && !File.Exists(marker)) await Task.Delay(30, cancel.Token);
        using var process = System.Diagnostics.Process.GetProcessById(int.Parse(await File.ReadAllTextAsync(marker)));
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.True(process.HasExited);
    }

    [Fact]
    public async Task Edits_Are_Relative_Unique_And_Never_Follow_Links()
    {
        var file = Path.Combine(_root, "src", "test.txt");
        await WorkspaceFiles.EditAsync(_root, new("src/test.txt", "", "one one"), default);
        await Assert.ThrowsAsync<ArgumentException>(() => WorkspaceFiles.EditAsync(_root, new("src/test.txt", "one", "two"), default));
        Assert.Equal("one one", await File.ReadAllTextAsync(file));
        foreach (var path in new[] { @"..\other", @"src/../../other", file, ".git/config", "file:stream", "CON", "bin/payload" })
            Assert.Throws<ArgumentException>(() => WorkspaceFiles.Resolve(_root, path));
        var link = Path.Combine(_root, "redirect");
        if (OperatingSystem.IsWindows())
        {
            var junction = await ActionProcess.RunAsync(_root, "powershell",
                ["-NoProfile", "-NonInteractive", "-Command",
                    $"New-Item -ItemType Junction -Path '{link.Replace("'", "''")}' -Target '{Path.GetDirectoryName(file)!.Replace("'", "''")}' -ErrorAction Stop"],
                default);
            Assert.True(junction.ExitCode == 0, junction.Output);
        }
        else Directory.CreateSymbolicLink(link, Path.Combine(_root, "src"));
        try { Assert.Throws<ArgumentException>(() => WorkspaceFiles.Resolve(_root, "redirect/test.txt")); }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public async Task Native_Check_Feeds_Back_Failure_Then_Retries_And_Approves_Fixed_Script()
    {
        Policy.Validate();
        Assert.Throws<ArgumentException>(() => (Policy with { Commands = [new("shell_exec", ["pwsh"])] }).Validate());
        Assert.Throws<ArgumentException>(() => (Policy with { Commands = [new("run_tests", [@"..\test.exe"])] }).Validate());
        var replies = new Queue<string>([
            """{"action":"fs_write","edit":{"path":"check.ps1","oldText":"","newText":"old"}}""",
            """{"action":"run_tests"}""",
            """{"action":"fs_write","edit":{"path":"check.ps1","oldText":"old","newText":"new"}}""",
            """{"action":"run_tests"}""",
            """{"action":"script:check"}""",
            """{"action":"finish","report":"Too soon"}""",
            """{"action":"run_tests"}""",
            """{"action":"finish","report":"Done"}"""
        ]);
        var calls = 0;
        ActionRequest? permission = null;
        Task<ActionResult> Run(string workspace, string tool, string[] args, CancellationToken ct, string? index)
        {
            Assert.Equal(_root, workspace);
            Assert.Equal(calls == 0 ? "old" : "new", File.ReadAllText(Path.Combine(workspace, "check.ps1")));
            if (++calls == 3)
            {
                Assert.Equal("script:check", permission!.Tool);
                Assert.Equal(_job.Attempt, permission.Attempt);
                Assert.Equal("pwsh", tool);
                Assert.Equal(["-File", "check.ps1"], args);
                Assert.Contains("""["pwsh","-File","check.ps1"]""", permission.Description);
                Assert.Contains(_job.Workspace, permission.Description);
            }
            else
            {
                if (calls < 3) Assert.Null(permission);
                Assert.Equal("dotnet", tool);
                Assert.Equal(["test"], args);
            }
            return Task.FromResult(calls == 1 ? new ActionResult(1, "Test failed: old") : new ActionResult(0, "Passed"));
        }
        var broker = new DevelopmentBroker(_job, _root, Policy, Run,
            (req, _) => { permission = req; return Task.CompletedTask; }, (_, _) => Task.CompletedTask);
        var report = await broker.RunAsync((_, prompt, _) =>
        {
            if (replies.Count == 6) Assert.Contains("Test failed: old", prompt);
            if (replies.Count == 2) Assert.Contains("Before finishing", prompt);
            return Task.FromResult(replies.Dequeue());
        }, default);
        Assert.Equal(4, calls);
        Assert.Contains("run_tests: exit 1", report);
        Assert.Contains("run_tests: exit 0", report);
        Assert.DoesNotContain("Test failed: old", report);
        Assert.Equal("new", await File.ReadAllTextAsync(Path.Combine(_root, "check.ps1")));
    }

    [Fact]
    public async Task Rejection_And_Unregistered_Commands_Never_Launch_A_Process()
    {
        var broker = new DevelopmentBroker(_job, _root, Policy,
            (_, _, _, _, _) => throw new Exception("Unexpected child process"),
            (_, _) => throw new ActionDeniedException("Rejected"), (_, _) => Task.CompletedTask);
        foreach (var name in new[] { "shell_exec", "script:any", "script:check", "deploy" })
            await Assert.ThrowsAsync<ActionDeniedException>(() =>
                broker.RunAsync((_, _, _) => Task.FromResult(JsonSerializer.Serialize(new { action = name })), default));
        await Assert.ThrowsAsync<JsonException>(() =>
            broker.RunAsync((_, _, _) => Task.FromResult("""{"action":"run_tests","args":["unapproved"]}"""), default));
    }

    [Fact]
    public async Task Discovery_Refreshes_Without_Pairing_And_Never_Guesses_A_PR_Base()
    {
        if (!OperatingSystem.IsWindows()) return;
        var workspace = Directory.CreateDirectory(Path.Combine(_root, "work")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(workspace, "api")).FullName;
        var actions = RunnerActions.WorkspaceActions(true, true, true);
        var discovery = new WorkspaceDiscovery(true, true);
        Assert.Empty(await discovery.ScanAsync(workspace, actions, default));
        async Task Git(params string[] args)
        {
            var result = await ActionProcess.RunAsync(folder, "git", ["-C", folder, .. args], default);
            Assert.True(result.ExitCode == 0, result.Output);
        }
        await Git("init", "-b", "work");
        await Git("remote", "add", "origin", "https://fixture-user@dev.azure.com/example/team/_git/demo");
        await Git("-c", "user.name=Fixture", "-c", "user.email=test@example.invalid", "commit", "--allow-empty",
            "--no-gpg-sign", "-m", "Fixture\n\nCo-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>");
        await Git("update-ref", "refs/remotes/origin/main", "HEAD");
        var unknown = Assert.Single(await discovery.ScanAsync(workspace, actions, default));
        Assert.Equal("azure_devops", unknown.Provider);
        Assert.Null(unknown.BaseBranch);
        Assert.DoesNotContain("create_pr", unknown.Actions);
        await Git("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
        var found = Assert.Single(await discovery.ScanAsync(workspace, actions, default));
        Assert.Equal("main", found.BaseBranch);
        Assert.Contains("create_pr", found.Actions);
        Assert.NotEqual(unknown.Identity, found.Identity);
        Assert.DoesNotContain("example", JsonSerializer.Serialize(found));
        Assert.DoesNotContain("fixture-user", JsonSerializer.Serialize(found));
        Assert.Equal(found.Identity, Assert.Single(await discovery.ScanAsync(workspace, actions, default)).Identity);
        var profile = new RunnerProfile("local_pc", ["demo"], true, false, "Windows", "test", true,
            true, "workspace", actions, Repositories: [found], DiscoverRepositories: true);
        var config = Path.Combine(_root, "overrides.json");
        await File.WriteAllTextAsync(config, """{"api":{"commands":{"build_project":["dotnet","build","Custom.proj"]}}}""");
        var custom = discovery with { Overrides = config };
        var changed = Assert.Single(await custom.ScanAsync(workspace, actions, default));
        Assert.NotEqual(found.Identity, changed.Identity);
        var local = await custom.ResolveAsync(workspace, profile with { Repositories = [changed] }, ["api"], true, default);
        Assert.Equal("Custom.proj", Assert.Single(local.Repositories!["api"].Commands!).Args.Last());
        await File.WriteAllTextAsync(config, """{"api":{"commands":{"git_push":["dotnet","build"]}}}""");
        await Assert.ThrowsAsync<ArgumentException>(() => custom.ScanAsync(workspace, actions, default));
        await Git("remote", "set-url", "origin", "https://github.com/example/other.git");
        await Assert.ThrowsAsync<ActionDeniedException>(() => discovery.ResolveAsync(workspace, profile, ["api"], true, default));
    }

    [Fact]
    public async Task Discovery_Selects_Only_Existing_Nested_Targets_Before_Editing_And_Runs_Both_Stacks()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateDirectory(Path.Combine(_root, "service")).FullName;
        async Task Git(params string[] args) =>
            Assert.Equal(0, (await ActionProcess.RunAsync(root, "git", ["-C", root, .. args], default)).ExitCode);
        await Git("init", "-b", "main");
        await Git("remote", "add", "origin", "https://github.com/example/service.git");
        var src = Directory.CreateDirectory(Path.Combine(root, "src", "service")).FullName;
        await File.WriteAllTextAsync(Path.Combine(src, "A.sln"), "");
        await File.WriteAllTextAsync(Path.Combine(src, "B.slnx"), "");
        var web = Directory.CreateDirectory(Path.Combine(root, "src", "client")).FullName;
        await File.WriteAllTextAsync(Path.Combine(web, "package.json"), """{"scripts":{"build":"build","other":"ignored"}}""");
        var excluded = Directory.CreateDirectory(Path.Combine(web, "node_modules")).FullName;
        await File.WriteAllTextAsync(Path.Combine(excluded, "package.json"), "not JSON");
        var actions = RunnerActions.WorkspaceActions(true, true, false);
        var discovery = new WorkspaceDiscovery(true, false);
        var repos = await discovery.ScanAsync(_root, actions, default);
        var profile = new RunnerProfile("local_pc", ["demo"], true, false, "Windows", "test", true, true,
            "workspace", actions, Repositories: repos, DiscoverRepositories: true);
        var job = _job with { Tools = ["fs_read", "fs_write", "build_project"], Repositories = ["service"],
            RepositoryBinding = profile.Binding(["service"]) };
        var policy = await discovery.ResolveAsync(_root, profile, ["service"], true, default);
        var calls = new List<string[]>();
        Task<ActionResult> Run(string path, string tool, string[] args, CancellationToken ct, string? index)
        {
            Assert.Equal(root, path);
            if (tool == "git") return ActionProcess.RunAsync(path, tool, args, ct, index);
            calls.Add([tool, .. args]);
            return Task.FromResult(new ActionResult(0, "OK"));
        }
        DevelopmentBroker Broker() => new(job, _root, policy, Run, (_, _) => throw new Exception("Unexpected approval"), (_, _) => Task.CompletedTask);
        await Assert.ThrowsAsync<ActionDeniedException>(() => Broker().RunAsync((_, _, _) =>
            Task.FromResult("""{"action":"select_targets","targets":["../other.sln"]}"""), default));
        var steps = new Queue<string>([
            """{"action":"fs_write","edit":{"path":"edit.txt","oldText":"","newText":"not yet"}}""",
            """{"action":"select_targets","targets":["src\\service\\B.slnx"]}""",
            """{"action":"fs_write","edit":{"path":"edit.txt","oldText":"","newText":"ok"}}""",
            """{"action":"build_project"}""",
            """{"action":"finish","report":"Done"}"""
        ]);
        await Broker().RunAsync((path, prompt, _) =>
        {
            Assert.Equal(root, path);
            if (steps.Count == 4)
            {
                Assert.Contains("B.slnx", prompt);
                Assert.Contains("package.json", prompt);
                Assert.Contains("AGENTS.md", prompt);
                Assert.False(File.Exists(Path.Combine(root, "edit.txt")));
            }
            if (steps.Count == 3)
            {
                Assert.Contains("B.slnx", prompt);
                Assert.DoesNotContain("A.sln", prompt);
            }
            return Task.FromResult(steps.Dequeue());
        }, default);
        Assert.Equal("ok", File.ReadAllText(Path.Combine(root, "edit.txt")));
        Assert.Equal(2, calls.Count);
        Assert.Equal(["dotnet", "build", @".\src\service\B.slnx", "-c", "Release"], calls[0]);
        Assert.Equal(["npm", "--prefix", @".\src\client", "run", "build"], calls[1]);
    }

    [Fact]
    public async Task Group_Profile_Pins_Sanitized_Destinations_And_Rejects_Ambiguous_Checkouts()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateDirectory(Path.Combine(_root, "api")).FullName;
        var file = Path.Combine(_root, "profile.json");
        await File.WriteAllTextAsync(Path.Combine(folder, "Service.sln"), "");
        async Task Git(params string[] args)
        {
            var result = await ActionProcess.RunAsync(folder, "git", ["-C", folder, .. args], default);
            Assert.Equal(0, result.ExitCode);
        }
        await Git("init", "-b", "main");
        await Git("remote", "add", "origin", "https://fixture-user@dev.azure.com/example/team/_git/service");
        const string entry = """{"provider":"azure_devops","baseBranch":"main","solution":"Service.sln"}""";
        Task<ExecutionPolicy> Load(string entries)
        {
            File.WriteAllText(file, "{\"name\":\"dev\",\"git\":[\"git_commit\",\"git_push\",\"create_pr\"],\"repositories\":{" + entries + "}}");
            return ExecutionPolicy.LoadAsync(file, _root, default);
        }
        var policy = await Load($"\"api\":{entry}");
        Assert.Equal("example/team/service", policy.Repositories!["api"].Repository);
        Assert.DoesNotContain("fixture-user", JsonSerializer.Serialize(policy));
        Assert.DoesNotContain("example/team", JsonSerializer.Serialize(policy.Grants()));
        Assert.Equal(["dotnet", "git", "az"], policy.CheckTools(_root, (tool, _) => tool).Select(d => d.Name));
        Assert.Equal(["dotnet", "build", "Service.sln", "-c", "Release"], policy.Repositories["api"].Commands![0].Args);
        await Assert.ThrowsAsync<ArgumentException>(() => Load($"\"../api\":{entry}"));
        await Assert.ThrowsAsync<ArgumentException>(() => Load($"\"api\":{entry},\"API\":{entry}"));
        await Assert.ThrowsAsync<ArgumentException>(() => Load($"\"api\":{entry.Replace("azure_devops", "github")}"));
        await Git("remote", "set-url", "origin", "https://example.visualstudio.com/DefaultCollection/team/_git/service");
        Assert.Equal("example/team/service", (await Load($"\"api\":{entry}")).Repositories!["api"].Repository);
        await Git("remote", "set-url", "--add", "origin", "https://dev.azure.com/example/team/_git/other");
        await Assert.ThrowsAsync<ArgumentException>(() => Load($"\"api\":{entry}"));
    }

    [Fact]
    public async Task One_Task_Switches_Only_Among_Selected_Checkouts_With_Independent_Checks_And_Approvals()
    {
        var a = Path.Combine(_root, "api");
        var b = Path.Combine(_root, "web");
        Directory.CreateDirectory(Path.Combine(a, ".git"));
        Directory.CreateDirectory(Path.Combine(b, ".git"));
        var policy = new ExecutionPolicy("dev", Repositories: new()
        {
            ["api"] = Policy with { Name = "api", Git = ["git_read"], Repository = "example/api" },
            ["web"] = new("web", [new("run_lint", ["npm", "run", "lint"]), new("script:check", ["node", "check.js"])],
                ["git_read"], "example/web"),
            ["other"] = new("other", Git: ["git_read"], Repository: "example/other")
        });
        var job = _job with { Tools = [.. _job.Tools, "run_lint"], Repositories = ["api", "web"] };
        var approvals = new List<ActionRequest>();
        var checks = new List<(string, string)>();
        Task<ActionResult> Run(string dir, string tool, string[] args, CancellationToken ct, string? index)
        {
            Assert.Contains(dir, new[] { a, b });
            if (tool == "git") return Task.FromResult(new ActionResult(0, $"https://github.com/example/{Path.GetFileName(dir)}.git"));
            checks.Add((dir, tool));
            return Task.FromResult(new ActionResult(0, "OK"));
        }
        DevelopmentBroker Broker(RunnerJob request) => new(request, _root, policy, Run,
            (req, _) => { approvals.Add(req); return Task.CompletedTask; }, (_, _) => Task.CompletedTask);
        await Assert.ThrowsAsync<ActionDeniedException>(() => Broker(job with { Repositories = ["api", "api"] })
            .RunAsync((_, _, _) => throw new Exception("Unexpected read"), default));
        foreach (var denied in new[] { """{"action":"select_repo","repository":"other"}""", """{"action":"run_lint"}""" })
            await Assert.ThrowsAsync<ActionDeniedException>(() => Broker(job).RunAsync((_, _, _) => Task.FromResult(denied), default));
        var steps = new Queue<(string Path, string Reply)>([
            (a, """{"action":"fs_write","edit":{"path":"same.txt","oldText":"","newText":"api"}}"""),
            (a, """{"action":"script:check"}"""),
            (a, """{"action":"select_repo","repository":"web","note":"Use new API"}"""),
            (b, """{"action":"fs_write","edit":{"path":"same.txt","oldText":"","newText":"web"}}"""),
            (b, """{"action":"script:check"}"""),
            (b, """{"action":"run_lint"}"""),
            (b, """{"action":"finish","report":"Too soon"}"""),
            (b, """{"action":"select_repo","repository":"api"}"""),
            (a, """{"action":"run_tests"}"""),
            (a, """{"action":"finish","report":"Done"}""")
        ]);
        var report = await Broker(job).RunAsync((path, prompt, _) =>
        {
            var step = steps.Dequeue();
            Assert.Equal(step.Path, path);
            if (steps.Count == 6) Assert.Contains("Use new API", prompt);
            if (steps.Count == 2) Assert.Contains("Before finishing", prompt);
            return Task.FromResult(step.Reply);
        }, default);
        Assert.Equal([(a, "pwsh"), (b, "node"), (b, "npm"), (a, "dotnet")], checks);
        Assert.Equal(["api", "web"], approvals.Select(r => r.Repository));
        Assert.Equal([1, 2], approvals.Select(r => r.Number));
        Assert.Equal("api", File.ReadAllText(Path.Combine(a, "same.txt")));
        Assert.Equal("web", File.ReadAllText(Path.Combine(b, "same.txt")));
        Assert.Contains("[api] run_tests: exit 0", report);
        Assert.Contains("[web] run_lint: exit 0", report);
    }

    [Fact]
    public async Task Azure_DevOps_Publication_Rejects_Changed_Origin_And_Branch_Before_Creating_PR()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        var policy = new ExecutionPolicy("api", Git: ["git_commit", "git_push", "create_pr"],
            Provider: "azure_devops", Repository: "example/team/service", BaseBranch: "master");
        var branch = $"agentteam/{_job.Attempt.RunId}-api";
        var reference = $"refs/heads/{branch}";
        const string url = "https://dev.azure.com/example/team/_git/service";
        var origin = url;
        var commit = new string('a', 40);
        var remote = new string('b', 40);
        var approvals = new List<string>();
        var calls = new List<string>();
        Task<ActionResult> Run(string workspace, string tool, string[] args, CancellationToken ct, string? index)
        {
            if (tool == "az")
            {
                Assert.Equal("create_pr", approvals.Last());
                Assert.Equal(["repos", "pr", "create", "--detect", "false", "--organization", "https://dev.azure.com/example",
                    "--project", "team", "--repository", "service", "--source-branch", branch, "--target-branch", "master",
                    "--title", $"Agent Team run {_job.Attempt.RunId}", "--query", "pullRequestId", "-o", "tsv"], args);
                calls.Add("pr");
                return Task.FromResult(new ActionResult(0, "42"));
            }
            Assert.Equal("git", tool);
            if (args.Contains("push"))
            {
                Assert.Equal("git_push", approvals.Last());
                Assert.Contains($"--force-with-lease={reference}:", args);
                Assert.Contains($"{commit}:{reference}", args);
                Assert.Contains(url, args);
                calls.Add("push");
            }
            return Task.FromResult(new ActionResult(0, args.Contains("get-url") ? origin :
                args.Contains("ls-remote") ? $"{remote}\t{reference}" : args.Contains("write-tree") ? new string('c', 40) : commit));
        }
        var git = new GitActions(_root, _job.Attempt.RunId, policy, Run,
            (tool, _, _) => { approvals.Add(tool); return Task.CompletedTask; }, (_, _) => Task.CompletedTask, "api");
        await git.ExecuteAsync("git_commit", ["new.txt"], default);
        origin = url + "-changed";
        await Assert.ThrowsAsync<ActionDeniedException>(() => git.ExecuteAsync("git_push", [], default));
        Assert.Empty(calls);
        origin = url;
        await git.ExecuteAsync("git_push", [], default);
        await Assert.ThrowsAsync<ActionDeniedException>(() => git.ExecuteAsync("create_pr", [], default));
        Assert.Equal(["push"], calls);
        remote = commit;
        Assert.Equal($"Created {url}/pullrequest/42", await git.ExecuteAsync("create_pr", [], default));
        Assert.Equal(["push", "pr"], calls);
    }

    [Fact]
    public async Task Commit_Uses_Separate_Index_And_Approval_Precedes_Each_External_Action()
    {
        if (!OperatingSystem.IsWindows()) return;
        async Task<string> Git(params string[] args)
        {
            var result = await ActionProcess.RunAsync(_root, "git", ["-C", _root, .. args], default);
            Assert.True(result.ExitCode == 0, result.Output);
            return result.Output;
        }
        await Git("init", "-b", "main");
        await Git("config", "user.email", "test@example.invalid");
        await Git("config", "user.name", "Fixture");
        await Git("commit", "--no-gpg-sign", "--allow-empty", "-m", "Test fixture\n\nCo-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>");
        var parent = await Git("rev-parse", "HEAD");
        var policy = new ExecutionPolicy("release", Git: ["git_commit", "git_push", "create_pr", "deploy"],
            Repository: "test/fixture", DeploymentEnvironment: "staging");
        policy.Validate();
        var approvals = new List<string>();
        var branch = $"agentteam/{_job.Attempt.RunId}";
        string? commit = null;
        Task<ActionResult> Run(string workspace, string tool, string[] args, CancellationToken ct, string? index)
        {
            if (tool == "git" && !args.Contains("push")) return ActionProcess.RunAsync(workspace, tool, args, ct, index);
            if (tool == "git")
            {
                Assert.Equal("git_push", approvals.Last());
                Assert.Contains($"{commit}:refs/heads/{branch}", args);
                return Task.FromResult(new ActionResult(0, ""));
            }
            Assert.Equal("gh", tool);
            if (args.Any(a => a.EndsWith("/pulls")))
            {
                Assert.Equal("create_pr", approvals.Last());
                Assert.Contains($"head={branch}", args);
                return Task.FromResult(new ActionResult(0, "123"));
            }
            if (args.Any(a => a.EndsWith("/deployments")))
            {
                Assert.Equal("deploy", approvals.Last());
                Assert.Contains($"ref={parent}", args);
                Assert.Contains("environment=staging", args);
                Assert.Contains("auto_merge=false", args);
                return Task.FromResult(new ActionResult(0, "456"));
            }
            if (args.Any(a => a.EndsWith("/deployments/456/statuses")))
                return Task.FromResult(new ActionResult(0, "success"));
            return Task.FromResult(new ActionResult(0, args.Any(a => a.EndsWith(branch)) ? commit! : parent));
        }
        var git = new GitActions(_root, _job.Attempt.RunId, policy, Run, (action, _, _) =>
        {
            approvals.Add(action);
            return Task.CompletedTask;
        }, (_, _) => Task.CompletedTask);
        await git.RequireCleanRootAsync(default);
        await File.WriteAllTextAsync(Path.Combine(_root, "user.txt"), "untouched");
        await Git("add", "user.txt");
        await File.WriteAllTextAsync(Path.Combine(_root, "new.txt"), "new");
        await git.ExecuteAsync("git_commit", ["new.txt"], default);
        commit = await Git("rev-parse", branch);
        Assert.Equal(parent, await Git("rev-parse", "HEAD"));
        Assert.Equal("new.txt", await Git("ls-tree", "--name-only", branch));
        Assert.Equal("user.txt", await Git("diff", "--cached", "--name-only"));
        await git.ExecuteAsync("git_push", [], default);
        Assert.Contains("/pull/123", await git.ExecuteAsync("create_pr", [], default));
        Assert.Contains("456 succeeded", await git.ExecuteAsync("deploy", [], default));
        Assert.Equal(policy.Git, approvals);
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", new EnumerationOptions
                 { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            if (File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }
}
