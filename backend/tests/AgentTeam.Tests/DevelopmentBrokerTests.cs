using System.Runtime.InteropServices;
using System.Text.Json;
using AgentTeam.Core.Models;
using AgentTeam.Runner;
using Microsoft.Win32.SafeHandles;
using RunnerProgram = AgentTeam.Runner.Program;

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
                <Error Condition="'$(MSBUILDDISABLENODEREUSE)' != '1'" Text="MSBuild node reuse was not disabled." />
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
            policy, async (workspace, tool, args, token, options) =>
            {
                var result = await ActionProcess.RunAsync(workspace, tool, args, token, options);
                Assert.True(result.ExitCode == 0, $"{tool}: {result.Output}");
                return result;
            }, (_, _) => throw new Exception("Unexpected approval"), (_, _) => Task.CompletedTask);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await broker.RunAsync((_, _, _) => Task.FromResult(replies.Dequeue()), timeout.Token);
        Assert.Equal("compiled:updated", await File.ReadAllTextAsync(Path.Combine(web, "result.txt")));
    }

    [Fact]
    public async Task Detected_Npm_Tests_Use_Ci_Without_Changing_Builds_Or_Hiding_Failures()
    {
        if (!OperatingSystem.IsWindows()) return;
        var web = Directory.CreateDirectory(Path.Combine(_root, "web")).FullName;
        await File.WriteAllTextAsync(Path.Combine(web, "package.json"), """
            {"scripts":{"build":"node check.cjs","test":"node check.cjs"}}
            """);
        await File.WriteAllTextAsync(Path.Combine(web, "check.cjs"), """
            const script = process.env.npm_lifecycle_event;
            require('node:fs').writeFileSync(script + '.txt', process.env.CI ?? '');
            if (script === 'test') {
                console.log('Checking frontend');
                console.error('No tests found');
                process.exitCode = 1;
            }
            """);
        var replies = new Queue<string>([
            """{"action":"build_project"}""",
            """{"action":"run_tests"}""",
            """{"action":"finish","report":"Tests failed"}"""
        ]);
        var inherited = Environment.GetEnvironmentVariable("CI");
        var broker = new DevelopmentBroker(_job with { Tools = ["fs_read", "build_project", "run_tests"] },
            _root, ExecutionPolicy.DetectChecks(_root), ActionProcess.ForWorkspace(_root),
            (_, _) => throw new Exception("Unexpected approval"), (_, _) => Task.CompletedTask);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var (report, failure) = await broker.RunAsync((_, prompt, _) =>
        {
            if (replies.Count == 1)
            {
                Assert.Contains("Checking frontend", prompt);
                Assert.Contains("No tests found", prompt);
            }
            return Task.FromResult(replies.Dequeue());
        }, timeout.Token);
        Assert.Equal("true", await File.ReadAllTextAsync(Path.Combine(web, "test.txt")));
        Assert.Equal(inherited ?? "", await File.ReadAllTextAsync(Path.Combine(web, "build.txt")));
        Assert.Equal(inherited, Environment.GetEnvironmentVariable("CI"));
        Assert.NotNull(failure);
        Assert.Contains("run_tests: exit 1", report);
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

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(7)]
    public async Task Native_Action_Stops_Descendants_On_Timeout_Or_Exit(int? exitCode)
    {
        if (!OperatingSystem.IsWindows()) return;
        var marker = Path.Combine(_root, "started.txt");
        await File.WriteAllTextAsync(Path.Combine(_root, "package.json"), """
            {"scripts":{"test":"node check.cjs"}}
            """);
        await File.WriteAllTextAsync(Path.Combine(_root, "check.cjs"), """
            const { spawn, execFileSync } = require('node:child_process');
            const fs = require('node:fs');
            if (process.argv[2] === 'bridge') {
                const child = spawn(process.execPath, ['-e', 'setTimeout(() => {}, 60000)'], {
                    detached: true, windowsHide: true, stdio: 'ignore'
                });
                child.unref();
                fs.writeFileSync('pid.tmp', String(child.pid));
            } else {
                execFileSync(process.execPath, [__filename, 'bridge']);
                fs.renameSync('pid.tmp', 'started.txt');
                const timer = setInterval(() => {
                    if (fs.existsSync('finish.txt')) {
                        clearInterval(timer);
                        process.exitCode = Number(fs.readFileSync('finish.txt', 'utf8'));
                    }
                }, 50);
            }
            """);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var running = ActionProcess.RunAsync(_root, "npm", ["run", "test"], timeout.Token, new(IsTest: true));
        System.Diagnostics.Process? descendant = null;
        try
        {
            while (!running.IsCompleted && !File.Exists(marker)) await Task.Delay(30, timeout.Token);
            if (running.IsCompleted) Assert.Fail((await running).Output);
            descendant = System.Diagnostics.Process.GetProcessById(int.Parse(await File.ReadAllTextAsync(marker)));
            if (exitCode.HasValue)
            {
                await File.WriteAllTextAsync(Path.Combine(_root, "finish.tmp"), exitCode.Value.ToString());
                File.Move(Path.Combine(_root, "finish.tmp"), Path.Combine(_root, "finish.txt"));
                Assert.Equal(exitCode.Value, (await running.WaitAsync(TimeSpan.FromSeconds(10))).ExitCode);
            }
            else
            {
                timeout.CancelAfter(TimeSpan.FromMilliseconds(100));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(10)));
            }
            Assert.True(descendant.HasExited);
        }
        finally
        {
            await timeout.CancelAsync();
            if (descendant is { HasExited: false })
            {
                descendant.Kill();
                await descendant.WaitForExitAsync();
            }
            descendant?.Dispose();
        }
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
        Task<ActionResult> Run(string workspace, string tool, string[] args, CancellationToken ct, CommandOptions options)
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
        var (report, failure) = await broker.RunAsync((_, prompt, _) =>
        {
            if (replies.Count == 6) Assert.Contains("Test failed: old", prompt);
            if (replies.Count == 2) Assert.Contains("Before finishing", prompt);
            return Task.FromResult(replies.Dequeue());
        }, default);
        Assert.Equal(4, calls);
        Assert.Null(failure);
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
        var attempts = 0;
        await Assert.ThrowsAsync<ActionDeniedException>(() => broker.RunAsync((_, _, _) =>
        {
            attempts++;
            return Task.FromResult("""{"action":"run_tests","args":["unapproved"]}""");
        }, default));
        Assert.Equal(2, attempts);
    }

    [Theory]
    [InlineData("not JSON")]
    [InlineData("""{"action":"run_tests","targets":["other.sln"]}""")]
    [InlineData("""{"action":"run_tests","action":"fs_write"}""")]
    [InlineData("""{"action":"select_targets","targets":["other.sln"],"edit":{"path":"edit.txt","oldText":"","newText":"wrong"}}""")]
    [InlineData("""{"action":"create_pr"}""")]
    [InlineData("""{"action":"create_pr","pullRequest":{"title":"<specific change>","description":"<what changed and why>"}}""")]
    [InlineData("""{"action":"create_pr","pullRequest":{"title":"Agent Team run 123","description":"Changes"}}""")]
    [InlineData("""{"action":"create_pr","pullRequest":{"title":"Upgrade SDK","description":" "}}""")]
    [InlineData("""{"action":"create_pr","pullRequest":{"title":"Upgrade\nSDK","description":"Use the new patch."}}""")]
    [InlineData("""{"action":"create_pr","pullRequest":{"title":"Upgrade SDK","description":"password=synthetic"}}""")]
    [InlineData("""{"action":"run_tests","pullRequest":{"title":"Upgrade SDK","description":"Use the new patch."}}""")]
    public async Task Malformed_Proposal_Gets_One_Correction_Without_Replaying_Work(string invalid)
    {
        var steps = new Queue<string>([
            """{"action":"fs_write","edit":{"path":"edit.txt","oldText":"","newText":"once"}}""",
            invalid,
            """{"action":"run_tests"}""",
            """{"action":"finish","report":"Done"}"""
        ]);
        var checks = 0;
        var broker = new DevelopmentBroker(_job, _root, Policy, (_, _, _, _, _) =>
        {
            checks++;
            return Task.FromResult(new ActionResult(0, "Passed"));
        }, (_, _) => throw new Exception("Unexpected approval"), (_, _) => Task.CompletedTask);
        var (report, failure) = await broker.RunAsync((_, prompt, _) =>
        {
            if (steps.Count == 2)
            {
                Assert.Contains("previous proposal was malformed", prompt);
                Assert.Contains("Text edit applied.", prompt);
                Assert.DoesNotContain(invalid, prompt);
            }
            return Task.FromResult(steps.Dequeue());
        }, default);
        Assert.Null(failure);
        Assert.Equal(1, checks);
        Assert.Equal("once", File.ReadAllText(Path.Combine(_root, "edit.txt")));
        Assert.DoesNotContain(invalid, report);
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
    public async Task Overrides_Set_Preserves_Pairing_And_Changes_Only_The_Configured_Checkout()
    {
        if (!OperatingSystem.IsWindows()) return;
        var workspace = Directory.CreateDirectory(Path.Combine(_root, "workspace")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(_root, "runner")).FullName;
        var config = Path.Combine(data, "device.bin");
        var file = Path.Combine(_root, "local overrides.json");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        foreach (var name in new[] { "api", "web" })
        {
            var path = Directory.CreateDirectory(Path.Combine(workspace, name)).FullName;
            await GitTestDirectory.RunAsync(path, timeout.Token, "init", "-b", "main");
            await GitTestDirectory.RunAsync(path, timeout.Token, "remote", "add", "origin", $"https://github.com/example/{name}.git");
            await File.WriteAllTextAsync(Path.Combine(path, "Service.sln"), "");
        }
        var discovery = new WorkspaceDiscovery(true, true);
        var device = new Registration(new("https://example.invalid/api/"), "local_pc", new() { ["engineering"] = workspace },
            true, 1, 120, new("device-fixture", "synthetic", "fingerprint"), AllowWrite: true, Discovery: discovery);
        RunnerProgram.Write(config, device);
        var profile = device.Profile();
        var before = await discovery.ScanAsync(workspace, profile.Actions!, timeout.Token);
        await File.WriteAllTextAsync(file, """
            {"api":{"commands":{"run_tests":["dotnet","test","Service.Tests.csproj","-c","Release"]}}}
            """);
        Assert.Equal(0, await RunnerProgram.RunAsync(["overrides", "set", Path.GetRelativePath(Environment.CurrentDirectory, file)], data));

        var saved = RunnerProgram.Read<Registration>(config);
        Assert.Equal(device.Workspaces, saved.Workspaces);
        Assert.Equal(device with { Workspaces = saved.Workspaces, Discovery = discovery with { Overrides = file } }, saved);
        var after = await saved.Discovery!.ScanAsync(workspace, profile.Actions!, timeout.Token);
        Assert.True(before.Single(r => r.Alias == "web").SameCheckout(after.Single(r => r.Alias == "web")));
        Assert.NotEqual(before.Single(r => r.Alias == "api").Identity, after.Single(r => r.Alias == "api").Identity);
        var policy = await saved.Discovery.ResolveAsync(workspace, profile with { Repositories = after }, ["api"], true, timeout.Token);
        var commands = policy.Repositories!["api"].Commands!;
        Assert.Equal(["dotnet", "build", @".\Service.sln", "-c", "Release"], Assert.Single(commands, c => c.Action == "build_project").Args);
        Assert.Equal(["dotnet", "test", "Service.Tests.csproj", "-c", "Release"], Assert.Single(commands, c => c.Action == "run_tests").Args);

        var protectedBytes = await File.ReadAllBytesAsync(config);
        var typo = Path.Combine(_root, "typo.json");
        await File.WriteAllTextAsync(typo, """{"API":{"commands":{"run_tests":["dotnet","test"]}}}""");
        Assert.Equal(1, await RunnerProgram.RunAsync(["overrides", "set", typo], data));
        Assert.Equal(protectedBytes, await File.ReadAllBytesAsync(config));

        File.Delete(file);
        var defaults = Path.Combine(_root, "defaults.json");
        await File.WriteAllTextAsync(defaults, "{}");
        Assert.Equal(0, await RunnerProgram.RunAsync(["overrides", "set", defaults], data));
        var replaced = RunnerProgram.Read<Registration>(config);
        Assert.Equal(discovery with { Overrides = defaults }, replaced.Discovery);
        var restored = await replaced.Discovery!.ScanAsync(workspace, profile.Actions!, timeout.Token);
        Assert.True((profile with { Repositories = before }).SameRepositories(profile with { Repositories = restored }));
    }

    [Fact]
    public async Task Overrides_Set_Rejects_Invalid_Or_Busy_Updates_Without_Writing_The_Registration()
    {
        if (!OperatingSystem.IsWindows()) return;
        var workspace = Directory.CreateDirectory(Path.Combine(_root, "workspace")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(_root, "runner")).FullName;
        var config = Path.Combine(data, "device.bin");
        var file = Path.Combine(_root, "overrides.json");
        var device = new Registration(new("https://example.invalid/api/"), "local_pc", new() { ["demo"] = workspace },
            true, 1, 30, new("device-fixture", "synthetic", "fingerprint"));
        async Task Reject(string path)
        {
            var before = await File.ReadAllBytesAsync(config);
            Assert.Equal(1, await RunnerProgram.RunAsync(["overrides", "set", path], data));
            Assert.Equal(before, await File.ReadAllBytesAsync(config));
        }

        RunnerProgram.Write(config, device with { Policy = Policy });
        await File.WriteAllTextAsync(file, "{}");
        await Reject(file);
        var api = Directory.CreateDirectory(Path.Combine(workspace, "api")).FullName;
        await GitTestDirectory.RunAsync(api, default, "init", "-b", "main");
        await GitTestDirectory.RunAsync(api, default, "remote", "add", "origin", "https://github.com/example/api.git");
        RunnerProgram.Write(config, device with { Discovery = new(false, false) });
        await File.WriteAllTextAsync(file, """{"api":{"commands":{"run_tests":["dotnet","test"]}}}""");
        await Reject(file);
        RunnerProgram.Write(config, device with { Discovery = new(true, false) });
        await Reject(Path.Combine(_root, "missing.json"));
        await File.WriteAllTextAsync(file, "{");
        await Reject(file);
        await File.WriteAllTextAsync(file, """{"api":{"commands":{"git_push":["dotnet","build"]}}}""");
        await Reject(file);
        var inside = Path.Combine(workspace, "overrides.json");
        await File.WriteAllTextAsync(inside, "{}");
        await Reject(inside);
        await File.WriteAllTextAsync(file, "{}");
        using (File.Open(Path.Combine(data, "runner.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            await Reject(file);
        var journal = Path.Combine(data, device.Grant.RuntimeId + "-attempt.pending");
        await File.WriteAllTextAsync(journal, "pending");
        await Reject(file);
        Assert.Equal("pending", await File.ReadAllTextAsync(journal));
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
        var src = Directory.CreateDirectory(Path.Combine(root, "Scout")).FullName;
        await File.WriteAllTextAsync(Path.Combine(src, "A.slnx"), "");
        await File.WriteAllTextAsync(Path.Combine(src, "Scout.sln"), "");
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
        Task<ActionResult> Run(string path, string tool, string[] args, CancellationToken ct, CommandOptions options)
        {
            Assert.Equal(root, path);
            if (tool == "git") return ActionProcess.RunAsync(path, tool, args, ct, options);
            calls.Add([tool, .. args]);
            return Task.FromResult(new ActionResult(0, "OK"));
        }
        DevelopmentBroker Broker() => new(job, _root, policy, Run, (_, _) => throw new Exception("Unexpected approval"), (_, _) => Task.CompletedTask);
        var denied = await Assert.ThrowsAsync<ActionDeniedException>(() => Broker().RunAsync((_, _, _) =>
            Task.FromResult("""{"action":"select_targets","targets":["../other.sln"],"note":"Not a grant"}"""), default));
        Assert.Contains("only discovered targets", denied.Message);
        var steps = new Queue<string>([
            """{"action":"fs_write","edit":{"path":"edit.txt","oldText":"","newText":"not yet"}}""",
            """{"action":"select_targets","targets":["Scout\\Scout.sln"],"note":"Branch and PR target match. Select only the requested solution."}""",
            """{"action":"fs_write","edit":{"path":"edit.txt","oldText":"","newText":"ok"}}""",
            """{"action":"build_project"}""",
            """{"action":"finish","report":"Done"}"""
        ]);
        var (report, failure) = await Broker().RunAsync((path, prompt, _) =>
        {
            Assert.Equal(root, path);
            if (steps.Count == 4)
            {
                Assert.Contains("Scout.sln", prompt);
                Assert.Contains("package.json", prompt);
                Assert.Contains("AGENTS.md", prompt);
                Assert.False(File.Exists(Path.Combine(root, "edit.txt")));
            }
            if (steps.Count == 3)
            {
                Assert.Contains("Scout.sln", prompt);
                Assert.DoesNotContain("A.slnx", prompt);
                Assert.DoesNotContain("Branch and PR target match", prompt);
            }
            return Task.FromResult(steps.Dequeue());
        }, default);
        Assert.Null(failure);
        Assert.DoesNotContain("Branch and PR target match", report);
        Assert.Equal("ok", File.ReadAllText(Path.Combine(root, "edit.txt")));
        Assert.Equal(2, calls.Count);
        Assert.Equal(["dotnet", "build", @".\Scout\Scout.sln", "-c", "Release"], calls[0]);
        Assert.Equal(["npm", "--prefix", @".\src\client", "run", "build"], calls[1]);
    }

    [Fact]
    public async Task Commit_Task_Discovers_And_Tests_Committed_Files_Without_Changing_A_Dirty_Source()
    {
        if (!OperatingSystem.IsWindows()) return;
        var repo = Directory.CreateDirectory(Path.Combine(_root, "service")).FullName;
        var web = Directory.CreateDirectory(Path.Combine(repo, "Scout", "frontpage")).FullName;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;
        Task<string> Git(params string[] args) => GitTestDirectory.RunAsync(repo, ct, args);
        await Git("init", "-b", "fix");
        await Git("config", "user.email", "test@example.invalid");
        await Git("config", "user.name", "Fixture");
        await Git("remote", "add", "origin", "https://github.com/example/service.git");
        await Git("commit", "--allow-empty", "--no-gpg-sign", "-m",
            "Remote base\n\nCo-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>");
        await Git("update-ref", "refs/remotes/origin/fix", await Git("rev-parse", "HEAD"));
        await File.WriteAllTextAsync(Path.Combine(repo, ".gitignore"), "node_modules/\n", ct);
        await File.WriteAllTextAsync(Path.Combine(repo, "version.txt"), "base", ct);
        await File.WriteAllTextAsync(Path.Combine(repo, "generated.txt"), "original", ct);
        await File.WriteAllBytesAsync(Path.Combine(repo, "configs.zip"), [0, 1, 2], ct);
        await File.WriteAllTextAsync(Path.Combine(web, "package.json"), """{"scripts":{"test":"node check.cjs"}}""", ct);
        await File.WriteAllTextAsync(Path.Combine(web, "check.cjs"), """
            const fs = require('node:fs');
            if (process.env.CI !== 'true' || fs.readFileSync('../../version.txt', 'utf8') !== 'upgrade' ||
                fs.readFileSync('node_modules/dependency.txt', 'utf8') !== 'installed') process.exit(1);
            fs.writeFileSync('node_modules/dependency.txt', 'modified');
            fs.writeFileSync('../../generated.txt', 'generated');
            fs.writeFileSync('../../configs.zip', Buffer.from([0, 2, 3]));
            fs.writeFileSync('../../output.txt', 'untracked');
            """, ct);
        await Git("add", ".");
        await Git("commit", "--no-gpg-sign", "-m", "Fixture\n\nCo-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>");
        var parent = await Git("rev-parse", "HEAD");
        await Git("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/fix");
        var modules = Directory.CreateDirectory(Path.Combine(web, "node_modules")).FullName;
        await File.WriteAllTextAsync(Path.Combine(modules, "dependency.txt"), "installed", ct);
        await File.WriteAllTextAsync(Path.Combine(repo, "version.txt"), "staged", ct);
        await Git("add", "version.txt");
        await File.WriteAllTextAsync(Path.Combine(repo, "version.txt"), "unstaged", ct);
        await File.WriteAllTextAsync(Path.Combine(repo, "private.txt"), "local", ct);
        await File.WriteAllTextAsync(Path.Combine(web, "package.json"), "local invalid manifest", ct);
        var before = await Git("status", "--porcelain");
        var worktrees = await Git("worktree", "list", "--porcelain");
        var discovery = new WorkspaceDiscovery(true, true);
        var actions = RunnerActions.WorkspaceActions(true, true, true);
        var profile = new RunnerProfile("local_pc", ["demo"], true, true, "Windows", "test", true, true,
            "workspace", actions, Repositories: await discovery.ScanAsync(_root, actions, ct), DiscoverRepositories: true);
        var job = _job with { Tools = ["fs_read", "fs_write", "git_read", "run_tests", "git_commit", "git_push", "create_pr"],
            Repositories = ["service"], RepositoryBinding = profile.Binding(["service"]) };
        var branch = $"agentteam/{job.Attempt.RunId}-service";
        var isolated = new IsolatedWorkspace(_root, Path.Combine(_root, "data"));
        await using (isolated)
        {
            var policy = await discovery.ResolveAsync(_root, profile, ["service"], true, ct, isolated);
            const string title = "Upgrade the service version";
            var summary = "Update `version.txt` to select the new service build.\n\n" + new string('x', 512);
            var steps = new Queue<string>([
                """{"action":"git_read"}""",
                """{"action":"fs_write","edit":{"path":"version.txt","oldText":"base","newText":"upgrade"}}""",
                """{"action":"run_tests"}""",
                """{"action":"git_read"}""",
                """{"action":"git_commit"}""",
                """{"action":"git_push"}""",
                JsonSerializer.Serialize(new { action = "create_pr", pullRequest = new { title, description = summary } }),
                """{"action":"finish","report":"Done"}"""
            ]);
            var approvals = new List<string>();
            string? published = null;
            async Task<ActionResult> Run(string path, string tool, string[] args, CancellationToken token, CommandOptions options)
            {
                if (tool == "git" && args.Contains("push"))
                {
                    Assert.Equal("git_push", approvals.Last());
                    published = await Git("rev-parse", branch);
                    Assert.Contains($"{published}:refs/heads/{branch}", args);
                    return new(0, "");
                }
                if (tool == "gh")
                {
                    Assert.Equal("create_pr", approvals.Last());
                    Assert.NotNull(published);
                    if (!args.Contains("repos/example/service/pulls")) return new(0, published);
                    Assert.Contains("base=fix", args);
                    Assert.Contains($"head={branch}", args);
                    Assert.Contains($"title={title}", args);
                    var body = Assert.Single(args, a => a.StartsWith("body="));
                    Assert.StartsWith($"body=## Summary\n\n{summary}", body);
                    Assert.Contains("## Review scope", body);
                    Assert.Contains("`origin/fix`", body);
                    Assert.EndsWith("## Validation\n\n- Tests passed.", body);
                    Assert.DoesNotContain("Build passed", body);
                    Assert.DoesNotContain("private.txt", body);
                    return new(0, "42");
                }
                return await isolated.Run(path, tool, args, token, options);
            }
            var broker = new DevelopmentBroker(job, _root, policy, Run, (approval, _) =>
            {
                approvals.Add(approval.Tool);
                Assert.Equal("service", approval.Repository);
                if (approval.Tool == "git_commit") Assert.Contains(parent, approval.Description);
                if (approval.Tool == "create_pr")
                {
                    Assert.Contains(title, approval.Description);
                    Assert.Contains("Update `version.txt`", approval.Description);
                    Assert.DoesNotContain(approval.Description, char.IsControl);
                    Assert.Equal(ActionRequest.MaxDescriptionLength, approval.Description.Length);
                    Assert.EndsWith("Review full PR text in the runner console.", approval.Description);
                }
                return Task.CompletedTask;
            }, (_, _) => Task.CompletedTask, isolated);
            var (report, failure) = await broker.RunAsync((path, prompt, _) =>
            {
                Assert.True(WorkspaceFiles.Within(isolated.Root, path));
                Assert.False(File.Exists(Path.Combine(path, "private.txt")));
                Assert.Contains("Source branch: fix. PR base: fix.", prompt);
                if (steps.Count == 7) Assert.Contains("No local changes.", prompt);
                if (steps.Count == 4)
                {
                    Assert.Equal("generated", File.ReadAllText(Path.Combine(path, "generated.txt")));
                    Assert.Contains("Do not restore", prompt);
                    var review = prompt[prompt.IndexOf("Proposed commit (", StringComparison.Ordinal)..];
                    var parts = review.Split("Excluded working changes");
                    Assert.Equal(2, parts.Length);
                    Assert.Contains(@"1\t1\tversion.txt", parts[0]);
                    Assert.DoesNotContain("configs.zip", parts[0]);
                    Assert.Contains(@"-\t-\tconfigs.zip", parts[1]);
                    Assert.Contains("generated.txt", parts[1]);
                    Assert.Contains("output.txt", parts[1]);
                    Assert.DoesNotContain("version.txt", parts[1]);
                }
                if (steps.Count == 2)
                {
                    Assert.Contains("\"pullRequest\"", prompt);
                    Assert.Contains("version.txt", prompt);
                    Assert.Contains("Comparison with the cached target", prompt);
                    Assert.DoesNotContain("private.txt", prompt);
                }
                return Task.FromResult(steps.Dequeue());
            }, ct);
            Assert.Null(failure);
            Assert.Equal(["git_commit", "git_push", "create_pr"], approvals);
            Assert.Contains("https://github.com/example/service/pull/42", report);
            Assert.Contains("run_tests: exit 0", report);
            Assert.DoesNotContain(isolated.Root, report);
        }
        Assert.False(Directory.Exists(isolated.Root));
        Assert.Equal(parent, await Git("rev-parse", branch + "^"));
        Assert.Equal("version.txt", await Git("diff", "--name-only", parent, branch));
        Assert.Equal("upgrade", await Git("show", $"{branch}:version.txt"));
        Assert.Equal("fix", await Git("branch", "--show-current"));
        Assert.Equal(before, await Git("status", "--porcelain"));
        Assert.Equal("staged", await Git("show", ":version.txt"));
        Assert.Equal("unstaged", File.ReadAllText(Path.Combine(repo, "version.txt")));
        Assert.Equal("installed", File.ReadAllText(Path.Combine(modules, "dependency.txt")));
        Assert.Equal(worktrees, await Git("worktree", "list", "--porcelain"));
    }

    [Fact]
    public async Task Commit_Review_Identifies_New_Files_Without_Staging_Or_Expanding_Generated_Paths()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        await GitTestDirectory.RunAsync(_root, ct, "init", "-b", "main");
        await GitTestDirectory.RunAsync(_root, ct, "-c", "user.name=Fixture", "-c", "user.email=test@example.invalid",
            "commit", "--allow-empty", "--no-gpg-sign", "-m", "Fixture\n\nCo-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>");
        await using var isolated = new IsolatedWorkspace(_root, Path.Combine(_root, "data"));
        var checkout = await isolated.PrepareAsync(_root, "service", ct);
        var git = new GitActions(_root, _job.Attempt.RunId, new("local", Git: ["git_read", "git_commit"]),
            isolated.Run, (_, _, _) => throw new Exception("Unexpected approval"), (_, _) => Task.CompletedTask, isolated: checkout);
        const string name = "docs/r\u00e9sum\u00e9 notes.txt";
        var edit = await WorkspaceFiles.EditAsync(checkout.Path, new(name, "", "notes"), ct);
        var output = Path.Combine(checkout.Path, "artifacts");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "output.txt"), "generated");
        var review = (await git.ExecuteAsync("git_read", [edit], ct)).Split("Excluded working changes");
        Assert.Equal(2, review.Length);
        Assert.Contains($"new\t{name}", review[0]);
        Assert.Contains("new\tartifacts/output.txt", review[1]);
        Assert.Empty(await GitTestDirectory.RunAsync(checkout.Path, ct, "diff", "--cached", "--name-only"));

        for (var i = 0; i < 100; i++)
            File.WriteAllText(Path.Combine(output, $"{i}-{new string('x', 90)}.txt"), "generated");
        var large = await git.ExecuteAsync("git_read", [edit], ct);
        Assert.Contains("truncated", large);
        Assert.Contains(name, large);

        var path = Path.Combine(checkout.Path, edit);
        File.Delete(path);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "generated.txt"), "not an edit");
        await Assert.ThrowsAsync<ActionDeniedException>(() => git.ExecuteAsync("git_commit", [edit], ct));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 4500)]
    [InlineData(true, 0)]
    public async Task Isolated_Cleanup_Only_Removes_Empty_Checkouts_After_Git_Unregisters_Them(bool unexpectedFile, int holdMilliseconds)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        Task<string> Git(params string[] args) => GitTestDirectory.RunAsync(_root, ct, args);
        await Git("init", "-b", "main");
        await Git("-c", "user.name=Fixture", "-c", "user.email=test@example.invalid", "commit", "--no-gpg-sign",
            "--allow-empty", "-m", "Fixture\n\nCo-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>");
        var before = await Git("worktree", "list", "--porcelain");
        var isolated = new IsolatedWorkspace(_root, Path.Combine(_root, "data"));
        try
        {
            var checkout = await isolated.PrepareAsync(_root, "service", ct);
            var registration = Assert.Single(Directory.EnumerateDirectories(Path.Combine(_root, ".git", "worktrees")));
            var marker = Path.Combine(checkout.Path, "unexpected.txt");
            Task cleanup;
            using (GitTestDirectory.HoldDirectory(checkout.Path))
            {
                cleanup = isolated.DisposeAsync().AsTask();
                while (Directory.Exists(registration) && !cleanup.IsCompleted) await Task.Delay(20, ct);
                Assert.False(Directory.Exists(registration));
                Assert.Empty(Directory.EnumerateFileSystemEntries(checkout.Path));
                if (unexpectedFile) File.WriteAllText(marker, "keep");
                await Task.Delay(holdMilliseconds, ct);
            }
            if (unexpectedFile)
            {
                await Assert.ThrowsAsync<ActionDeniedException>(() => cleanup);
                Assert.Equal("keep", File.ReadAllText(marker));
            }
            else
            {
                await cleanup;
                Assert.False(Directory.Exists(isolated.Root));
            }
            Assert.Equal(before, await Git("worktree", "list", "--porcelain"));
        }
        finally { if (Directory.Exists(isolated.Root)) GitTestDirectory.Delete(isolated.Root); }
    }

    [Fact]
    public async Task Isolated_Cleanup_Retries_A_Busy_Temporary_Root()
    {
        if (!OperatingSystem.IsWindows()) return;
        var isolated = new IsolatedWorkspace(_root, Path.Combine(_root, "data"));
        try
        {
            Task cleanup;
            using (GitTestDirectory.HoldDirectory(isolated.Root)) cleanup = isolated.DisposeAsync().AsTask();
            await cleanup;
            Assert.False(Directory.Exists(isolated.Root));
        }
        finally { if (Directory.Exists(isolated.Root)) Directory.Delete(isolated.Root); }
    }

    [Fact]
    public async Task Group_Setup_Failure_Cleans_Earlier_Worktrees_Without_Following_Linked_Dependencies()
    {
        if (!OperatingSystem.IsWindows()) return;
        var workspace = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        var outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        await File.WriteAllTextAsync(Path.Combine(outside, "keep.txt"), "original");
        var policies = new Dictionary<string, ExecutionPolicy>();
        var originals = new Dictionary<string, string>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;
        Task<string> Git(string path, params string[] args) => GitTestDirectory.RunAsync(path, ct, args);
        foreach (var alias in new[] { "api", "web" })
        {
            var repo = Directory.CreateDirectory(Path.Combine(workspace, alias)).FullName;
            await Git(repo, "init", "-b", "main");
            await Git(repo, "remote", "add", "origin", $"https://github.com/example/{alias}.git");
            await File.WriteAllTextAsync(Path.Combine(repo, "package.json"), "{}");
            await Git(repo, "add", "package.json");
            await Git(repo, "-c", "user.name=Fixture", "-c", "user.email=test@example.invalid", "commit", "--no-gpg-sign",
                "-m", "Fixture\n\nCo-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>");
            originals[repo] = await Git(repo, "worktree", "list", "--porcelain");
            policies[alias] = new(alias, [new("run_tests", ["npm", "test"])], ["git_commit"], $"example/{alias}");
        }
        var link = Path.Combine(workspace, "web", "node_modules");
        var junction = await ActionProcess.RunAsync(workspace, "powershell",
            ["-NoProfile", "-NonInteractive", "-Command",
                $"New-Item -ItemType Junction -Path '{link.Replace("'", "''")}' -Target '{outside.Replace("'", "''")}' -ErrorAction Stop"], ct);
        Assert.True(junction.ExitCode == 0, junction.Output);
        try
        {
            var isolated = new IsolatedWorkspace(workspace, Path.Combine(_root, "data"));
            await using (isolated)
            {
                var job = _job with { Tools = ["fs_read", "fs_write", "git_commit", "run_tests"], Repositories = ["api", "web"] };
                var broker = new DevelopmentBroker(job, workspace, new("group", Repositories: policies), isolated.Run,
                    (_, _) => throw new Exception("Unexpected approval"), (_, _) => Task.CompletedTask, isolated);
                var error = await Assert.ThrowsAsync<ActionDeniedException>(() =>
                    broker.RunAsync((_, _, _) => throw new Exception("Unexpected Copilot turn"), ct));
                Assert.Contains("linked npm dependencies", error.Message);
            }
            Assert.False(Directory.Exists(isolated.Root));
            foreach (var (repo, original) in originals)
                Assert.Equal(original, await Git(repo, "worktree", "list", "--porcelain"));
            Assert.Equal("original", File.ReadAllText(Path.Combine(outside, "keep.txt")));
        }
        finally { Directory.Delete(link); }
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
        var job = _job with { Tools = [.. _job.Tools, "git_read", "run_lint"], Repositories = ["api", "web"] };
        var approvals = new List<ActionRequest>();
        var checks = new List<(string, string)>();
        Task<ActionResult> Run(string dir, string tool, string[] args, CancellationToken ct, CommandOptions options)
        {
            Assert.Contains(dir, new[] { a, b });
            if (tool == "git")
                return Task.FromResult(new ActionResult(0, args.Contains("get-url") ? $"https://github.com/example/{Path.GetFileName(dir)}.git" : ""));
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
            (a, """{"action":"git_read"}"""),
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
        var (report, failure) = await Broker(job).RunAsync((path, prompt, _) =>
        {
            var step = steps.Dequeue();
            Assert.Equal(step.Path, path);
            if (steps.Count == 9) Assert.Contains("No local changes.", prompt);
            if (steps.Count == 6) Assert.Contains("Use new API", prompt);
            if (steps.Count == 2) Assert.Contains("Before finishing", prompt);
            return Task.FromResult(step.Reply);
        }, default);
        Assert.Equal([(a, "pwsh"), (b, "node"), (b, "npm"), (a, "dotnet")], checks);
        Assert.Null(failure);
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
        var draft = new PullRequestDraft("[Service] Document the new endpoint",
            "## Summary\n\nDescribe the `status` endpoint in new.txt.\n\n## Validation\n\nNo registered checks were run.");
        var approvals = new List<string>();
        var calls = new List<string>();
        Task<ActionResult> Run(string workspace, string tool, string[] args, CancellationToken ct, CommandOptions options)
        {
            if (tool == "az")
            {
                Assert.Equal("create_pr", approvals.Last());
                Assert.Equal(["repos", "pr", "create", "--detect", "false", "--organization", "https://dev.azure.com/example",
                    "--project", "team", "--repository", "service", "--source-branch", branch, "--target-branch", "master",
                    "--title", draft.Title, "--description", draft.Description, "--query", "pullRequestId", "-o", "tsv"], args);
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
            (tool, text, _) =>
            {
                if (tool == "create_pr")
                {
                    Assert.Contains(draft.Title, text);
                    Assert.Contains(draft.Description, text);
                }
                approvals.Add(tool);
                return Task.CompletedTask;
            }, (_, _) => Task.CompletedTask, "api");
        await git.ExecuteAsync("git_commit", ["new.txt"], default);
        origin = url + "-changed";
        await Assert.ThrowsAsync<ActionDeniedException>(() => git.ExecuteAsync("git_push", [], default));
        Assert.Empty(calls);
        origin = url;
        await git.ExecuteAsync("git_push", [], default);
        await Assert.ThrowsAsync<ActionDeniedException>(() => git.ExecuteAsync("create_pr", [], default, draft));
        Assert.Equal(["push"], calls);
        remote = commit;
        Assert.Equal($"Created {url}/pullrequest/42", await git.ExecuteAsync("create_pr", [], default, draft));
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
        var draft = new PullRequestDraft("Add release notes", "Document the new release in `new.txt`.");
        string? commit = null;
        Task<ActionResult> Run(string workspace, string tool, string[] args, CancellationToken ct, CommandOptions options)
        {
            if (tool == "git" && !args.Contains("push")) return ActionProcess.RunAsync(workspace, tool, args, ct, options);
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
                Assert.Contains($"title={draft.Title}", args);
                Assert.Contains($"body={draft.Description}", args);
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
        Assert.Contains("/pull/123", await git.ExecuteAsync("create_pr", [], default, draft));
        Assert.Contains("456 succeeded", await git.ExecuteAsync("deploy", [], default));
        Assert.Equal(policy.Git, approvals);
    }

    public void Dispose() => GitTestDirectory.Delete(_root);
}

internal static class GitTestDirectory
{
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static SafeFileHandle HoldDirectory(string path)
    {
        const uint fileListDirectory = 0x00000001;
        const uint fileFlagBackupSemantics = 0x02000000;
        var handle = CreateFileW(path, fileListDirectory, FileShare.ReadWrite, 0, FileMode.Open, fileFlagBackupSemantics, 0);
        Assert.False(handle.IsInvalid, $"Could not hold directory: {Marshal.GetLastPInvokeError()}");
        return handle;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        FileMode mode, uint flags, nint template);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static async Task<string> RunAsync(string repo, CancellationToken ct, params string[] args)
    {
        var result = await ActionProcess.RunAsync(repo, "git", ["-C", repo, .. args], ct);
        Assert.True(result.ExitCode == 0, result.Output);
        return result.Output;
    }

    internal static void Delete(string root)
    {
        foreach (var file in Directory.EnumerateFiles(root, "*", new EnumerationOptions
                 { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            if (File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(root, recursive: true);
    }
}
