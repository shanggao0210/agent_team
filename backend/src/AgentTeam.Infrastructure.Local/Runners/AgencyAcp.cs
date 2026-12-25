using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AgentTeam.Core.Models;

namespace AgentTeam.Infrastructure.Local.Runners;

// A single, sequential ACP connection. Never reconnect or replay a prompt after losing the agent.
public sealed class AgencyAcp(ProcessStartInfo start, Func<RunnerNote, Task> progress) : IAsyncDisposable
{
    private readonly Process _process = new() { StartInfo = start };
    private Task? _drain;
    private string? _session;
    private bool _completed;
    private int _sequence;
    private readonly char[] _buffer = new char[8192];
    private int _position;
    private int _length;

    public async Task OpenAsync(string directory, object[] servers, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _process.StartInfo.StandardInputEncoding = new UTF8Encoding(false);
        _process.StartInfo.StandardOutputEncoding = Encoding.UTF8;
        _process.Start();
        _drain = _process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            var hello = await RequestAsync("initialize", new { protocolVersion = 1, clientCapabilities = new { } }, null, deadline.Token);
            if (!hello.TryGetProperty("protocolVersion", out var version) || version.GetInt32() != 1)
                throw new InvalidOperationException("Agency does not support ACP v1.");
            var session = await RequestAsync("session/new", new { cwd = directory, mcpServers = servers }, null, deadline.Token);
            if (!session.TryGetProperty("sessionId", out var id) || string.IsNullOrWhiteSpace(_session = id.GetString()))
                throw new InvalidOperationException("Agency did not open an ACP session.");
            await progress(new("message", "Agency ACP session initialized."));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Agency ACP initialization timed out.");
        }
    }

    public async Task<string> PromptAsync(string text, CancellationToken ct)
    {
        if (_session == null) throw new InvalidOperationException("Open an ACP session first.");
        _completed = false;
        var output = new StringBuilder();
        try
        {
            var result = await RequestAsync("session/prompt",
                new { sessionId = _session, prompt = new[] { new { type = "text", text } } }, output, ct);
            if (!result.TryGetProperty("stopReason", out var reason) || reason.GetString() != "end_turn" ||
                string.IsNullOrWhiteSpace(output.ToString()))
                throw new InvalidOperationException("Agency ACP did not complete a text response.");
            _completed = true;
            return output.ToString().Trim();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try { await SendAsync(new { jsonrpc = "2.0", method = "session/cancel", @params = new { sessionId = _session } }, deadline.Token); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException)
            {
                Console.Error.WriteLine("Could not deliver ACP cancellation; terminating the process tree.");
            }
            throw;
        }
    }

    private async Task SendAsync(object message, CancellationToken ct)
    {
        await _process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(), ct);
        await _process.StandardInput.FlushAsync(ct);
    }

    private async Task<JsonElement> ReadAsync(CancellationToken ct)
    {
        var line = new StringBuilder();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (_position == _length)
            {
                _length = await _process.StandardOutput.ReadAsync(_buffer.AsMemory(), ct);
                if (_length == 0) throw new IOException("Agency ACP disconnected before replying.");
                _position = 0;
            }
            var end = Array.IndexOf(_buffer, '\n', _position, _length - _position);
            line.Append(_buffer, _position, (end < 0 ? _length : end) - _position);
            if (line.Length > 2_097_152) throw new IOException("Oversized ACP message.");
            if (end < 0) { _position = _length; continue; }
            _position = end + 1;
            return JsonElement.Parse(line.ToString(), new() { AllowDuplicateProperties = false });
        }
    }

    private async Task<JsonElement> RequestAsync(string method, object parameters, StringBuilder? output, CancellationToken ct)
    {
        var request = ++_sequence;
        await SendAsync(new { jsonrpc = "2.0", id = request, method, @params = parameters }, ct);
        while (true)
        {
            var frame = await ReadAsync(ct);
            if (!frame.TryGetProperty("jsonrpc", out var version) || version.GetString() != "2.0")
                throw new IOException("Malformed ACP frame.");
            var hasId = frame.TryGetProperty("id", out var id);
            if (!frame.TryGetProperty("method", out var name))
            {
                if (!hasId || id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out var n) || n != request ||
                    frame.TryGetProperty("error", out _) || !frame.TryGetProperty("result", out var result))
                    throw new IOException($"Agency ACP {method} failed or returned an unexpected response.");
                return result;
            }
            if (hasId)
            {
                if (name.GetString() == "session/request_permission")
                {
                    await SendAsync(new { jsonrpc = "2.0", id, result = new { outcome = new { outcome = "cancelled" } } }, ct);
                    throw new InvalidOperationException("Unapproved ACP permission request. Use the runner gateway.");
                }
                await SendAsync(new { jsonrpc = "2.0", id, error = new { code = -32601, message = "Unsupported client method" } }, ct);
                continue;
            }
            if (output == null || name.GetString() != "session/update") continue;
            if (!frame.TryGetProperty("params", out var data) || !data.TryGetProperty("sessionId", out var session) ||
                session.GetString() != _session || !data.TryGetProperty("update", out var update) ||
                !update.TryGetProperty("sessionUpdate", out var kind)) throw new IOException("Unexpected ACP session update.");
            switch (kind.GetString())
            {
                case "agent_message_chunk":
                    if (update.TryGetProperty("content", out var content) && content.TryGetProperty("type", out var type) &&
                        type.GetString() == "text" && content.TryGetProperty("text", out var chunk))
                    {
                        if (output.Length == 0) await progress(new("message", "Copilot is responding."));
                        output.Append(chunk.GetString());
                        if (output.Length > 1_048_576) throw new IOException("ACP output exceeded the response limit.");
                    }
                    break;
                case "tool_call":
                    output.Clear();
                    await progress(new("tool_called", "Copilot requested a tool."));
                    break;
                case "plan":
                    await progress(new("message", "Copilot updated its plan."));
                    break;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        using var process = _process;
        if (_drain == null) return;
        try
        {
            if (_completed)
            {
                process.StandardInput.Close();
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                if (process.ExitCode != 0) throw new IOException($"Agency ACP exited with code {process.ExitCode}.");
            }
        }
        finally
        {
            await LocalPcRuntimeAdapter.EnsureStoppedAsync(process);
            await _drain.WaitAsync(TimeSpan.FromSeconds(3));
        }
    }
}
