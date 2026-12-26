using System.Text.Json;
using static AgentTeam.Runner.CopilotReview;

namespace AgentTeam.Runner;

// ACP can report MCP calls as "other" even when the local CLI marked the request read-only.
internal static class CopilotReadEvidence
{
    internal enum Source { Unverified, LocalTool, VerifiedMcpRead }

    public static async Task<Source> CheckAsync(JsonElement parameters, string qualified, string? home, CancellationToken ct,
        bool allMcpReads = false)
    {
        var session = Text(parameters, "sessionId");
        var call = parameters.GetProperty("toolCall");
        if (!Guid.TryParseExact(session, "D", out _) || Text(call, "toolCallId") is not { Length: > 0 and <= 256 } id)
            return Source.Unverified;

        home ??= Environment.GetEnvironmentVariable("COPILOT_HOME") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".copilot");
        if (!Path.IsPathFullyQualified(home) || home.StartsWith(@"\\") || home.StartsWith("//")) return Source.Unverified;
        try
        {
            for (var dir = new DirectoryInfo(home); dir != null; dir = dir.Parent)
                if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return Source.Unverified;

            // The CLI buffers events. Wait at most one second for this session's entry, never for conflicting evidence.
            for (var attempt = 0; attempt <= 5; attempt++)
            {
                if (attempt > 0) await Task.Delay(200, ct);
                var path = WorkspaceFiles.Resolve(home, Path.Combine("session-state", session, "events.jsonl"));
                if (!File.Exists(path)) continue;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var length = stream.Length;
                string? server = null;
                if (allMcpReads)
                {
                    // Bind the tool to Copilot's local session inventory, never to a server claimed in task text.
                    var prefix = new byte[Math.Min(length, 2 * 1024 * 1024)];
                    await stream.ReadExactlyAsync(prefix, ct);
                    var origin = Origin(prefix, session, qualified);
                    if (Text(origin, "kind") == "local") return Source.LocalTool;
                    server = Text(origin, "server");
                    if (Text(origin, "kind") != "mcp" || string.IsNullOrWhiteSpace(server)) return Source.Unverified;
                }
                var tail = new byte[Math.Min(length, 256 * 1024)];
                stream.Position = length - tail.Length;
                await stream.ReadExactlyAsync(tail, ct);
                if (Match(tail, length > tail.Length, session, id, qualified, call, server) is { } confirmed)
                    return confirmed ? Source.VerifiedMcpRead : Source.Unverified;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            // The owner sees a manual review instead. Never log local session content or paths.
            return Source.Unverified;
        }
        return Source.Unverified;
    }

    private static JsonElement Origin(ReadOnlySpan<byte> prefix, string session, string qualified)
    {
        var started = false;
        while (prefix.IndexOf((byte)'\n') is >= 0 and var end)
        {
            var line = prefix[..end];
            prefix = prefix[(end + 1)..];
            if (line.IndexOf("\"session.start\""u8) < 0 && line.IndexOf("\"session.tool_baseline\""u8) < 0) continue;
            var record = JsonElement.Parse(line, new() { AllowDuplicateProperties = false });
            if (record.ValueKind != JsonValueKind.Object || !record.TryGetProperty("data", out var data) ||
                data.ValueKind != JsonValueKind.Object) return default;
            if (Text(record, "type") == "session.start")
            {
                if (started || Text(data, "sessionId") != session) return default;
                started = true;
            }
            if (Text(record, "type") == "session.tool_baseline")
                return started && data.TryGetProperty("toolOrigins", out var origins) && origins.ValueKind == JsonValueKind.Object &&
                    origins.TryGetProperty(qualified, out var origin) ? origin : default;
        }
        return default;
    }

    private static bool ConsistentPrompt(JsonElement data, JsonElement request, string server, string qualified, JsonElement args)
    {
        static bool Conflicts(JsonElement item) =>
            item.TryGetProperty("destructiveHint", out var destructive) && destructive.ValueKind != JsonValueKind.False ||
            item.TryGetProperty("readOnlyHint", out var hint) && hint.ValueKind != JsonValueKind.True ||
            item.TryGetProperty("readOnly", out var read) && read.ValueKind != JsonValueKind.True;

        if (!data.TryGetProperty("approvalPolicy", out var policy) || policy.ValueKind != JsonValueKind.Object ||
            !policy.TryGetProperty("hostAutoApprovalAllowed", out var allowed) || allowed.ValueKind != JsonValueKind.True ||
            !data.TryGetProperty("promptRequest", out var prompt) || Text(prompt, "kind") != "mcp" ||
            Text(prompt, "serverName") != server || Text(prompt, "toolCallId") != Text(request, "toolCallId") ||
            Text(prompt, "toolTitle") is not { Length: > 0 } title || title != Text(request, "toolTitle") ||
            Text(prompt, "toolName") is not { Length: > 0 } tool || qualified != $"{server}-{tool}" && qualified != tool ||
            !prompt.TryGetProperty("args", out var original) || !JsonElement.DeepEquals(original, args)) return false;
        return !Conflicts(request) && !Conflicts(prompt) && !ConflictingEffect(tool) && !ConflictingEffect(title) &&
            !ConflictingInput(args);
    }

    private static bool? Match(ReadOnlySpan<byte> tail, bool truncated, string session, string id, string qualified,
        JsonElement call, string? server)
    {
        if (tail.IsEmpty || tail[^1] != '\n') return null;
        bool? matched = null;
        while (tail.IndexOf((byte)'\n') is >= 0 and var end)
        {
            var line = tail[..end];
            tail = tail[(end + 1)..];
            if (truncated) { truncated = false; continue; }
            if (line.IndexOf("\"permission.requested\""u8) < 0 && line.IndexOf("\"permission.completed\""u8) < 0) continue;

            var record = JsonElement.Parse(line, new() { AllowDuplicateProperties = false });
            var type = Text(record, "type");
            if (type is not ("permission.requested" or "permission.completed")) continue;
            if (!record.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return false;
            if (type == "permission.completed")
            {
                if (Text(data, "toolCallId") == id) return false;
                continue;
            }
            if (!data.TryGetProperty("permissionRequest", out var request)) return false;
            if (Text(request, "toolCallId") != id) continue;
            if (matched != null || Text(data, "ownerSessionId") != session || Text(request, "kind") != "mcp" ||
                Text(request, "toolName") != qualified || Text(request, "toolTitle") != Text(call, "title") ||
                !request.TryGetProperty("readOnly", out var readOnly) || readOnly.ValueKind != JsonValueKind.True ||
                !request.TryGetProperty("args", out var args) || !JsonElement.DeepEquals(args, call.GetProperty("rawInput")))
                return false;
            var source = Text(request, "serverName");
            if (server != null)
            {
                if (source != server || !ConsistentPrompt(data, request, server, qualified, args)) return false;
            }
            else if (source is not ("ado" or "azure-devops" or "azureDevOps") ||
                !qualified.StartsWith(source + "-", StringComparison.Ordinal)) return false;
            matched = true;
        }
        return matched;
    }
}
