using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentTeam.Core.Models;
using AgentTeam.Core.Options;
using AgentTeam.Infrastructure.Local;
using AgentTeam.Infrastructure.Local.Runners;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

[assembly: SupportedOSPlatform("windows")]

namespace AgentTeam.Runner;

internal sealed record Registration(Uri Api, string Type, Dictionary<string, string> Workspaces,
    bool AllowRead, int Slots, int TimeoutMinutes, DeviceGrant Grant,
    bool AllowWrite = false, ExecutionPolicy? Policy = null, WorkspaceDiscovery? Discovery = null,
    bool Delegated = false, bool ShareReports = false, bool WorkCenter = false, bool AllMcpReads = false)
{
    public RunnerProfile Profile()
    {
        var exe = LocalPcRuntimeAdapter.FindAgency();
        if (exe != null && (Policy?.Repositories != null || Discovery != null) && WorkspaceFiles.Within(Workspaces.Values.Single(), exe))
            throw new ArgumentException("Install Agency outside the repository group and check PATH.");
        var version = exe == null ? null : FileVersionInfo.GetVersionInfo(exe).FileVersion;
        if (Delegated)
            return new RunnerProfile(Type, [.. Workspaces.Keys], false, ShareReports,
                $"Windows {RuntimeInformation.OSArchitecture}", version ?? (exe == null ? "missing" : "installed"),
                exe != null && Workspaces.Values.All(Directory.Exists)).AsDelegated(ShareReports, WorkCenter);
        var actions = Discovery == null ? Policy?.Actions() :
            RunnerActions.WorkspaceActions(Discovery.Checks, AllowWrite, Discovery.Publish);
        var dependencies = Discovery == null ? Policy?.CheckTools(Workspaces.Values.Single(), ActionProcess.Find) :
            RunnerActions.WorkspaceTools(actions!).Select(tool => new RunnerDependency(tool,
                ActionProcess.Find(tool, Workspaces.Values.Single()) == null ? "missing" : "found")).ToArray();
        return new(Type, [.. Workspaces.Keys], AllowRead, ShareReports: true,
            $"Windows {RuntimeInformation.OSArchitecture}", version ?? (exe == null ? "missing" : "installed"),
            exe != null && Workspaces.Values.All(Directory.Exists) &&
            (dependencies == null || dependencies.All(d => d.Status == "found" || Discovery != null && d.Name != "git")),
            AllowWrite, Discovery == null ? Policy?.Name : "workspace", actions, dependencies,
            Discovery == null ? Policy?.Grants() : [], Discovery != null, ManagedTools: []);
    }
}

internal static class Program
{
    private const string Usage = """
        agentteam-runner check DIRECTORY [PROFILE_FILE]
        agentteam-runner check DIRECTORY --git [--checks] [--publish] [--overrides=FILE]
        agentteam-runner pair https://HOST/api local_pc|devbox ALIAS DIRECTORY [--mode=delegated|managed] [--slots=N] [--timeout=N]
        Local PC defaults to delegated ACP: one slot, local Copilot permissions, local reports. Other types default to managed.
        Use --mode=delegated --work-center for verified routine operations, redacted approvals and optional hosted reports.
        Classic --mode=delegated --share-reports permits redacted workspace reports only. Both require agent opt-in for uploads.
        agentteam-runner delegate [--share-reports | --work-center]  (after changing a stopped device in Execution Environments)
        agentteam-runner mcp-reads all|standard
        Stopped Work Center runner only. Trust verified read-only calls from all local MCP integrations, or restore standard checks.
        Managed only: [--read] [--write] [--checks | --profile=FILE]. Registered workspace reports are shared.
        For automatic child checkout discovery add --git instead of --profile. --write enables approved commits.
        Add --publish with --git --write for approved pushes and PRs. Optional --overrides=FILE stays outside the workspace.
        agentteam-runner overrides set FILE
        Stop the paired discovery runner first. This replaces the overrides file path without changing permissions.
        Writes and actions require --read, one slot and a dedicated checkout or workspace. Trust discovered checkouts after pairing.
        --checks detects .NET and npm checks. Commands run directly as the signed-in user.
        agentteam-runner workspace add ALIAS DIRECTORY | workspace remove ALIAS
        agentteam-runner inspect FILE
        Start trusted stdio servers to list available tools and inspect local skill roots. No tools are called.
        agentteam-runner status | run [--protocol=acp|jsonl] [--capabilities=FILE | --restricted] | forget
        ACP is the default. Select JSONL explicitly for compatibility; work is never replayed automatically.
        Managed Local PC: only explicitly configured and agent-granted skills and MCPs. Writes require approval.
        Without a file, with --restricted or on Dev Box, no skills or MCP tools are enabled.
        """;

    public static Task<int> Main(string[] args) => RunAsync(args,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgentTeam", "Runner"));

    internal static async Task<int> RunAsync(string[] args, string runnerData)
    {
        if (args is [] or ["--help"]) { Console.WriteLine(Usage); return 0; }
        if (!OperatingSystem.IsWindows()) { Console.Error.WriteLine("Windows is required."); return 1; }
        var config = Path.Combine(runnerData, "device.bin");
        using var stop = new CancellationTokenSource();
        void OnCancel(object? sender, ConsoleCancelEventArgs e) { e.Cancel = true; stop.Cancel(); }
        Console.CancelKeyPress += OnCancel;
        try
        {
            if (args is ["--acp-bridge", var gateway])
            {
                await CapabilityGateway.RelayAsync(gateway, stop.Token);
                return 0;
            }
            var acp = true;
            if (args is ["run", ..] && args.Any(a => a.StartsWith("--protocol=", StringComparison.Ordinal)))
            {
                var protocols = args.Where(a => a.StartsWith("--protocol=", StringComparison.Ordinal)).ToArray();
                if (protocols is not ["--protocol=acp" or "--protocol=jsonl"]) throw new ArgumentException(Usage);
                acp = protocols[0] == "--protocol=acp";
                args = args.Where(a => a != protocols[0]).ToArray();
            }
            if (args is ["--native-check", var checkRoot, var executionRoot, var checkout, var tool, .. var arguments])
                return ActionProcess.RunNativeCheck(checkRoot, executionRoot, checkout, tool, arguments);
            if (args is ["check", var parent, .. var flags] && flags.Contains("--git"))
            {
                if (flags.Any(f => f is not ("--git" or "--checks" or "--publish") && !f.StartsWith("--overrides=", StringComparison.Ordinal)))
                    throw new ArgumentException(Usage);
                var discovery = DiscoveryOptions(flags);
                var root = Path.GetFullPath(parent);
                WorkspaceFiles.CheckRoot(root, runnerData, discovery.Overrides);
                var preview = new Registration(new Uri("https://localhost/"), "local_pc", new() { ["preview"] = root },
                    true, 1, 30, new("", "", ""), true, Discovery: discovery);
                return await PreviewDiscoveryAsync(preview, stop.Token) ? 0 : 1;
            }
            if (args is ["check", var source, ..] && args.Length is 2 or 3)
            {
                if (args.Length == 3 && args[2].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException(Usage);
                var workspace = Path.GetFullPath(source);
                var file = args.Length == 3 ? Path.GetFullPath(args[2]) : null;
                WorkspaceFiles.CheckRoot(workspace, runnerData, file);
                var policy = file == null ? ExecutionPolicy.DetectChecks(workspace) : await ExecutionPolicy.LoadAsync(file, workspace, stop.Token);
                var checks = policy.CheckTools(workspace, ActionProcess.Find);
                var agency = LocalPcRuntimeAdapter.FindAgency() is { } exe &&
                    (policy.Repositories == null || !WorkspaceFiles.Within(workspace, exe));
                Console.WriteLine(agency ? "Agency: found" : "Agency: missing on PATH");
                ShowCommands(policy, workspace);
                ShowDependencies(checks);
                if (!agency || checks.Any(d => d.Status != "found")) return 1;
                await VerifyAzureDevOpsAsync(workspace, checks, stop.Token);
                return 0;
            }
            Directory.CreateDirectory(runnerData);
            using var mutex = args is ["status"] ? null :
                new FileStream(Path.Combine(runnerData, "runner.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 512 * 1024 };
            if (args is ["pair", var url, var type, var alias, var directory, .. var options])
            {
                if (File.Exists(config)) throw new InvalidOperationException("Already paired. Revoke and forget the previous registration first.");
                if (!Uri.TryCreate(url, UriKind.Absolute, out var api) || api.Scheme != "https" || api.UserInfo != "" ||
                    api.AbsolutePath.TrimEnd('/') != "/api" || api.Query != "" || api.Fragment != "" || type is not ("local_pc" or "devbox"))
                    throw new ArgumentException(Usage);
                var slots = 1;
                var timeout = 30;
                string? profileFile = null;
                foreach (var flag in options)
                {
                    if (flag is "--mode=managed" or "--mode=delegated") continue;
                    if (flag is "--read" or "--write" or "--share-reports" or "--work-center" or "--checks" or "--git" or "--publish" ||
                        flag.StartsWith("--overrides=", StringComparison.Ordinal)) continue;
                    if (flag.StartsWith("--profile=", StringComparison.Ordinal) && flag.Length > 10 && profileFile == null)
                    {
                        profileFile = Path.GetFullPath(flag[10..]);
                        continue;
                    }
                    if (flag.StartsWith("--slots=") && int.TryParse(flag[8..], out slots) && slots is >= 1 and <= 4) continue;
                    if (flag.StartsWith("--timeout=") && int.TryParse(flag[10..], out timeout) && timeout is >= 1 and <= 120) continue;
                    throw new ArgumentException(Usage);
                }
                var writable = options.Contains("--write");
                var delegated = DelegatedPairing(type, options, slots);
                if (delegated) WorkspaceFiles.CheckRoot(Path.GetFullPath(directory), runnerData, null);
                var detect = options.Contains("--checks");
                var discovery = options.Contains("--git") ? DiscoveryOptions(options) : null;
                if (discovery == null && options.Any(o => o == "--publish" || o.StartsWith("--overrides=", StringComparison.Ordinal)) ||
                    discovery != null && (profileFile != null || discovery.Publish && !writable))
                    throw new ArgumentException("Use --git without --profile for discovery. --publish requires --git and --write.");
                if (detect && profileFile != null) throw new ArgumentException("Choose either --checks or --profile, not both.");
                if (writable || detect || profileFile != null || discovery != null)
                {
                    if (slots != 1 || !options.Contains("--read")) throw new ArgumentException(Usage);
                    WorkspaceFiles.CheckRoot(Path.GetFullPath(directory), runnerData, profileFile ?? discovery?.Overrides);
                    discovery?.ValidateOverrides(Path.GetFullPath(directory));
                }
                var policy = detect && discovery == null ? ExecutionPolicy.DetectChecks(Path.GetFullPath(directory))
                    : profileFile == null ? null : await ExecutionPolicy.LoadAsync(profileFile, Path.GetFullPath(directory), stop.Token);
                var registration = new Registration(new Uri(api.GetLeftPart(UriPartial.Authority) + "/api/"), type,
                    new(), options.Contains("--read"), slots, timeout, new("", "", ""),
                    writable, policy, discovery, delegated, options.Contains("--share-reports") || options.Contains("--work-center"),
                    options.Contains("--work-center"));
                AddWorkspace(registration, alias, directory);
                var pairingProfile = registration.Profile();
                if (!RunnerActions.HasPrerequisites(pairingProfile.Tools()))
                    throw new ArgumentException("Publishing requires --write and grants in order: git_commit, git_push, create_pr.");
                client.BaseAddress = registration.Api;
                Console.WriteLine($"Pair with {registration.Api} as {type}. Use only an approved API.");
                ShowPolicy(registration, pairingProfile);
                if (pairingProfile.Dependencies?.Any(d => d.Status == "missing" && (discovery == null || d.Name == "git")) == true)
                    throw new ArgumentException("Install the missing profile tools on this device and reopen PowerShell before pairing.");
                if (discovery == null) await VerifyAzureDevOpsAsync(Path.GetFullPath(directory), pairingProfile.Dependencies ?? [], stop.Token);
                Console.Write("One-time code (hidden): ");
                var code = new StringBuilder();
                while (Console.ReadKey(true) is var key && key.Key != ConsoleKey.Enter)
                {
                    if (key.Key == ConsoleKey.Backspace && code.Length > 0) code.Length--;
                    else if (Uri.IsHexDigit(key.KeyChar) && code.Length < 32) code.Append(char.ToUpperInvariant(key.KeyChar));
                }
                Console.WriteLine();
                if (code.Length != 32) throw new ArgumentException("Expected 32 hexadecimal digits.");
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Pair", code.ToString());
                using var response = await client.PostAsJsonAsync("runner/pair", pairingProfile, stop.Token);
                response.EnsureSuccessStatusCode();
                var grant = await response.Content.ReadFromJsonAsync<DeviceGrant>(stop.Token);
                if (grant is null || !Regex.IsMatch(grant.RuntimeId, @"\Adevice-[A-F0-9]{64}\z") ||
                    grant.Fingerprint != Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(grant.Token))))
                    throw new InvalidDataException("Invalid runner grant.");
                Write(config, registration with { Grant = grant });
                Console.WriteLine($"Compare this fingerprint before approving in Execution Environments:\n{grant.Fingerprint}\nThen start agentteam-runner run.");
                return 0;
            }
            if (args is ["inspect", var manifest])
            {
                var roots = File.Exists(config) ? Read<Registration>(config).Workspaces.Values.AsEnumerable() : [];
                var preview = await ManagedCatalog.LoadAsync(Path.GetFullPath(manifest), roots, true, stop.Token);
                Console.WriteLine($"{preview.Grants.Length} available grants. Scratch reports: {preview.ScratchReportDays} days.");
                return 0;
            }
            if (!File.Exists(config)) throw new InvalidOperationException("Not paired.\n" + Usage);
            if (args is ["forget"])
            {
                File.Delete(config);
                Console.WriteLine("Removed local registration. Revoke it in Execution Environments as well.");
                return 0;
            }
            Registration device;
            try { device = Read<Registration>(config); }
            catch (JsonException ex)
            {
                throw new InvalidOperationException("Incompatible registration. Revoke it, run forget, then pair again with the new permissions.", ex);
            }
            if (!device.Delegated) device.Policy?.Validate();
            if (device.Delegated && args[0] is "workspace" or "overrides")
                throw new ArgumentException("Delegated starting directories are pinned at pairing. Managed overrides do not apply.");
            switch (args)
            {
                case ["delegate"]:
                case ["delegate", "--share-reports"]:
                case ["delegate", "--work-center"]:
                    var workCenter = args is [_, "--work-center"];
                    if (device.Slots != 1 || device.WorkCenter || (device.Delegated ? !workCenter : device.Type != "local_pc") ||
                        Directory.EnumerateFiles(runnerData, device.Grant.RuntimeId + "-*.pending").Any())
                        throw new InvalidOperationException("Finish delivery and stop the single-slot runner. Only managed PCs or classic delegated runners can upgrade.");
                    foreach (var workspace in device.Workspaces.Values)
                        WorkspaceFiles.CheckRoot(workspace, runnerData, device.Discovery?.Overrides);
                    var upgrade = device with { Delegated = true, ShareReports = args.Length == 2, WorkCenter = workCenter };
                    var next = upgrade.Profile();
                    if (!next.Ready) throw new InvalidOperationException("Check Agency and registered directories before upgrading.");
                    ShowPolicy(upgrade, next);
                    client.BaseAddress = new Uri(device.Api, $"runner/{device.Grant.RuntimeId}/");
                    client.DefaultRequestHeaders.Authorization = new("Runner", device.Grant.Token);
                    using (var confirmation = await client.PostAsJsonAsync("pulse", new RunnerPulse(next with { Ready = false }, [], false), stop.Token))
                    {
                        if (!confirmation.IsSuccessStatusCode)
                            throw new InvalidOperationException($"Upgrade not confirmed ({confirmation.StatusCode}). Select delegated mode and matching report sharing in Execution Environments first.");
                    }
                    Write(config, upgrade);
                    Console.WriteLine("Registration upgraded in place. Start agentteam-runner run.");
                    break;
                case ["mcp-reads", "all" or "standard"]:
                    if (!device.Delegated || !device.WorkCenter)
                        throw new InvalidOperationException("Verified MCP reads require Work Center automation.");
                    if (Directory.EnumerateFiles(runnerData, device.Grant.RuntimeId + "-*.pending").Any())
                        throw new InvalidOperationException("Finish pending delivery before changing MCP read policy.");
                    var updatedReads = device with { AllMcpReads = args[1] == "all" };
                    Write(config, updatedReads);
                    ShowPolicy(updatedReads, updatedReads.Profile());
                    break;
                case ["status"]:
                    var profile = device.Profile();
                    Console.WriteLine($"{device.Api} {device.Type} | Agency: {profile.AgencyVersion} | Local prerequisites ready: {profile.Ready}");
                    Console.WriteLine($"Fingerprint: {device.Grant.Fingerprint}\nSlots: {device.Slots} | Timeout: {device.TimeoutMinutes} min");
                    ShowPolicy(device, profile);
                    foreach (var item in device.Workspaces) Console.WriteLine($"{item.Key}: {item.Value}");
                    if (!device.Delegated && device.Discovery != null && profile.Ready)
                    {
                        var workspace = device.Workspaces.Values.Single();
                        WorkspaceFiles.CheckRoot(workspace, runnerData, device.Discovery.Overrides);
                        ShowInventory(await device.Discovery.ScanAsync(workspace, profile.Actions!, stop.Token));
                    }
                    break;
                case ["overrides", "set", var file]:
                    if (Directory.EnumerateFiles(runnerData, device.Grant.RuntimeId + "-*.pending").Any())
                        throw new InvalidOperationException("Let the runner finish reporting pending work before changing overrides.");
                    var updated = await WithOverridesAsync(device, runnerData, file, stop.Token);
                    stop.Token.ThrowIfCancellationRequested();
                    Write(config, updated);
                    Console.WriteLine($"Overrides saved: {updated.Discovery!.Overrides}. Pairing and permissions unchanged.");
                    Console.WriteLine("Start the runner and review changed checkouts in Execution Environments. Recreate schedules pinned to changed checkouts.");
                    break;
                case ["workspace", "add", var name, var path]:
                    AddWorkspace(device, name, path);
                    Write(config, device);
                    break;
                case ["workspace", "remove", var removed]:
                    if (device.Workspaces.Count == 1 || !device.Workspaces.Remove(removed))
                        throw new ArgumentException("Select an existing alias and retain at least one workspace.");
                    Write(config, device);
                    break;
                case ["run"]:
                case ["run", "--restricted"]:
                case ["run", var flag] when flag.StartsWith("--capabilities=", StringComparison.Ordinal) && flag.Length > 15:
                    if (device.Delegated && (!acp || args.Length != 1))
                        throw new ArgumentException("Delegated mode requires ACP. Use run without managed capability flags.");
                    var catalog = new ManagedCatalog();
                    if (args.Length == 2 && args[1] != "--restricted")
                    {
                        if (device.Type != "local_pc") throw new ArgumentException("Managed capabilities require a Local PC runner.");
                        catalog = await ManagedCatalog.LoadAsync(Path.GetFullPath(args[1][15..]), device.Workspaces.Values, false, stop.Token);
                    }
                    client.BaseAddress = new Uri(device.Api, $"runner/{device.Grant.RuntimeId}/");
                    client.DefaultRequestHeaders.Authorization = new("Runner", device.Grant.Token);
                    var adapter = new LocalPcRuntimeAdapter(Options.Create(new RunnerOptions()),
                        Options.Create(new LocalResourceOptions()), NullLogger<LocalPcRuntimeAdapter>.Instance);
                    if (device.Delegated) ShowPolicy(device, device.Profile());
                    else Console.WriteLine($"{(acp ? "ACP" : "JSONL")}; {catalog.Grants.Length} managed capabilities; explicit agent grants required. Ambient tools disabled. Workspace reports shared.");
                    Console.WriteLine($"Connecting to {device.Api}. Private reports local for {catalog.ScratchReportDays} days. Press Ctrl+C to stop.");
                    await new Worker(device, client, runnerData, device.Profile, acp ? null : adapter.ExecutePairedAsync, catalog).RunAsync(stop.Token);
                    break;
                default: throw new ArgumentException(Usage);
            }
            return 0;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && args is not ["overrides", ..]) { return 0; }
        catch (HttpRequestException ex)
        {
            Console.Error.WriteLine($"Request failed ({ex.StatusCode}). Verify the HTTPS endpoint, pairing code, approval and device status.");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or
            UnauthorizedAccessException or CryptographicException or JsonException or OperationCanceledException or
            ModelContextProtocol.McpException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine(ex.Message);
        }
        finally { Console.CancelKeyPress -= OnCancel; }
        return 1;
    }

    internal static bool DelegatedPairing(string type, string[] options, int slots)
    {
        var delegated = options.Where(o => o.StartsWith("--mode=", StringComparison.Ordinal)).ToArray() switch
        {
            [] => type == "local_pc",
            ["--mode=delegated"] => true,
            ["--mode=managed"] => false,
            _ => throw new ArgumentException("Choose exactly one permission mode.")
        };
        if (options.Contains("--work-center") && (!options.Contains("--mode=delegated") || options.Contains("--share-reports")))
            throw new ArgumentException("Use --work-center with --mode=delegated, without --share-reports.");
        if (delegated && (slots != 1 || options.Any(o => o is not ("--mode=delegated" or "--share-reports" or "--work-center") &&
                !o.StartsWith("--slots=", StringComparison.Ordinal) && !o.StartsWith("--timeout=", StringComparison.Ordinal)) ||
            options.Contains("--share-reports") && !options.Contains("--mode=delegated")))
            throw new ArgumentException("Delegated pairing requires one slot and no managed flags. Specify --mode=delegated for shared reports, or --mode=managed for explicit grants.");
        return delegated;
    }

    private static async Task<Registration> WithOverridesAsync(Registration device, string runnerData, string file,
        CancellationToken ct)
    {
        if (device.Discovery == null || device.Policy != null)
            throw new InvalidOperationException("Overrides require a runner paired with --git for automatic discovery.");
        var workspace = device.Workspaces.Values.Single();
        var discovery = device.Discovery with { Overrides = Path.GetFullPath(file) };
        WorkspaceFiles.CheckRoot(workspace, runnerData, discovery.Overrides);
        var aliases = discovery.ValidateOverrides(workspace);
        var updated = device with { Discovery = discovery };
        if (aliases.Length == 0) return updated;

        // A misspelled alias must not silently leave the automatic test command in effect.
        var profile = updated.Profile();
        var inventory = await discovery.ScanAsync(workspace, profile.Actions!, ct);
        var missing = aliases.Except(inventory.Where(r => r.HasOverride).Select(r => r.Alias)).ToArray();
        if (missing.Length != 0)
            throw new ArgumentException($"Overrides must match discovered checkout names exactly: {string.Join(", ", missing)}.");
        var policy = await discovery.ResolveAsync(workspace, profile with { Repositories = inventory }, aliases, true, ct);
        ShowCommands(policy, workspace);
        return updated;
    }

    private static WorkspaceDiscovery DiscoveryOptions(string[] flags)
    {
        var overrides = flags.Where(f => f.StartsWith("--overrides=", StringComparison.Ordinal)).ToArray();
        if (overrides.Length > 1 || overrides is ["--overrides="]) throw new ArgumentException(Usage);
        return new(flags.Contains("--checks"), flags.Contains("--publish"),
            overrides.Length == 0 ? null : Path.GetFullPath(overrides[0]["--overrides=".Length..]));
    }

    internal static void ShowInventory(RunnerRepository[] repos)
    {
        Console.WriteLine($"Discovered {repos.Length} checkout(s). Review fingerprints in Execution Environments.");
        foreach (var repo in repos)
            Console.WriteLine($"{repo.Alias} ({repo.Provider}, base: {repo.BaseBranch ?? "unknown, PR disabled"}) fingerprint: {repo.Identity}");
    }

    private static async Task<bool> PreviewDiscoveryAsync(Registration device, CancellationToken ct)
    {
        var workspace = device.Workspaces.Values.Single();
        var profile = device.Profile();
        ShowPolicy(device, profile);
        if (!profile.Ready) throw new InvalidOperationException("Agency, Git and an accessible workspace are required.");
        var discovery = device.Discovery!;
        var repos = await discovery.ScanAsync(workspace, profile.Actions!, ct);
        ShowInventory(repos);
        if (repos.Length == 0) return true;
        profile = profile with { Repositories = repos };
        var policy = await discovery.ResolveAsync(workspace, profile, repos.Select(r => r.Alias).ToArray(), true, ct);
        ShowCommands(policy, workspace);
        var checks = policy.CheckTools(workspace, ActionProcess.Find);
        ShowDependencies(checks);
        if (checks.Any(d => d.Status != "found")) return false;
        await VerifyAzureDevOpsAsync(workspace, checks, ct);
        return true;
    }

    private static async Task VerifyAzureDevOpsAsync(string workspace, RunnerDependency[] checks, CancellationToken ct)
    {
        if (!checks.Any(d => d.Name == "az")) return;
        var result = await ActionProcess.RunAsync(workspace, "az",
            ["extension", "show", "--name", "azure-devops", "--query", "name", "-o", "tsv"], ct);
        if (result is not { ExitCode: 0, Output: "azure-devops" })
            throw new InvalidOperationException("Install the Azure CLI azure-devops extension before pairing.");
        Console.WriteLine("Azure DevOps extension: found. Verify your approved Git and Azure DevOps sign-ins separately.");
    }

    private static void ShowDependencies(RunnerDependency[] checks)
    {
        foreach (var check in checks)
        {
            var tool = check.Name switch { "gh" => "GitHub CLI (gh)", "git" => "Git", "az" => "Azure CLI (az)", _ => check.Name };
            var status = check.Status switch
            {
                "missing" => "missing on trusted PATH",
                "found" when check.Name == "gh" => "found; verify sign-in with gh auth status --hostname github.com",
                _ => check.Status
            };
            Console.WriteLine($"{tool}: {status}");
        }
    }

    private static void ShowCommands(ExecutionPolicy policy, string workspace)
    {
        if (policy.Commands is { Length: > 0 } || policy.Repositories != null)
            Console.WriteLine("Trusted checkout only: these commands can run project code with your Windows permissions. Granted checks run automatically.");
        if (policy.Repositories != null)
            Console.WriteLine("Only pair these repositories to a control plane approved for all of them. Aliases and approval details are shared.");
        IEnumerable<ExecutionPolicy> policies = policy.Repositories == null ? [policy] : policy.Repositories.Values;
        foreach (var repo in policies)
        {
            if (repo.Repository != null)
                Console.WriteLine($"{repo.Name}: {repo.Provider} {repo.Repository} | Base: {(repo.BaseBranch == "" ? "unknown (PR disabled)" : repo.BaseBranch)} | Environment: {repo.DeploymentEnvironment}");
            if (policy.Repositories != null && repo.Git?.Contains("git_commit") == true &&
                !File.Exists(Path.Combine(workspace, repo.Name, ".git", "index")))
                Console.WriteLine($"Warning: {repo.Name} has no Git index. Commit-enabled edits are blocked.");
            foreach (var command in repo.Commands ?? [])
                Console.WriteLine($"{command.Action}: {JsonSerializer.Serialize(command.Args)}");
        }
    }

    private static void ShowPolicy(Registration device, RunnerProfile profile)
    {
        if (profile.Delegated)
        {
            Console.WriteLine("Delegated ACP: all agents use local Copilot tools and account access. Starting directories are not sandboxes. Review permission requests in Work Center.");
            Console.WriteLine(profile.WorkCenter
                ? "Work Center: verified routine actions proceed automatically. Redacted approval previews are hosted. Redacted reports, including scratch, require agent opt-in."
                : profile.ShareReports ? "Workspace report upload requires agent opt-in. Scratch stays local." : "Reports stay local.");
            if (profile.WorkCenter)
                Console.WriteLine(device.AllMcpReads
                    ? "MCP reads: all local integrations, including future ones. Trust their read-only declarations when verified by Copilot. Commands and changes require review."
                    : "MCP reads: standard Azure Boards checks.");
            return;
        }
        Console.WriteLine($"Managed | Read: {device.AllowRead} | Workspace reports shared | Scratch reports local");
        Console.WriteLine($"Profile: {profile.ExecutionProfile ?? "default"} | Write: {device.AllowWrite}");
        if (device.Discovery != null)
            Console.WriteLine($"Overrides: {device.Discovery.Overrides ?? "(none)"}");
        if (profile.DiscoverRepositories)
            Console.WriteLine("Discovery shares checkout aliases, providers, default branches and fingerprints, not paths or URLs. Trust each checkout in Execution Environments. Native checks run as you. Only Git and Agency are required to start.");
        Console.WriteLine($"Available grants: {string.Join(", ", profile.Tools())}");
        ShowDependencies(profile.Dependencies ?? []);
        if (device.Policy != null) ShowCommands(device.Policy, device.Workspaces.Values.Single());
    }

    private static void AddWorkspace(Registration device, string name, string path)
    {
        if ((device.AllowWrite || device.Policy != null || device.Discovery != null) && device.Workspaces.Count > 0)
            throw new ArgumentException("Writes and actions are pinned to one workspace. Re-pair to change it.");
        var full = Path.GetFullPath(path);
        if (!RunnerActions.ValidAlias(name) || device.Workspaces.Count >= 16 ||
            device.Workspaces.Keys.Contains(name, StringComparer.OrdinalIgnoreCase) ||
            !Directory.Exists(full) || full == Path.GetPathRoot(full) || full.StartsWith(@"\\") ||
            File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint))
            throw new ArgumentException("Use a new short alphanumeric alias and an existing trusted local directory, not a drive root or link.");
        device.Workspaces.Add(name, full);
    }

    internal static T Read<T>(string path) => JsonSerializer.Deserialize<T>(
        ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser))
        ?? throw new InvalidDataException("Unreadable local registration or journal.");

    internal static void Write<T>(string path, T value)
    {
        var data = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(value), null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(path + ".tmp", data);
        File.Move(path + ".tmp", path, true);
    }
}
