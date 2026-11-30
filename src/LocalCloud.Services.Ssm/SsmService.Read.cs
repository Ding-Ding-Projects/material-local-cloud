using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Ssm;

public sealed partial class SsmService
{
    // ---- one parameter ----

    private JsonObject Rendered(Principal caller, ParameterEntity p, ParameterVersion v, bool decrypt, string? selector)
    {
        var o = new JsonObject
        {
            ["Name"] = p.Name, ["Type"] = p.Type, ["Value"] = Plain(caller, p, v, decrypt), ["Version"] = v.Version,
            ["LastModifiedDate"] = Time(v.Modified), ["ARN"] = p.Arn, ["DataType"] = v.DataType,
        };
        if (selector is not null) o["Selector"] = ":" + selector;
        return o;
    }

    private static ParameterVersion PickVersion(ParameterEntity p, string? selector)
    {
        if (selector is null) return p.Latest;
        var picked = long.TryParse(selector, out var number) ? p.Versions.FirstOrDefault(v => v.Version == number) : p.Versions.FirstOrDefault(v => v.Labels.Contains(selector));
        return picked ?? throw new AwsException("ParameterVersionNotFound", $"Systems Manager can't find the specified version or label of the parameter: {selector}");
    }

    private JsonObject Reference(AwsContext c, string name, bool decrypt)
    {
        if (!decrypt) throw Validation("WithDecryption flag must be True for retrieving a Secrets Manager secret.");
        var reader = _engine.Shared<Func<AwsContext, string, (string Name, string Arn, string VersionId, string Value, DateTimeOffset Created)>>();
        if (reader is null) throw NotFound();
        (string Name, string Arn, string VersionId, string Value, DateTimeOffset Created) secret;
        try { secret = reader(c, name[ReferencePrefix.Length..]); }
        catch (AwsException e) when (e.Code is "ResourceNotFoundException" or "InvalidRequestException" or "InvalidParameterException") { throw NotFound(); }
        return new JsonObject
        {
            ["Name"] = name, ["Type"] = "SecureString", ["Value"] = secret.Value, ["Version"] = 0, ["LastModifiedDate"] = Time(secret.Created),
            ["ARN"] = ArnOf(c.AccountId, c.Region, name), ["DataType"] = "text",
            ["SourceResult"] = new JsonObject { ["ARN"] = secret.Arn, ["Name"] = secret.Name, ["VersionId"] = secret.VersionId }.ToJsonString(),
        };
    }

    private JsonObject Fetch(AwsContext c, string requested, string action, bool decrypt)
    {
        var (name, selector) = Split(requested);
        if (name.StartsWith(ReferencePrefix, StringComparison.Ordinal) && name.Length > ReferencePrefix.Length)
        {
            c.Authorize("ssm:" + action, ArnOf(c.AccountId, c.Region, name));
            return Reference(c, selector is null ? name : name + ":" + selector, decrypt);
        }
        var hit = Find(c, name, action);
        var version = PickVersion(hit.Parameter, selector);
        return Rendered(c.Principal, hit.Parameter, version, decrypt, selector);
    }

    private JsonObject GetParameter(AwsContext c)
    {
        var parameter = Fetch(c, Required(c, "Name"), "GetParameter", c.Json.Flag("WithDecryption") == true);
        return new JsonObject { ["Parameter"] = parameter };
    }

    private JsonObject GetParameters(AwsContext c)
    {
        var names = (c.Json.Array("Names") ?? throw Validation("Names is required.")).Select(n => n?.GetValue<string>() ?? "").ToList();
        if (names.Count is < 1 or > 10) throw Validation("Names must have between 1 and 10 entries.");
        var decrypt = c.Json.Flag("WithDecryption") == true;
        var found = new JsonArray();
        var invalid = new JsonArray();
        foreach (var name in names)
        {
            try { found.Add(Fetch(c, name, "GetParameters", decrypt)); }
            catch (AwsException e) when (e.Code is "ParameterNotFound" or "ParameterVersionNotFound") { invalid.Add(name); }
        }
        return new JsonObject { ["Parameters"] = found, ["InvalidParameters"] = invalid };
    }

    // ---- by path ----

    private JsonObject GetParametersByPath(AwsContext c)
    {
        var path = Required(c, "Path");
        if (!path.StartsWith('/') || path.Contains("//", StringComparison.Ordinal) || path.Length > 1 && path.EndsWith('/') || !NamePattern.IsMatch(path))
            throw Validation("The Path must be a hierarchy that starts with a slash, such as /app/prod.");
        var recursive = c.Json.Flag("Recursive") == true;
        var decrypt = c.Json.Flag("WithDecryption") == true;
        var limit = Max(c, 10, 10);
        c.Authorize("ssm:GetParametersByPath", ArnOf(c.AccountId, c.Region, path == "/" ? "/" : path).TrimEnd('/'), null, c.AccountId, [("ssm:Recursive", recursive ? "true" : "false")]);
        var filters = Filters(c.Json.Array("ParameterFilters"), pathFilters: false);
        var prefix = path == "/" ? "/" : path + "/";
        var all = Store(c.AccountId, c.Region).Read(s => s.List<ParameterEntity>("parameter"))
            .Where(p => p.Name.StartsWith(prefix, StringComparison.Ordinal) && (recursive || !p.Name[prefix.Length..].Contains('/')) && filters(p))
            .OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
        var marker = Marker(c);
        var rest = marker is null ? all : all.Where(p => string.CompareOrdinal(p.Name, marker) > 0).ToList();
        var page = rest.Take(limit).ToList();
        var body = new JsonObject { ["Parameters"] = new JsonArray(page.Select(p => (JsonNode)Rendered(c.Principal, p, p.Latest, decrypt, null)).ToArray()) };
        if (rest.Count > page.Count) body["NextToken"] = PageToken(page[^1].Name);
        return body;
    }

    /// <summary>Builds a predicate from ParameterFilters. Path filters belong to DescribeParameters only.</summary>
    private static Func<ParameterEntity, bool> Filters(JsonArray? filters, bool pathFilters)
    {
        var tests = new List<Func<ParameterEntity, bool>>();
        foreach (var node in filters ?? [])
        {
            var f = node as JsonObject ?? throw Validation("Every filter must be an object.");
            var key = f.Text("Key") ?? throw Validation("A filter needs a Key.");
            var option = f.Text("Option");
            var values = (f.Array("Values") ?? []).Select(v => v?.GetValue<string>() ?? "").ToList();
            if (values.Count == 0 && key != "Path") throw Validation($"The filter {key} needs at least one value.");
            if (values.Count > 50) throw Validation("A filter may have 50 values at most.");
            switch (key)
            {
                case "Name":
                    if (!pathFilters) throw Validation("The filter key Name is not valid for this operation.");
                    option ??= "Equals";
                    if (option is not ("Equals" or "BeginsWith" or "Contains")) throw Validation($"The option {option} is not valid for the Name filter.");
                    tests.Add(p => values.Any(v => option switch
                    {
                        "BeginsWith" => p.Name.StartsWith(v, StringComparison.Ordinal),
                        "Contains" => p.Name.Contains(v, StringComparison.Ordinal),
                        _ => p.Name == v || p.Name.TrimStart('/') == v.TrimStart('/'),
                    }));
                    break;
                case "Type":
                    tests.Add(p => values.Contains(p.Type));
                    break;
                case "KeyId":
                    tests.Add(p => p.KeyId is not null && values.Contains(p.KeyId));
                    break;
                case "Label":
                    tests.Add(p => p.Versions.Any(v => v.Labels.Any(values.Contains)));
                    break;
                case "Tier":
                    if (!pathFilters) throw Validation("The filter key Tier is not valid for this operation.");
                    tests.Add(p => values.Contains(p.Latest.Tier));
                    break;
                case "DataType":
                    if (!pathFilters) throw Validation("The filter key DataType is not valid for this operation.");
                    tests.Add(p => values.Contains(p.Latest.DataType));
                    break;
                case "Path":
                    if (!pathFilters) throw Validation("The filter key Path is not valid for this operation.");
                    option ??= "OneLevel";
                    if (option is not ("Recursive" or "OneLevel")) throw Validation($"The option {option} is not valid for the Path filter.");
                    tests.Add(p => values.Any(v =>
                    {
                        var prefix = v.TrimEnd('/') + "/";
                        return p.Name.StartsWith(prefix, StringComparison.Ordinal) && (option == "Recursive" || !p.Name[prefix.Length..].Contains('/'));
                    }));
                    break;
                default:
                    if (key.StartsWith("tag:", StringComparison.Ordinal))
                    {
                        var tag = key[4..];
                        tests.Add(p => p.Tags.TryGetValue(tag, out var v) && values.Contains(v));
                        break;
                    }
                    throw Validation($"The filter key {key} is not valid.");
            }
        }
        return p => tests.All(t => t(p));
    }

    // ---- history and description ----

    private JsonObject GetHistory(AwsContext c)
    {
        var hit = Find(c, Required(c, "Name"), "GetParameterHistory");
        var decrypt = c.Json.Flag("WithDecryption") == true;
        var marker = Marker(c);
        var all = hit.Parameter.Versions;
        var start = marker is null ? 0 : all.FindIndex(v => v.Version.ToString() == marker) + 1;
        var page = all.Skip(start).Take(Max(c, 50, 50)).ToList();
        var body = new JsonObject
        {
            ["Parameters"] = new JsonArray(page.Select(v =>
            {
                var o = new JsonObject
                {
                    ["Name"] = hit.Parameter.Name, ["Type"] = hit.Parameter.Type, ["LastModifiedDate"] = Time(v.Modified), ["LastModifiedUser"] = v.ModifiedBy,
                    ["Value"] = Plain(c.Principal, hit.Parameter, v, decrypt), ["Version"] = v.Version, ["Labels"] = Strings(v.Labels), ["Tier"] = v.Tier,
                    ["Policies"] = PolicyList(v), ["DataType"] = v.DataType,
                };
                if (hit.Parameter.KeyId is not null) o["KeyId"] = hit.Parameter.KeyId;
                if (v.Description is not null) o["Description"] = v.Description;
                if (v.AllowedPattern is not null) o["AllowedPattern"] = v.AllowedPattern;
                return (JsonNode)o;
            }).ToArray()),
        };
        if (start + page.Count < all.Count) body["NextToken"] = PageToken(page[^1].Version.ToString());
        return body;
    }

    private JsonObject DescribeParameters(AwsContext c)
    {
        c.Authorize("ssm:DescribeParameters", "*");
        var legacy = c.Json.Array("Filters");
        var filterArray = c.Json.Array("ParameterFilters") ?? [];
        if (legacy is not null)
        {
            // The older Filters carry no option; Name, Type and KeyId only.
            var converted = new JsonArray();
            foreach (var node in legacy)
            {
                var f = node as JsonObject ?? throw Validation("Every filter must be an object.");
                if (f.Text("Key") is not ("Name" or "Type" or "KeyId")) throw Validation("A legacy filter key must be Name, Type or KeyId.");
                converted.Add(new JsonObject { ["Key"] = f.Text("Key"), ["Option"] = f.Text("Key") == "Name" ? "BeginsWith" : null, ["Values"] = f.Array("Values")?.DeepClone() });
            }
            foreach (var n in filterArray) converted.Add(n!.DeepClone());
            filterArray = converted;
        }
        var test = Filters(filterArray, pathFilters: true);
        var all = Store(c.AccountId, c.Region).Read(s => s.List<ParameterEntity>("parameter")).Where(test).OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
        var marker = Marker(c);
        var rest = marker is null ? all : all.Where(p => string.CompareOrdinal(p.Name, marker) > 0).ToList();
        var page = rest.Take(Max(c, 10, 50)).ToList();
        var body = new JsonObject
        {
            ["Parameters"] = new JsonArray(page.Select(p =>
            {
                var v = p.Latest;
                var o = new JsonObject
                {
                    ["Name"] = p.Name, ["ARN"] = p.Arn, ["Type"] = p.Type, ["LastModifiedDate"] = Time(v.Modified), ["LastModifiedUser"] = v.ModifiedBy,
                    ["Version"] = v.Version, ["Tier"] = v.Tier, ["Policies"] = PolicyList(v), ["DataType"] = v.DataType,
                };
                if (p.KeyId is not null) o["KeyId"] = p.KeyId;
                if (v.Description is not null) o["Description"] = v.Description;
                if (v.AllowedPattern is not null) o["AllowedPattern"] = v.AllowedPattern;
                return (JsonNode)o;
            }).ToArray()),
        };
        if (rest.Count > page.Count) body["NextToken"] = PageToken(page[^1].Name);
        return body;
    }
}
