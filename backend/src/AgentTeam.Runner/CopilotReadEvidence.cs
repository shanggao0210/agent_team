using System.Text.Json;
using static AgentTeam.Runner.CopilotReview;

namespace AgentTeam.Runner;

// ACP reports the action-based Boards tools as "other" even when the CLI marked the request read-only.
internal static class CopilotReadEvidence
{
    public static async Task<bool> ConfirmedAsync(JsonElement parameters, string qualified, string? home, CancellationToken ct)
    {
        var session = Text(parameters, "sessionId");
        var call = parameters.GetProperty("toolCall");
        if (!Guid.TryParseExact(session, "D", out _) || Text(call, "toolCallId") is not { Length: > 0 and <= 256 } id)
            return false;

        home ??= Environment.GetEnvironmentVariable("COPILOT_HOME") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".copilot");
        if (!Path.IsPathFullyQualified(home) || home.StartsWith(@"\\") || home.StartsWith("//")) return false;
        try
        {
            for (var dir = new DirectoryInfo(home); dir != null; dir = dir.Parent)
                if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;

            // The CLI buffers events. Wait at most one second for this session's entry, never for conflicting evidence.
            for (var attempt = 0; attempt <= 5; attempt++)
            {
                if (attempt > 0) await Task.Delay(200, ct);
                var path = WorkspaceFiles.Resolve(home, Path.Combine("session-state", session, "events.jsonl"));
                if (!File.Exists(path)) continue;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var length = stream.Length;
                var tail = new byte[Math.Min(length, 256 * 1024)];
                stream.Position = length - tail.Length;
                await stream.ReadExactlyAsync(tail, ct);
                if (Match(tail, length > tail.Length, session, id, qualified, call) is { } confirmed) return confirmed;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            // The owner sees a manual review instead. Never log local session content or paths.
            return false;
        }
        return false;
    }

    private static bool? Match(ReadOnlySpan<byte> tail, bool truncated, string session, string id, string qualified, JsonElement call)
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
                Text(request, "serverName") is not ("ado" or "azure-devops" or "azureDevOps") ||
                !qualified.StartsWith(Text(request, "serverName") + "-", StringComparison.Ordinal) ||
                Text(request, "toolName") != qualified || Text(request, "toolTitle") != Text(call, "title") ||
                !request.TryGetProperty("readOnly", out var readOnly) || readOnly.ValueKind != JsonValueKind.True ||
                !request.TryGetProperty("args", out var args) || !JsonElement.DeepEquals(args, call.GetProperty("rawInput")))
                return false;
            matched = true;
        }
        return matched;
    }
}
