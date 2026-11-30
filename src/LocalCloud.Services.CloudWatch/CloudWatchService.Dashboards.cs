using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalCloud.Core;

namespace LocalCloud.Services.CloudWatch;

public sealed partial class CloudWatchService
{
    private static readonly Regex DashboardName = new("^[a-zA-Z0-9_-]{1,255}$", RegexOptions.Compiled);

    private static string CheckDashboardName(string name) =>
        DashboardName.IsMatch(name) ? name : throw new AwsException("InvalidParameterValue", "The dashboard name must be 1 to 255 characters of letters, digits, - and _.");

    private static AwsException NoDashboard(string name) => new("DashboardNotFoundError", $"Dashboard {name} does not exist.", 404);

    /// <summary>Checks a dashboard body the way the console does: an object with a widgets list whose members have a type, a place and a size.</summary>
    private static JsonArray ValidateDashboard(string body)
    {
        var messages = new JsonArray();
        void Add(string path, string text) => messages.Add(new JsonObject { ["DataPath"] = path, ["Message"] = text });
        JsonNode? root;
        try { root = JsonNode.Parse(body); }
        catch (JsonException) { Add("/", "Invalid JSON: the dashboard body could not be read."); return messages; }
        if (root is not JsonObject o) { Add("/", "The dashboard body must be a JSON object."); return messages; }
        if (o["widgets"] is { } widgets && widgets is not JsonArray) Add("/widgets", "widgets must be a list.");
        if (o["widgets"] is JsonArray list)
        {
            if (list.Count > 500) Add("/widgets", "A dashboard can hold at most 500 widgets.");
            for (var i = 0; i < list.Count; i++)
            {
                var path = $"/widgets/{i}";
                if (list[i] is not JsonObject w) { Add(path, "A widget must be an object."); continue; }
                if (w["type"] is not JsonValue t || !t.TryGetValue<string>(out var type) || type.Length == 0) Add(path + "/type", "A widget needs a type.");
                if (w["properties"] is { } props && props is not JsonObject) Add(path + "/properties", "properties must be an object.");
                foreach (var (field, min, max) in new[] { ("x", 0, 23), ("y", 0, int.MaxValue), ("width", 1, 24), ("height", 1, 1000) })
                    if (w[field] is { } n && (n.AsDouble() is not { } d || d < min || d > max || d != Math.Floor(d)))
                        Add($"{path}/{field}", $"{field} must be a whole number between {min} and {(max == int.MaxValue ? "a large value" : max.ToString())}.");
            }
        }
        return messages;
    }

    private JsonObject PutDashboard(AwsContext c, JsonObject j)
    {
        var name = CheckDashboardName(Cw.Text(j, "DashboardName"));
        c.Authorize("cloudwatch:PutDashboard", DashboardArn(c.AccountId, name));
        var body = Cw.Str(j, "DashboardBody") ?? throw Cw.Missing("DashboardBody");
        if (Encoding.UTF8.GetByteCount(body) > CwLimits.MaxDashboardBytes) throw new AwsException("DashboardInvalidInputError", $"The dashboard body is limited to {CwLimits.MaxDashboardBytes} bytes.");
        var problems = ValidateDashboard(body);
        if (problems.Count > 0)
        {
            var where = string.Join("; ", problems.Take(3).Select(m => $"{m?["DataPath"]}: {m?["Message"]}"));
            var e = new AwsException("DashboardInvalidInputError", "The dashboard body is not valid. " + where) { TypePrefix = c.Protocol == WireProtocol.Query ? "" : "com.amazonaws.cloudwatch#" };
            e.JsonDetails["dashboardValidationMessages"] = problems.DeepClone();
            throw e;
        }
        var now = c.Now.ToUnixTimeMilliseconds();
        Db(c).Write(s => s.Put("dashboard", name, new DashboardDoc { Name = name, Body = body, Modified = now }));
        return new JsonObject { ["DashboardValidationMessages"] = new JsonArray() };
    }

    private JsonObject GetDashboard(AwsContext c, JsonObject j)
    {
        var name = CheckDashboardName(Cw.Text(j, "DashboardName"));
        c.Authorize("cloudwatch:GetDashboard", DashboardArn(c.AccountId, name));
        var d = Db(c).Read(s => s.Get<DashboardDoc>("dashboard", name)) ?? throw NoDashboard(name);
        return new JsonObject { ["DashboardArn"] = DashboardArn(c.AccountId, name), ["DashboardBody"] = d.Body, ["DashboardName"] = name };
    }

    private JsonObject ListDashboards(AwsContext c, JsonObject j)
    {
        c.Authorize("cloudwatch:ListDashboards", "*");
        var prefix = Cw.Str(j, "DashboardNamePrefix");
        var token = Cw.Untoken(Cw.Str(j, "NextToken"));
        var all = Db(c).Read(s => s.List<DashboardDoc>("dashboard")).Where(d => prefix is null || d.Name.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(d => d.Name, StringComparer.Ordinal);
        var page = Cw.Page(all, d => d.Name, token.Length == 0 ? null : token, 500, out var next);
        var result = new JsonObject
        {
            ["DashboardEntries"] = new JsonArray(page.Select(d => (JsonNode)new JsonObject
            {
                ["DashboardName"] = d.Name, ["DashboardArn"] = DashboardArn(c.AccountId, d.Name), ["LastModified"] = Cw.Seconds(d.Modified), ["Size"] = Encoding.UTF8.GetByteCount(d.Body),
            }).ToArray()),
        };
        if (next is not null) result["NextToken"] = Cw.Token(next);
        return result;
    }

    private JsonObject DeleteDashboards(AwsContext c, JsonObject j)
    {
        var names = Cw.Strings(j, "DashboardNames");
        if (names.Count is 0 or > 100) throw Cw.Invalid("The collection DashboardNames must have between 1 and 100 members.");
        foreach (var n in names) c.Authorize("cloudwatch:DeleteDashboards", DashboardArn(c.AccountId, CheckDashboardName(n)));
        Db(c).Write(s =>
        {
            foreach (var n in names)
                if (s.Get<DashboardDoc>("dashboard", n) is null) throw NoDashboard(n);
            foreach (var n in names.Distinct(StringComparer.Ordinal)) s.Delete("dashboard", n);
        });
        return new JsonObject();
    }
}
