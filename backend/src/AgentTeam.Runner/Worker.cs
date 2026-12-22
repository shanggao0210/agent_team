using System.ComponentModel;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using AgentTeam.Core.Models;
using AgentTeam.Infrastructure.Local.Runners;

namespace AgentTeam.Runner;

internal sealed class Worker(Registration device, HttpClient client, string root, Func<RunnerProfile> getProfile,
    Func<RunnerJob, string, bool, Action<RunnerNote>, string?, CancellationToken, Task<string>> execute)
{
    private sealed class Active(CancellationToken stop) : IDisposable
    {
        public readonly CancellationTokenSource Lease = CancellationTokenSource.CreateLinkedTokenSource(stop);
        public readonly CancellationTokenSource Cancel = new();
        public required Attempt Attempt { get; init; }
        public Task Work { get; set; } = Task.CompletedTask;

        public void Renew(TimeSpan elapsed)
        {
            // Start the safety window at request send, not at receipt of a delayed reply.
            var remaining = TimeSpan.FromSeconds(65) - elapsed;
            if (remaining <= TimeSpan.Zero) Lease.Cancel();
            else Lease.CancelAfter(remaining);
        }

        public void Dispose() { Lease.Dispose(); Cancel.Dispose(); }
    }

    private readonly List<Active> _active = [];
    private string JournalPrefix => device.Grant.RuntimeId + "-";

    public async Task RunAsync(CancellationToken stop)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(root, JournalPrefix + "*.pending"))
            {
                var batch = Program.Read<RunnerBatch>(file);
                var receipt = await SendAsync<RunnerReceipt>("progress", batch, stop);
                if (receipt != null && batch.Notes[^1].Kind is "started" or "message" or "tool_called")
                {
                    var interrupted = new RunnerBatch(batch.Attempt, receipt.Sequence + 1,
                        [new("interrupted", "Runner restarted during execution. Check local output before retrying.")]);
                    await SendAsync<RunnerReceipt>("progress", interrupted, stop);
                }
                File.Delete(file);
            }

            RunnerProfile? profile = null;
            while (!stop.IsCancellationRequested)
            {
                foreach (var done in _active.Where(a => a.Work.IsCompleted).ToArray())
                {
                    await done.Work;
                    _active.Remove(done);
                    done.Dispose();
                }
                // Profiled devices have one slot; keep dependency checks off the active lease renewal path.
                if (profile == null || device.Policy == null && device.Discovery == null || _active.Count == 0)
                {
                    var previous = profile;
                    profile = getProfile();
                    if (device.Discovery is { } discovery)
                    {
                        var workspace = device.Workspaces.Values.Single();
                        try
                        {
                            if (!profile.Ready) throw new InvalidOperationException("Check the workspace, Git and Agency.");
                            WorkspaceFiles.CheckRoot(workspace, root, discovery.Overrides);
                            var inventory = await discovery.ScanAsync(workspace, profile.Actions!, stop);
                            profile = profile with { Repositories = inventory };
                            if (previous == null || !profile.SameRepositories(previous))
                                Program.ShowInventory(inventory);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
                            ArgumentException or InvalidOperationException or Win32Exception)
                        {
                            Console.Error.WriteLine($"Discovery paused: {ex.Message} Retrying while idle.");
                            profile = profile with { Ready = false, Repositories = previous?.Repositories ?? [] };
                        }
                    }
                }
                var pulse = new RunnerPulse(profile, _active.Select(a => a.Attempt).ToArray(),
                    profile.Ready && _active.Count < device.Slots);
                var started = DateTimeOffset.UtcNow;
                var reply = await SendAsync<RunnerReply>("pulse", pulse, stop, () => started = DateTimeOffset.UtcNow)
                    ?? throw new InvalidOperationException("Device profile rejected. Check registration and permissions.");
                var elapsed = DateTimeOffset.UtcNow - started;
                foreach (var active in _active)
                {
                    if (reply.Cancel.Contains(active.Attempt)) active.Cancel.Cancel();
                    if (!reply.Renewed.Contains(active.Attempt)) active.Lease.Cancel();
                    else active.Renew(elapsed);
                }
                if (reply.Job is { } job)
                {
                    if (!pulse.RequestWork || !Guid.TryParseExact(job.Attempt.RunId, "D", out _) ||
                        !Guid.TryParseExact(job.Attempt.AttemptId, "N", out _))
                        throw new InvalidDataException("Unexpected assignment from runner gateway.");
                    var active = new Active(stop) { Attempt = job.Attempt };
                    active.Renew(elapsed);
                    _active.Add(active);
                    active.Work = ExecuteAsync(active, job, profile);
                }
                else if (!profile.Ready || _active.Count > 0)
                    await Task.Delay(TimeSpan.FromSeconds(_active.Count == 0 ? 20 : 5), stop);
            }
        }
        finally
        {
            foreach (var active in _active) active.Lease.Cancel();
            await Task.WhenAll(_active.Select(a => a.Work));
            foreach (var active in _active) active.Dispose();
        }
    }

    private async Task ExecuteAsync(Active active, RunnerJob job, RunnerProfile profile)
    {
        var lease = active.Lease.Token;
        var journal = Path.Combine(root, JournalPrefix + job.Attempt.AttemptId + ".pending");
        var sequence = 0;
        async Task Report(RunnerNote note)
        {
            lease.ThrowIfCancellationRequested();
            var batch = new RunnerBatch(job.Attempt, ++sequence, [note]);
            Program.Write(journal, batch);
            var ack = await SendAsync<RunnerReceipt>("progress", batch, lease);
            if (ack?.Sequence != sequence) active.Lease.Cancel();
            lease.ThrowIfCancellationRequested();
            if (ack!.Cancel) active.Cancel.Cancel();
        }

        try
        {
            if (job.Type != device.Type || !device.Workspaces.TryGetValue(job.Workspace, out var path) ||
                !profile.Allows(job.Tools) || !profile.AllowsRepositories(job.Repositories) ||
                profile.Binding(job.Repositories) != job.RepositoryBinding || job.TimeoutMinutes is < 1 or > 120 ||
                !Directory.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            {
                await Report(new("failed", "Assignment rejected by local workspace or tool policy."));
                File.Delete(journal);
                return;
            }
            await Report(new("started", "Device accepted assignment."));
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(Math.Min(job.TimeoutMinutes, device.TimeoutMinutes)));
            using var running = CancellationTokenSource.CreateLinkedTokenSource(lease, active.Cancel.Token, timeout.Token);
            var events = Channel.CreateBounded<RunnerNote>(64);
            async Task<RunnerNote> Run()
            {
                try
                {
                    running.Token.ThrowIfCancellationRequested();
                    var omitted = 0;
                    void Publish(RunnerNote note)
                    {
                        if (!events.Writer.TryWrite(note)) omitted++;
                    }
                    string report;
                    if (device.Discovery != null || device.Policy?.Repositories != null || job.Tools.Any(t => t != "fs_read"))
                    {
                        WorkspaceFiles.CheckRoot(path, root, device.Discovery?.Overrides);
                        var policy = device.Discovery == null ? device.Policy :
                            await device.Discovery.ResolveAsync(path, profile, job.Repositories!, job.Tools.Any(RunnerActions.IsCheck), running.Token);
                        var broker = new DevelopmentBroker(job, path, policy, ActionProcess.ForWorkspace(path), RequestApprovalAsync,
                            (text, ct) => events.Writer.WriteAsync(new("message", text), ct).AsTask());
                        // The model can only read. Every mutation passes through the local broker.
                        report = await broker.RunAsync((checkout, prompt, ct) => execute(job with
                        {
                            Attempt = job.Attempt with { RunId = Guid.NewGuid().ToString() },
                            Tools = job.Tools.Contains("fs_read") ? ["fs_read"] : []
                        }, checkout, device.AllowRead, Publish, prompt, ct), running.Token);
                    }
                    else report = await execute(job, path, device.AllowRead, Publish, null, running.Token);
                    running.Token.ThrowIfCancellationRequested();
                    var local = Path.Combine(root, $"{job.Attempt.RunId}.md");
                    await File.WriteAllTextAsync(local, report, running.Token);
                    Console.WriteLine($"Report saved: {local}");
                    if (omitted > 0)
                        await events.Writer.WriteAsync(new("message", $"{omitted} progress updates coalesced during backpressure."), running.Token);
                    if (!device.ShareReports) return new("completed", "Report retained on device by local policy.");
                    var safe = LocalPcRuntimeAdapter.RedactReport(report);
                    return Encoding.UTF8.GetByteCount(safe) <= 131072
                        ? new("completed", "Markdown report ready.", safe)
                        : new("completed", "Report exceeds 128 KiB; retained on device.");
                }
                catch (OperationCanceledException) when (active.Cancel.IsCancellationRequested)
                {
                    return new("cancelled", "Device confirmed execution stopped.");
                }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested)
                {
                    return new("failed", "Local execution timeout reached.");
                }
                catch (ActionDeniedException ex)
                {
                    return new("failed", ex.Message);
                }
                catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or ArgumentException or
                    InvalidOperationException or JsonException or HttpRequestException)
                {
                    Console.Error.WriteLine($"Execution failed: {ex.GetType().Name}: {ex.Message}");
                    return new("failed", "Local execution failed. Check the runner console, profile, permissions and workspace.");
                }
                finally { events.Writer.TryComplete(); }
            }
            var execution = Run();
            RunnerNote terminal;
            try
            {
                await foreach (var note in events.Reader.ReadAllAsync(lease)) await Report(note);
            }
            finally
            {
                if (!events.Reader.Completion.IsCompletedSuccessfully) running.Cancel();
                terminal = await execution;
            }
            await Report(terminal);
            File.Delete(journal);
        }
        catch (OperationCanceledException) when (lease.IsCancellationRequested)
        {
            Console.Error.WriteLine($"Execution stopped for {job.Attempt.RunId}; lease or connection lost. Do not retry without checking output.");
        }
    }

    private async Task RequestApprovalAsync(ActionRequest request, CancellationToken ct)
    {
        var scope = request.Repository == null ? "" : $"[{request.Repository}] ";
        Console.WriteLine($"Review {scope}{request.Tool} in Work Center: {request.Description} ({request.Digest})");
        while (true)
        {
            var reply = await SendAsync<ApprovalReply>("approval", request, ct);
            if (reply == null) throw new ActionDeniedException("Approval expired or no longer valid. No permit received.");
            if (reply.Approved == false) throw new ActionDeniedException("Owner rejected the action.");
            if (reply.Approved == true) { ct.ThrowIfCancellationRequested(); return; }
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
        }
    }

    private async Task<T?> SendAsync<T>(string path, object body, CancellationToken ct, Action? before = null) where T : class
    {
        var backoff = 1;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            before?.Invoke();
            try
            {
                using var response = await client.PostAsJsonAsync(path, body, ct);
                if (response.StatusCode == HttpStatusCode.Conflict) return null;
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<T>(ct) ?? throw new InvalidDataException("Empty runner response.");
            }
            catch (HttpRequestException ex) when (ex.StatusCode is null or >= HttpStatusCode.InternalServerError
                or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests)
            {
                Console.Error.WriteLine($"Disconnected ({ex.StatusCode}); reconnecting in {backoff}s.");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Console.Error.WriteLine("Request timed out. Reconnecting.");
            }
            await Task.Delay(TimeSpan.FromSeconds(backoff), ct);
            backoff = Math.Min(15, backoff * 2);
        }
    }
}
