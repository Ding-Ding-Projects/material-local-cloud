using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalCloud.Core;

namespace LocalCloud.Services.Events;

/// <summary>Turns a matched event into the text a target receives: the whole event, a constant, a path or a template.</summary>
internal static partial class TargetInput
{
    [GeneratedRegex("<([A-Za-z0-9_.-]+)>")]
    private static partial Regex Placeholder();

    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "aws.events.rule-arn", "aws.events.rule-name", "aws.events.event.ingestion-time", "aws.events.event", "aws.events.event.json",
    };

    /// <summary>Walks a path such as <c>$.detail.items[0].id</c>. Returns false when any step is missing.</summary>
    public static bool TryPath(JsonNode root, string path, out JsonNode? found)
    {
        found = root;
        if (!path.StartsWith('$')) return false;
        var i = 1;
        while (i < path.Length)
        {
            if (path[i] == '.')
            {
                var end = i + 1;
                while (end < path.Length && path[end] is not ('.' or '[')) end++;
                var name = path[(i + 1)..end];
                if (name.Length == 0 || found is not JsonObject o || !o.TryGetPropertyValue(name, out found)) return false;
                i = end;
            }
            else if (path[i] == '[')
            {
                var close = path.IndexOf(']', i);
                if (close < 0) return false;
                var inside = path[(i + 1)..close];
                if (inside.Length >= 2 && inside[0] == '\'' && inside[^1] == '\'')
                {
                    if (found is not JsonObject o || !o.TryGetPropertyValue(inside[1..^1], out found)) return false;
                }
                else if (int.TryParse(inside, out var index) && index >= 0)
                {
                    if (found is not JsonArray a || index >= a.Count) return false;
                    found = a[index];
                }
                else return false;
                i = close + 1;
            }
            else return false;
        }
        return true;
    }

    public static bool ValidPath(string path) => path.Length <= 512 && PathShape().IsMatch(path);

    [GeneratedRegex(@"^\$(\.[^.\[\]]+|\['[^']+'\]|\[\d+\])*$")]
    private static partial Regex PathShape();

    public static void CheckTransformer(Dictionary<string, string> paths, string template)
    {
        if (paths.Count > 100) throw new AwsException("ValidationException", "InputPathsMap can hold at most 100 entries.");
        if (template.Length is 0 or > 8192) throw new AwsException("ValidationException", "InputTemplate must be between 1 and 8192 characters.");
        foreach (var (name, path) in paths)
        {
            if (!Regex.IsMatch(name, "^[A-Za-z0-9_-]{1,64}$") || name.StartsWith("aws", StringComparison.OrdinalIgnoreCase))
                throw new AwsException("ValidationException", $"InputPathsMap key {name} is not valid.");
            if (!PathShape().IsMatch(path)) throw new AwsException("ValidationException", $"InvalidInputPath: {path} is not a valid JSONPath.");
        }
        foreach (Match m in Placeholder().Matches(template))
            if (!paths.ContainsKey(m.Groups[1].Value) && !Reserved.Contains(m.Groups[1].Value))
                throw new AwsException("ValidationException", $"InvalidInputTemplate: placeholder {m.Groups[1].Value} is not in InputPathsMap.");
    }

    /// <summary>The payload for one target. Returns null when a path in the target's settings cannot be resolved in this event.</summary>
    public static string? Render(TargetDoc target, JsonObject envelope, string ruleArn, string ruleName, DateTimeOffset ingested)
    {
        if (target.Input is not null) return target.Input;
        if (target.InputPath is not null) return TryPath(envelope, target.InputPath, out var picked) ? (picked?.ToJsonString(Wire.Options) ?? "null") : null;
        if (target.TransformerTemplate is null) return envelope.ToJsonString(Wire.Options);
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["aws.events.rule-arn"] = ruleArn, ["aws.events.rule-name"] = ruleName, ["aws.events.event.ingestion-time"] = ingested.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
            ["aws.events.event.json"] = envelope.ToJsonString(Wire.Options), ["aws.events.event"] = envelope["detail"]?.ToJsonString(Wire.Options) ?? "{}",
        };
        foreach (var (name, path) in target.TransformerPaths)
        {
            if (!TryPath(envelope, path, out var node)) return null;
            values[name] = node is JsonValue v && v.TryGetValue<string>(out var s) ? s : node?.ToJsonString(Wire.Options) ?? "null";
        }
        return Placeholder().Replace(target.TransformerTemplate, m => values.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);
    }
}
