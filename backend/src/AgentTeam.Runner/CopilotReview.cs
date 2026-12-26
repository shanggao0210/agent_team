using System.Text.Json;
using System.Text.RegularExpressions;
using AgentTeam.Core.Models;
using AgentTeam.Infrastructure.Local.Runners;

namespace AgentTeam.Runner;

internal sealed record CopilotReview(string Description, string Details, bool Routine = false)
{
    internal static string? Text(JsonElement obj, string key) =>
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

    private static bool BoardsTool(string? qualified, string tool) =>
        qualified == $"azure-devops-{tool}" || qualified == $"azureDevOps-{tool}" || qualified == $"ado-{tool}";

    private static bool SelectOnly(string? query) => query != null &&
        Regex.IsMatch(query, @"\A\s*SELECT\s+[^;]+\z", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    private static bool BoardRead(string? qualified, string? title, JsonElement input)
    {
        static bool Positive(JsonElement number) =>
            number.ValueKind == JsonValueKind.Number && number.TryGetInt32(out var value) && value > 0;
        bool HasId(string key) => input.TryGetProperty(key, out var id) && Positive(id);
        bool Only(params string[] keys) => input.EnumerateObject().All(p =>
            p.Name is "action" or "project" || keys.Contains(p.Name));

        if (string.IsNullOrWhiteSpace(Text(input, "project")) ||
            input.TryGetProperty("top", out var top) && !Positive(top)) return false;
        var action = Text(input, "action");
        if (BoardsTool(qualified, "wit_query") && title is "Get and run work item queries" or "wit_query")
        {
            if (action == "get")
                return Only("query", "expand") && Text(input, "query") is { Length: 36 } queryId &&
                    Guid.TryParseExact(queryId, "D", out var id) && id != Guid.Empty &&
                    (!input.TryGetProperty("expand", out _) || Text(input, "expand") is "None" or "Wiql" or "Clauses" or "All" or "Minimal");
            return action == "wiql" && Only("wiql", "top") && SelectOnly(Text(input, "wiql"));
        }

        if (!BoardsTool(qualified, "wit_work_item") || title is not ("Get work items" or "wit_work_item")) return false;
        if (input.TryGetProperty("expand", out _) && Text(input, "expand") is not ("All" or "Fields" or "Links" or "None" or "Relations"))
            return false;
        if (input.TryGetProperty("fields", out var fields) &&
            (input.TryGetProperty("expand", out _) || fields.ValueKind != JsonValueKind.Array || fields.GetArrayLength() == 0 ||
             !fields.EnumerateArray().All(f => f.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(f.GetString()))))
            return false;
        return action switch
        {
            "get" => Only("id", "fields", "expand") && HasId("id"),
            "get_batch" => Only("ids", "fields", "expand") && input.TryGetProperty("ids", out var ids) &&
                ids.ValueKind == JsonValueKind.Array && ids.GetArrayLength() is > 0 and <= 200 && ids.EnumerateArray().All(Positive),
            "get_type" => Only("workItemType") && !string.IsNullOrWhiteSpace(Text(input, "workItemType")),
            "list_comments" or "list_revisions" => Only("workItemId", "top") && HasId("workItemId"),
            _ => false
        };
    }

    // These are vetoes, never evidence of a read. Do not interpret free-form search text as an operation.
    internal static bool ConflictingEffect(string name) => Regex.IsMatch(
        Regex.Replace(name, "([a-z0-9])([A-Z])", "$1_$2"),
        @"(?:^|[^a-z0-9])(?:add|append|apply|approve|assign|cancel|commit|create|delete|deploy|drop|edit|grant|" +
        @"insert|invite|merge|modify|move|patch|post|publish|push|put|remove|rename|replace|revoke|send|set|" +
        @"submit|update|upload|upsert|write|bash|cmd|command|exec|execute|powershell|pwsh|script|shell)(?:$|[^a-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static bool ConflictingInput(JsonElement input)
    {
        if (input.ValueKind == JsonValueKind.Array) return input.EnumerateArray().Any(ConflictingInput);
        if (input.ValueKind != JsonValueKind.Object) return false;
        foreach (var field in input.EnumerateObject())
        {
            switch (field.Name.ToLowerInvariant())
            {
                case "body" or "patch" or "command" or "script" or "shell" or "powershell" or "cmd":
                    return true;
                case "action" or "operation" or "method":
                    if (Text(input, field.Name) is not { Length: > 0 and <= 128 } action || ConflictingEffect(action)) return true;
                    break;
                case "wiql":
                    if (!SelectOnly(Text(input, field.Name))) return true;
                    break;
                default:
                    if (ConflictingInput(field.Value)) return true;
                    break;
            }
        }
        return false;
    }

    public static async Task<CopilotReview> InspectAsync(AcpPermission permission, bool scratch, CancellationToken ct,
        string? copilotHome = null, bool allMcpReads = false)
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

        var sameArguments = matched && JsonElement.DeepEquals(start.GetProperty("rawInput"), input);
        var localRead = !allMcpReads || qualified == title;
        if (allMcpReads && sameArguments && kind is "other" or "read" or "search" &&
            Text(start, "kind") is "other" or "read" or "search" && SafeLabel(qualified) && title is { Length: > 0 and <= 256 })
        {
            var evidence = await CopilotReadEvidence.CheckAsync(permission.Frame.GetProperty("params"), qualified!, copilotHome, ct, allMcpReads: true);
            if (evidence == CopilotReadEvidence.Source.VerifiedMcpRead)
                return new($"Verified MCP read: {qualified}", Target(input), true);
            if (kind == "other")
                return new($"{qualified}: could not verify a read-only MCP operation. Review the effect before approving.", Target(input));
            // A provider's file-shaped call must not fall through to the native file rules.
            localRead = evidence == CopilotReadEvidence.Source.LocalTool;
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
                if (localRead && kind is "read" or "search" && Text(start, "kind") is "read" or "search" &&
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

        if (!allMcpReads && sameArguments && kind == "other" && Text(start, "kind") is "other" or "read" && BoardRead(qualified, title, input))
        {
            var operation = $"{qualified} ({Text(input, "action")})";
            if (await CopilotReadEvidence.CheckAsync(permission.Frame.GetProperty("params"), qualified!, copilotHome, ct)
                == CopilotReadEvidence.Source.VerifiedMcpRead)
                return new($"Azure DevOps read: {operation}", Target(input), true);
            return new($"{operation}: could not confirm read-only permission with local Copilot.", Target(input));
        }

        var identified = sameArguments && SafeLabel(title) && SafeLabel(qualified) &&
            qualified!.EndsWith("-" + title, StringComparison.Ordinal);
        var name = identified ? qualified : SafeLabel(title) ? title : "Unidentified tool";
        var read = !allMcpReads && identified && kind == "other" && Text(start, "kind") == "read" && ManagedCatalog.IsBoardQuery(title!) &&
            BoardsTool(qualified, title!) &&
            !input.EnumerateObject().Any(p => p.Name is "action" or "operation" or "method" or "body" or "patch" or "script" or "command");
        if (read) return new($"Azure DevOps read: {title}", Target(input), true);
        var impact = identified && Text(start, "kind") is "edit" or "delete" or "move"
            ? "May change external data." : "Not verified as a routine read.";
        return new($"{name}: {impact}", Target(input));
    }
}
