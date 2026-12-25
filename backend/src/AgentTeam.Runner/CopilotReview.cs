using System.Text.Json;
using System.Text.RegularExpressions;
using AgentTeam.Core.Models;
using AgentTeam.Infrastructure.Local.Runners;

namespace AgentTeam.Runner;

internal sealed record CopilotReview(string Description, string Details, bool Routine = false)
{
    private static string? Text(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var field) &&
        field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    private static bool SafeLabel(string? value) => value is { Length: > 0 and <= 120 } &&
        Regex.IsMatch(value, @"\A[a-zA-Z0-9_][a-zA-Z0-9_.-]*\z") && SafeText(value);

    private static bool SafeText(string value) =>
        !value.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) &&
        !Regex.IsMatch(value, @"(?:password|passwd|secret|token|api[_-]?key|authorization|credential|cookie|private[-_ ]?key|[a-z0-9+=]{32,})",
            RegexOptions.IgnoreCase | RegexOptions.NonBacktracking) &&
        LocalPcRuntimeAdapter.RedactReport(value) == value;

    private static string CommandPreview(string? command)
    {
        if (command is not { Length: > 0 }) return "[command withheld]";
        var end = command.AsSpan().IndexOfAny(' ', '\t', '\n');
        var program = end < 0 ? command : command[..end];
        if (!SafeLabel(program)) return "[command withheld]";
        // Do not send scripts, quoted payloads, environment assignments or opaque arguments.
        if (program is "git" or "az" or "gh" or "dotnet" or "npm" &&
            command.Length <= 700 && SafeText(command) && Regex.IsMatch(command, @"\A[\w ./:-]+\z") &&
            !Regex.IsMatch(command, @"(?:^| )-(?:[Hmudp]|-(?:pat|headers?|body|data|message|encodedcommand|content|value|title))\b",
                RegexOptions.IgnoreCase))
            return command;
        return $"{program} [arguments withheld; reject if the effect is unclear]";
    }

    private static string Target(JsonElement input)
    {
        var fields = new List<string>();
        if (input.ValueKind == JsonValueKind.Object)
        {
            foreach (var field in input.EnumerateObject())
            {
                if (field.Name is "ids" or "workItemIds" && field.Value.ValueKind == JsonValueKind.Array &&
                    field.Value.GetArrayLength() is > 0 and <= 10 &&
                    field.Value.EnumerateArray().All(v => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out _)))
                {
                    fields.Add($"IDs: {string.Join(", ", field.Value.EnumerateArray())}");
                    if (fields.Count == 4) break;
                    continue;
                }
                if (field.Name is not ("organization" or "project" or "team" or "repository" or "repositoryId" or
                    "id" or "workItemId" or "issue_number" or "pullRequestId" or "channelId" or "siteId" or "owner" or
                    "branch" or "state" or "operation" or "action" or "method" or "type" or "resource" or "target" or "url"))
                    continue;
                var value = field.Value.ValueKind == JsonValueKind.Number ? field.Value.GetRawText() : Text(input, field.Name);
                if (value is not { Length: > 0 and <= 160 }) continue;
                if (field.Name == "url")
                {
                    if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.UserInfo != "") continue;
                    value = uri.GetLeftPart(UriPartial.Path);
                }
                if (value.Length <= 160 && SafeText(value)) fields.Add($"{field.Name}: {value}");
                if (fields.Count == 4) break;
            }
        }
        return fields.Count == 0 ? "No safe target details supplied. Reject if the operation is unclear." :
            string.Join(" | ", fields);
    }

    private static string? LocalPath(string root, string? path)
    {
        if (path is not { Length: > 0 and <= 512 } || !Path.IsPathFullyQualified(root) ||
            !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//")) return null;
        try
        {
            if (!WorkspaceFiles.Within(root, path)) return null;
            var relative = Path.GetRelativePath(root, path);
            if (relative == ".") return relative;
            var resolved = WorkspaceFiles.Resolve(root, relative);
            return string.Equals(resolved, path, StringComparison.OrdinalIgnoreCase) && SafeText(relative) &&
                !Regex.IsMatch(relative, @"(?:\.pem|\.pfx|\.key|\.kdbx|\.env|\.config|\.user|\.cer|\.p12)\z",
                    RegexOptions.IgnoreCase) ? relative : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null; // An unverifiable local path always requires review.
        }
    }

    private static bool SingleLocation(JsonElement call, string path) =>
        call.TryGetProperty("locations", out var locations) && locations.ValueKind == JsonValueKind.Array &&
        locations.GetArrayLength() == 1 && Text(locations[0], "path") == path;

    public static CopilotReview Inspect(AcpPermission permission, bool scratch)
    {
        var call = permission.Frame.GetProperty("params").GetProperty("toolCall");
        var start = permission.ToolStart ?? default;
        var kind = Text(call, "kind");
        var title = Text(call, "title");
        var qualified = Text(start, "title");
        var input = call.TryGetProperty("rawInput", out var raw) ? raw : default;
        var matched = start.ValueKind == JsonValueKind.Object && Text(start, "toolCallId") == Text(call, "toolCallId") &&
            Text(start, "status") == "pending" && Text(call, "status") == "pending" &&
            input.ValueKind == JsonValueKind.Object && start.TryGetProperty("rawInput", out var original) &&
            original.ValueKind == JsonValueKind.Object;
        if (kind == "execute" || Text(input, "command") != null || Text(input, "script") != null)
        {
            return new("Run a command. Shell access can change files or external systems.", CommandPreview(Text(input, "command")));
        }

        if (kind is "read" or "search" or "edit" or "delete" or "move")
        {
            var path = Text(input, "fileName") ?? Text(input, "path");
            var relative = LocalPath(permission.Directory, path);
            var file = path is { Length: <= 512 } ? Path.GetFileName(path) : null;
            var target = relative != null ? $"Starting folder: {relative}" :
                SafeLabel(file) ? $"File: {file} (directory withheld or outside starting folder)" : "Protected or unverified path.";
            if (relative != null && path != null && matched && SingleLocation(call, path) && SingleLocation(start, path))
            {
                var source = start.GetProperty("rawInput");
                if (kind is "read" or "search" && Text(start, "kind") is "read" or "search" &&
                    title is "Read file" or "Read directory" or "Search files" &&
                    JsonElement.DeepEquals(input, source) && input.EnumerateObject().All(p => p.Name is "path" or "pattern" or "view_range") &&
                    (!input.TryGetProperty("pattern", out _) || Text(input, "pattern") is { Length: <= 256 } pattern &&
                        !pattern.Contains("..") && pattern.IndexOfAny(['/', '\\', ':']) < 0) &&
                    Text(input, "path") == path && (File.Exists(path) || Directory.Exists(path)))
                    return new("Read or search in the starting folder", target, true);
                if (scratch && kind == "edit" && title == "Create file" && Text(start, "kind") == "edit" &&
                    Text(source, "path") == path && Text(source, "file_text") != null &&
                    input.EnumerateObject().All(p => p.Name is "fileName" or "diff") &&
                    source.EnumerateObject().All(p => p.Name is "path" or "file_text") &&
                    Path.GetExtension(path) is ".md" or ".txt" && !Path.Exists(path))
                    return new("Create a new scratch document", target, true);
            }
            return new(kind switch
            {
                "edit" when title == "Create file" => "Create a file outside routine scratch work.",
                "edit" => "Edit a file. Existing content may change.",
                "delete" => "Delete a resource. This can remove data.",
                "move" => "Move or rename a resource.",
                _ => "Read or search. The runner could not verify a routine local read."
            }, path == null ? Target(input) : target);
        }

        var identified = matched && SafeLabel(title) && SafeLabel(qualified) &&
            qualified!.EndsWith("-" + title, StringComparison.Ordinal) &&
            JsonElement.DeepEquals(start.GetProperty("rawInput"), input);
        var name = identified ? qualified : SafeLabel(title) ? title : "Unidentified tool";
        var read = identified && kind == "other" && Text(start, "kind") == "read" && ManagedCatalog.IsBoardQuery(title!) &&
            (qualified == $"azure-devops-{title}" || qualified == $"azureDevOps-{title}" || qualified == $"ado-{title}") &&
            !input.EnumerateObject().Any(p => p.Name is "action" or "operation" or "method" or "body" or "patch" or "script" or "command");
        if (read) return new($"Azure DevOps read: {title}", Target(input), true);
        var impact = identified && Text(start, "kind") is "edit" or "delete" or "move"
            ? "May change external data." : "Not verified as a routine read.";
        return new($"{name}: {impact}", Target(input));
    }
}
