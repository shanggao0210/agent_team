using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AgentTeam.Core.Models;

namespace AgentTeam.Infrastructure.Local.Runners;

// Only fixed, shareable diagnostics belong here, never protocol frames or CLI stderr.
public sealed class AgencyAcpException(string message, Exception? inner = null) : IOException(message, inner);

public sealed record AcpPermission(JsonElement Frame, string OptionId, JsonElement? ToolStart, string Directory);
public delegate Task<string> AskForClarification(string question, string[] choices, CancellationToken ct);

// A single, sequential ACP connection. Never reconnect or replay a prompt after losing the agent.
public sealed class AgencyAcp(ProcessStartInfo start, Func<RunnerNote, Task> progress,
    Func<AcpPermission, CancellationToken, Task>? approveOnce = null) : IAsyncDisposable
{
    public const string OutcomeInstruction =
        "Only if a blocker prevents completing the objective, start the report with '## Blocked: <short reason>' on its own line.";

    private const string QuestionMarker = "## Clarification needed:";
    private const string ClarificationInstruction = """
        If an owner decision or missing information (such as ambiguous scope) would unblock this task, ask before
        proceeding instead of guessing or reporting Blocked. End the turn with ONLY this format:
        ## Clarification needed: <one concise question on one line>
        - <optional choice>
        - <optional choice>
        Give up to six distinct plain-text choices, one per line. Work Center hosts the question and choices
        even for private reports. Never include confidential content, credentials or local paths.
        Do not ask for permission this way. An answer clarifies the task but never authorizes a tool or changes
        its permissions. Use the normal permission flow. Reserve Blocked for problems an answer cannot resolve.
        """;

    internal async Task<string> PromptForReportAsync(string prompt, AskForClarification? ask, CancellationToken ct)
    {
        if (ask == null) return await PromptAsync(prompt, ct);
        // The CLI does not expose ask_user over ACP. Each answer starts a turn on this same session.
        var report = await PromptAsync($"{prompt}\n{ClarificationInstruction}", ct);
        while (report.StartsWith(QuestionMarker, StringComparison.OrdinalIgnoreCase))
        {
            var lines = report.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var question = lines[0][QuestionMarker.Length..].Trim();
            var choices = lines.Skip(1).Where(l => l.StartsWith("- ", StringComparison.Ordinal)).Select(l => l[2..].Trim()).ToArray();
            if (choices.Length != lines.Length - 1 || !ClarificationRequest.ValidQuestion(question, choices) ||
                LocalPcRuntimeAdapter.RedactReport(question) != question)
                return "## Blocked: Clarification could not be displayed safely. Provide more context and retry.";
            choices = choices.Where(c => LocalPcRuntimeAdapter.RedactReport(c) == c).ToArray();
            _completed = false;
            var answer = await ask(question, choices, ct);
            ct.ThrowIfCancellationRequested();
            report = await PromptAsync($"""
                Owner clarification (JSON string): {JsonSerializer.Serialize(answer)}
                Continue the same assignment with this additional context. Do not repeat completed actions.
                This answer does not grant permissions. Return the requested Markdown report when finished.
                {ClarificationInstruction}
                """, ct);
        }
        return report;
    }

    public static string? BlockedReason(string report)
    {
        const string marker = "## Blocked:";
        if (!report.StartsWith(marker, StringComparison.OrdinalIgnoreCase)) return null;
        var safe = LocalPcRuntimeAdapter.RedactReport(report);
        if (safe.StartsWith(marker, StringComparison.OrdinalIgnoreCase))
        {
            var lines = safe.AsSpan(marker.Length).EnumerateLines();
            if (lines.MoveNext() && lines.Current.Trim() is { Length: > 0 and <= 512 } reason)
                return reason.ToString();
        }
        return "Review the report for the blocker.";
    }

    private readonly Process _process = new() { StartInfo = start };
    private readonly CancellationTokenSource _stopDrain = new();
    private Task? _drain;
    private string? _session;
    private bool _completed;
    private int _sequence;
    private readonly HashSet<string> _permissionIds = [];
    private readonly char[] _buffer = new char[8192];
    private int _position;
    private int _length;

    public async Task OpenAsync(string directory, object[] servers, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _process.StartInfo.StandardInputEncoding = new UTF8Encoding(false);
        _process.StartInfo.StandardOutputEncoding = Encoding.UTF8;
        _process.Start();
        _drain = DrainAsync(_process.StandardError.BaseStream, _stopDrain.Token);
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

    private static string? Field(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var field) &&
        field.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(field.GetString()) ? field.GetString() : null;

    private string? OnceOption(JsonElement frame, JsonElement id)
    {
        var key = id.ValueKind switch
        {
            JsonValueKind.String when !string.IsNullOrWhiteSpace(id.GetString()) => "s:" + id.GetString(),
            JsonValueKind.Number when id.TryGetInt64(out var number) => "n:" + number,
            _ => null
        };
        if (key is not { Length: <= 258 } || !_permissionIds.Add(key) ||
            !frame.TryGetProperty("params", out var data) || Field(data, "sessionId") != _session ||
            !data.TryGetProperty("toolCall", out var call) || Field(call, "toolCallId") == null ||
            !data.TryGetProperty("options", out var options) || options.ValueKind != JsonValueKind.Array) return null;

        string? once = null;
        var ids = new HashSet<string>();
        foreach (var option in options.EnumerateArray())
        {
            if (Field(option, "optionId") is not { Length: <= 256 } optionId || !ids.Add(optionId) ||
                Field(option, "kind") is not { } kind) return null;
            if (kind != "allow_once") continue;
            if (once != null) return null;
            once = optionId;
        }
        return once;
    }

    private async Task<JsonElement> RequestAsync(string method, object parameters, StringBuilder? output, CancellationToken ct)
    {
        var request = ++_sequence;
        // Copilot's permission frame omits the MCP server and read/write classification.
        // Retain only bounded, in-flight metadata from this prompt, never from earlier turns.
        var starts = new Dictionary<string, JsonElement>();
        var seenTools = new HashSet<string>();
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
            if (name.GetString() == "session/request_permission")
            {
                if (!hasId) throw new AgencyAcpException("Missing ACP permission request ID.");
                if (approveOnce == null || output == null || OnceOption(frame, id) is not { } optionId)
                {
                    await SendAsync(new { jsonrpc = "2.0", id, result = new { outcome = new { outcome = "cancelled" } } }, ct);
                    throw new AgencyAcpException("Unapproved ACP permission request. No valid one-time approval available.");
                }
                output.Clear();
                var callId = frame.GetProperty("params").GetProperty("toolCall").GetProperty("toolCallId").GetString()!;
                var permission = new AcpPermission(frame, optionId,
                    starts.Remove(callId, out var toolStart) ? toolStart : null, start.WorkingDirectory);
                await approveOnce(permission, ct);
                ct.ThrowIfCancellationRequested();
                await SendAsync(new { jsonrpc = "2.0", id, result = new { outcome = new { outcome = "selected", optionId } } }, ct);
                continue;
            }
            if (hasId)
            {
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
                    if (approveOnce != null && Field(update, "toolCallId") is { Length: <= 256 } toolId)
                    {
                        if (seenTools.Count >= 4096 || !seenTools.Add(toolId)) starts.Remove(toolId);
                        else if (starts.Count < 32 && update.GetRawText().Length <= 32_768) starts.Add(toolId, update);
                    }
                    await progress(new("tool_called", "Copilot requested a tool."));
                    break;
                case "tool_call_update":
                    if (Field(update, "toolCallId") is { } updatedId) starts.Remove(updatedId);
                    break;
                case "plan":
                    await progress(new("message", "Copilot updated its plan."));
                    break;
            }
        }
    }

    private static async Task DrainAsync(Stream stderr, CancellationToken ct)
    {
        try { await stderr.CopyToAsync(Stream.Null, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            if (!ct.IsCancellationRequested)
                Console.Error.WriteLine($"Agency ACP stderr read warning ({ex.GetType().Name}).");
        }
    }

    private async Task WarnAsync(string detail)
    {
        var message = $"Agency ACP shutdown warning: {detail}";
        Console.Error.WriteLine(message);
        if (!_completed) return;
        try { await progress(new("message", message)).WaitAsync(TimeSpan.FromSeconds(1)); }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException or TimeoutException
            or HttpRequestException or System.Data.Common.DbException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not publish ACP shutdown warning ({ex.GetType().Name}).");
        }
    }

    public async ValueTask DisposeAsync()
    {
        using var process = _process;
        using var stopDrain = _stopDrain;
        if (_drain == null) return;
        string? warning = null;
        try
        {
            if (_completed)
            {
                using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try
                {
                    process.StandardInput.Close();
                    await process.WaitForExitAsync(grace.Token);
                }
                catch (OperationCanceledException) when (grace.IsCancellationRequested) { }
                catch (IOException) { warning = "Could not close stdin cleanly."; }
            }

            // A forced exit after end_turn is cleanup, not the agent's exit code.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var forced = await LocalPcRuntimeAdapter.EnsureStoppedAsync(process, deadline.Token);
            if (_completed && forced)
                warning = "Stopped the lingering process tree after the final response.";
            else if (_completed && process.ExitCode != 0)
                throw new AgencyAcpException($"Agency ACP exited with code {process.ExitCode}.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or OperationCanceledException or AggregateException)
        {
            const string message = "Could not confirm Agency ACP process termination. Check the runner before retrying.";
            if (_completed) throw new AgencyAcpException(message, ex);
            Console.Error.WriteLine($"{message} ({ex.GetType().Name})");
        }
        finally
        {
            if (!_completed) process.StandardInput.BaseStream.Dispose();
            process.StandardOutput.Dispose();
            try { await _drain.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (TimeoutException)
            {
                // Helpers can inherit the pipe even after Agency has exited.
                stopDrain.Cancel();
                warning = (warning == null ? "" : warning + " ") + "Closed a lingering stderr pipe.";
            }
            finally { process.StandardError.Dispose(); }
        }
        if (warning != null) await WarnAsync(warning);
    }
}
