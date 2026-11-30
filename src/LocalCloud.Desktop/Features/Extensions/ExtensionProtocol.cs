using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LocalCloud.Desktop.Features;

/// <summary>What an extension may be allowed to do. A permission is granted by the person when the extension is enabled, never implied.</summary>
public static class ExtensionPermissions
{
    public const string Notify = "notifications.post", ReadSettings = "settings.read", AddCommands = "palette.add", Log = "log.write";
    public static readonly string[] All = [Notify, ReadSettings, AddCommands, Log];
}

public sealed record ExtensionManifest(string Id, string Name, string Version, string Description, string Entry, IReadOnlyList<string> Arguments, IReadOnlyList<string> Permissions);

/// <summary>Validation of <c>extension.json</c>. Everything is checked before anything runs, and an entry can never point outside its own folder.</summary>
public static class ManifestRules
{
    public const int MaxBytes = 16 * 1024;
    private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9._-]{1,48}$", RegexOptions.Compiled);
    private static readonly Regex VersionPattern = new(@"^\d{1,4}\.\d{1,4}\.\d{1,4}$", RegexOptions.Compiled);

    public static (ExtensionManifest? Manifest, string? Error) Parse(string json, string folder)
    {
        if (json.Length > MaxBytes) return (null, "too-large");
        try
        {
            if (JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow }) is not JsonObject o) return (null, "not-object");
            string Text(string k) => o[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";
            var id = Text("id"); var name = Text("name"); var version = Text("version"); var entry = Text("entry");
            if (!IdPattern.IsMatch(id)) return (null, "id");
            if (name.Length is 0 or > 60 || name.Any(char.IsControl)) return (null, "name");
            if (!VersionPattern.IsMatch(version)) return (null, "version");
            var description = Text("description"); if (description.Length > 200 || description.Any(char.IsControl)) return (null, "description");
            if (entry.Length == 0 || Path.IsPathRooted(entry) || entry.Contains("..") || entry.IndexOfAny(Path.GetInvalidFileNameChars().Where(c => c is not '/' and not '\\').ToArray()) >= 0) return (null, "entry");
            var full = Path.GetFullPath(Path.Combine(folder, entry));
            if (!full.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return (null, "entry");
            var args = o["args"] is JsonArray a ? a.Select(x => x?.GetValue<string>() ?? "").ToList() : [];
            if (args.Count > 8 || args.Any(x => x.Length > 200 || x.Any(char.IsControl))) return (null, "args");
            var perms = o["permissions"] is JsonArray p ? p.Select(x => x?.GetValue<string>() ?? "").ToList() : [];
            if (perms.Any(x => !ExtensionPermissions.All.Contains(x)) || perms.Distinct().Count() != perms.Count) return (null, "permissions");
            foreach (var key in o.Select(k => k.Key)) if (key is not ("id" or "name" or "version" or "description" or "entry" or "args" or "permissions")) return (null, "unknown-field");
            return (new ExtensionManifest(id, name, version, description, entry, args, perms), null);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return (null, "json"); }
    }

    /// <summary>The program and arguments that run an entry file, chosen by its extension. Never a shell.</summary>
    public static (string Program, IReadOnlyList<string> Args) Launch(string entryFullPath, IReadOnlyList<string> args) => Path.GetExtension(entryFullPath).ToLowerInvariant() switch
    {
        ".ps1" => ("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", entryFullPath, .. args]),
        ".js" or ".mjs" => ("node", [entryFullPath, .. args]),
        ".py" => ("python", [entryFullPath, .. args]),
        _ => (entryFullPath, args)
    };
}

/// <summary>What the host lets the router do on an extension's behalf. Kept as an interface so the protocol can be checked without a process.</summary>
public interface IExtensionHostApi
{
    void Notify(string extensionId, string text, string kind);
    string? ReadSetting(string key);
    void AddCommand(string extensionId, string commandId, string title);
    void Log(string extensionId, string line);
}

/// <summary>
/// JSON-RPC 2.0 over newline-delimited lines. Messages from an extension are requests for the host's few methods; every method needs the
/// permission that covers it, and an unknown method, a bad message or a missing permission gets a proper error and does nothing else.
/// </summary>
public static class RpcRouter
{
    public const int MaxLine = 64 * 1024;
    public const string ReadablePrefix = "ext.share.";
    public const int PermissionDenied = -32001, MethodNotFound = -32601, InvalidRequest = -32600, InvalidParams = -32602, ParseError = -32700;

    public static string Error(JsonNode? id, int code, string message) => new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["error"] = new JsonObject { ["code"] = code, ["message"] = message } }.ToJsonString();
    public static string Result(JsonNode? id, JsonNode? result) => new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["result"] = result?.DeepClone() ?? new JsonObject() }.ToJsonString();

    /// <summary>Handles one line from an extension. Returns the line to send back, or null for a notification or a response.</summary>
    public static string? Handle(string line, string extensionId, IReadOnlyCollection<string> granted, IExtensionHostApi host)
    {
        if (line.Length > MaxLine) return Error(null, InvalidRequest, "message too large");
        JsonNode? node;
        try { node = JsonNode.Parse(line); } catch (JsonException) { return Error(null, ParseError, "parse error"); }
        if (node is not JsonObject o || o["jsonrpc"]?.GetValue<string>() != "2.0") return Error(null, InvalidRequest, "not a JSON-RPC 2.0 message");
        if (o["method"] is null) return null; // a response to one of the host's requests
        var id = o["id"]; var method = o["method"] is JsonValue mv && mv.TryGetValue<string>(out var m) ? m : "";
        var p = o["params"] as JsonObject;
        string? Str(string k) => p?[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        string? Respond(JsonNode? result) => id is null ? null : Result(id, result);
        switch (method)
        {
            case "host.notify":
                if (!granted.Contains(ExtensionPermissions.Notify)) return id is null ? null : Error(id, PermissionDenied, "permission denied: " + ExtensionPermissions.Notify);
                var text = Str("text"); var kind = Str("kind") ?? "info";
                if (string.IsNullOrWhiteSpace(text) || text.Length > 300 || text.Any(char.IsControl) || kind is not ("info" or "good" or "warn" or "bad")) return id is null ? null : Error(id, InvalidParams, "text or kind is not valid");
                host.Notify(extensionId, text, kind); return Respond(new JsonObject { ["ok"] = true });
            case "host.getSetting":
                if (!granted.Contains(ExtensionPermissions.ReadSettings)) return id is null ? null : Error(id, PermissionDenied, "permission denied: " + ExtensionPermissions.ReadSettings);
                var key = Str("key");
                if (key is null || !key.StartsWith(ReadablePrefix, StringComparison.Ordinal) || key.Length > 80) return id is null ? null : Error(id, PermissionDenied, "only settings that start with " + ReadablePrefix + " can be read");
                return Respond(new JsonObject { ["value"] = host.ReadSetting(key) });
            case "host.addCommand":
                if (!granted.Contains(ExtensionPermissions.AddCommands)) return id is null ? null : Error(id, PermissionDenied, "permission denied: " + ExtensionPermissions.AddCommands);
                var cid = Str("id"); var title = Str("title");
                if (cid is null || !Regex.IsMatch(cid, "^[a-z0-9._-]{1,40}$") || string.IsNullOrWhiteSpace(title) || title.Length > 80 || title.Any(char.IsControl)) return id is null ? null : Error(id, InvalidParams, "id or title is not valid");
                host.AddCommand(extensionId, cid, title); return Respond(new JsonObject { ["ok"] = true });
            case "host.log":
                if (!granted.Contains(ExtensionPermissions.Log)) return id is null ? null : Error(id, PermissionDenied, "permission denied: " + ExtensionPermissions.Log);
                host.Log(extensionId, (Str("line") ?? "").Replace('\n', ' ')[..Math.Min(300, (Str("line") ?? "").Length)]); return Respond(new JsonObject { ["ok"] = true });
            default:
                return id is null ? null : Error(id, MethodNotFound, "method not found: " + method);
        }
    }

    public static string Request(int id, string method, JsonObject? p = null) => new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = p?.DeepClone() ?? new JsonObject() }.ToJsonString();
}
