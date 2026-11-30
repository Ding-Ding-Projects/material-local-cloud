using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalCloud.Core;

namespace LocalCloud.Services.Lambda;

// Layers: a named series of immutable versions. A function mounts up to five of them, extracted into /opt.

public sealed partial class LambdaService
{
    private void RegisterLayerRoutes()
    {
        Map("POST", "/2018-10-31/layers/{name}/versions", "PublishLayerVersion", PublishLayerVersion);
        Map("GET", "/2018-10-31/layers/{name}/versions", "ListLayerVersions", ListLayerVersions);
        Map("GET", "/2018-10-31/layers/{name}/versions/{version}", "GetLayerVersion", GetLayerVersion);
        Map("DELETE", "/2018-10-31/layers/{name}/versions/{version}", "DeleteLayerVersion", DeleteLayerVersion);
        Map("GET", "/2018-10-31/layers", "ListLayers", ListLayersOrFind);
        _built.Add("GetLayerVersionByArn");
        Map("POST", "/2018-10-31/layers/{name}/versions/{version}/policy", "AddLayerVersionPermission", AddLayerPermission);
        Map("GET", "/2018-10-31/layers/{name}/versions/{version}/policy", "GetLayerVersionPolicy", GetLayerPolicy);
        Map("DELETE", "/2018-10-31/layers/{name}/versions/{version}/policy/{sid}", "RemoveLayerVersionPermission", RemoveLayerPermission);
    }

    private static string LayerKey(string layer, long version) => $"{layer}/{version:D10}";

    private static string LayerVersionArn(string account, string region, string layer, long version) => LayerArn(account, region, layer) + ":" + version;

    private static string CheckLayerName(string name)
    {
        if (!LayerNamePattern().IsMatch(name)) throw Invalid($"1 validation error detected: Value '{name}' at 'layerName' failed to satisfy constraint: Member must satisfy regular expression pattern: [a-zA-Z0-9-_]+");
        return name;
    }

    private static long ParseLayerVersion(string text) =>
        long.TryParse(text, out var v) && v >= 1 ? v : throw Invalid($"1 validation error detected: Value '{text}' at 'versionNumber' failed to satisfy constraint: Member must have value greater than or equal to 1");

    private static readonly string[] CompatibleRuntimeNames = [.. RuntimeLocator.Identifiers];

    private JsonObject LayerNode(string account, string region, LayerVersionRecord v)
    {
        var node = new JsonObject
        {
            ["LayerVersionArn"] = LayerVersionArn(account, region, v.Layer, v.Version), ["LayerArn"] = LayerArn(account, region, v.Layer), ["Version"] = v.Version,
            ["Description"] = v.Description, ["CreatedDate"] = Stamp(v.Created),
            ["Content"] = new JsonObject { ["CodeSha256"] = v.CodeSha256, ["CodeSize"] = v.CodeSize },
            ["CompatibleRuntimes"] = new JsonArray(v.Runtimes.Select(r => (JsonNode)r).ToArray()),
            ["CompatibleArchitectures"] = new JsonArray(v.Architectures.Select(r => (JsonNode)r).ToArray()),
        };
        if (v.LicenseInfo.Length > 0) node["LicenseInfo"] = v.LicenseInfo;
        return node;
    }

    private async Task PublishLayerVersion(AwsContext c, Dictionary<string, string> args)
    {
        var layer = CheckLayerName(args["name"]);
        c.Authorize("lambda:PublishLayerVersion", LayerArn(c.AccountId, c.Region, layer));
        var b = c.Json;
        RequireObjectKeys(b, "PublishLayerVersion", "Content", "Description", "LicenseInfo", "CompatibleRuntimes", "CompatibleArchitectures");
        var description = Str(b, "Description") ?? "";
        if (description.Length > 256) throw Invalid($"1 validation error detected: Value at 'description' failed to satisfy constraint: Member must have length less than or equal to 256");
        var license = Str(b, "LicenseInfo") ?? "";
        if (license.Length > 512) throw Invalid("1 validation error detected: Value at 'licenseInfo' failed to satisfy constraint: Member must have length less than or equal to 512");
        var runtimes = new List<string>();
        if (b.Array("CompatibleRuntimes") is { } runtimeArray)
        {
            if (runtimeArray.Count > 15) throw Invalid("1 validation error detected: Value at 'compatibleRuntimes' failed to satisfy constraint: Member must have length less than or equal to 15");
            foreach (var item in runtimeArray)
            {
                var r = item?.GetValue<string>() ?? "";
                _ = RuntimeLocator.Get(r);
                runtimes.Add(r);
            }
        }
        var architectures = new List<string>();
        if (b.Array("CompatibleArchitectures") is { } archArray)
            foreach (var item in archArray)
            {
                var a = item?.GetValue<string>() ?? "";
                if (a is not ("x86_64" or "arm64")) throw Invalid($"1 validation error detected: Value '{a}' at 'compatibleArchitectures' failed to satisfy constraint: Member must satisfy enum value set: [x86_64, arm64]");
                architectures.Add(a);
            }
        var (blob, size, sha) = await ReadCodeAsync(c, b.Object("Content") ?? throw Invalid("Content is required."));
        var now = c.Now;
        var record = c.Store().Write(s =>
        {
            var header = s.Get<LayerRecord>("layer", layer) ?? new LayerRecord { Name = layer };
            var version = header.NextVersion++;
            s.Put("layer", layer, header);
            var created = new LayerVersionRecord
            {
                Layer = layer, Version = version, Description = description, LicenseInfo = license, Runtimes = runtimes, Architectures = architectures,
                CodeSha256 = sha, CodeSize = size, CodeBlob = blob, Created = now, RevisionId = NewRevision(),
            };
            s.Put("layerversion", LayerKey(layer, version), created);
            return created;
        });
        await Reply(c, LayerNode(c.AccountId, c.Region, record), 201);
    }

    private Task ListLayerVersions(AwsContext c, Dictionary<string, string> args)
    {
        var layer = CheckLayerName(args["name"]);
        c.Authorize("lambda:ListLayerVersions", LayerArn(c.AccountId, c.Region, layer));
        var runtime = c.Http.Request.Query["CompatibleRuntime"].ToString();
        var arch = c.Http.Request.Query["CompatibleArchitecture"].ToString();
        var all = c.Store().Read(s => s.List<LayerVersionRecord>("layerversion", layer + "/")).Where(v => !v.Deleted).OrderByDescending(v => v.Version)
            .Where(v => runtime.Length == 0 || v.Runtimes.Contains(runtime)).Where(v => arch.Length == 0 || v.Architectures.Contains(arch)).ToList();
        var (page, next) = Page(all, v => (long.MaxValue - v.Version).ToString("D19"), Marker(c), MaxItems(c, 50, 50));
        var body = new JsonObject { ["LayerVersions"] = new JsonArray(page.Select(v => (JsonNode)LayerNode(c.AccountId, c.Region, v)).ToArray()) };
        if (next is not null) body["NextMarker"] = next;
        return Reply(c, body);
    }

    private Task GetLayerVersion(AwsContext c, Dictionary<string, string> args)
    {
        var layer = CheckLayerName(args["name"]);
        var version = ParseLayerVersion(args["version"]);
        c.Authorize("lambda:GetLayerVersion", LayerArn(c.AccountId, c.Region, layer));
        var record = c.Store().Read(s => s.Get<LayerVersionRecord>("layerversion", LayerKey(layer, version)));
        if (record is null || record.Deleted) throw Missing($"Layer version {LayerVersionArn(c.AccountId, c.Region, layer, version)} does not exist.");
        return Reply(c, LayerNode(c.AccountId, c.Region, record));
    }

    private Task ListLayersOrFind(AwsContext c, Dictionary<string, string> args)
    {
        if (c.Http.Request.Query["find"].ToString() == "LayerVersion")
        {
            c.Operation = "GetLayerVersionByArn";
            var arn = c.Http.Request.Query["Arn"].ToString();
            var parts = arn.Split(':');
            if (parts.Length != 8 || parts[2] != "lambda" || parts[5] != "layer" || !long.TryParse(parts[7], out var version))
                throw Invalid($"1 validation error detected: Value '{arn}' at 'arn' failed to satisfy constraint: Member must satisfy regular expression pattern: arn:[a-zA-Z0-9-]+:lambda:[a-zA-Z0-9-]+:\\d{{12}}:layer:[a-zA-Z0-9-_]+:[0-9]+");
            if (parts[3] != c.Region || parts[4] != c.AccountId) throw Missing($"Layer version {arn} does not exist.");
            c.Authorize("lambda:GetLayerVersion", LayerArn(c.AccountId, c.Region, parts[6]));
            var record = c.Store().Read(s => s.Get<LayerVersionRecord>("layerversion", LayerKey(parts[6], version)));
            if (record is null || record.Deleted) throw Missing($"Layer version {arn} does not exist.");
            return Reply(c, LayerNode(c.AccountId, c.Region, record));
        }
        c.Authorize("lambda:ListLayers", "*");
        var runtime = c.Http.Request.Query["CompatibleRuntime"].ToString();
        var arch = c.Http.Request.Query["CompatibleArchitecture"].ToString();
        var newest = c.Store().Read(s => s.List<LayerVersionRecord>("layerversion")).Where(v => !v.Deleted)
            .GroupBy(v => v.Layer, StringComparer.Ordinal).Select(g => g.OrderByDescending(v => v.Version).First())
            .Where(v => runtime.Length == 0 || v.Runtimes.Contains(runtime)).Where(v => arch.Length == 0 || v.Architectures.Contains(arch))
            .OrderBy(v => v.Layer, StringComparer.Ordinal).ToList();
        var (page, next) = Page(newest, v => v.Layer, Marker(c), MaxItems(c, 50, 50));
        var body = new JsonObject
        {
            ["Layers"] = new JsonArray(page.Select(v => (JsonNode)new JsonObject
            {
                ["LayerName"] = v.Layer, ["LayerArn"] = LayerArn(c.AccountId, c.Region, v.Layer), ["LatestMatchingVersion"] = LayerNode(c.AccountId, c.Region, v),
            }).ToArray()),
        };
        if (next is not null) body["NextMarker"] = next;
        return Reply(c, body);
    }

    private Task DeleteLayerVersion(AwsContext c, Dictionary<string, string> args)
    {
        var layer = CheckLayerName(args["name"]);
        var version = ParseLayerVersion(args["version"]);
        c.Authorize("lambda:DeleteLayerVersion", LayerArn(c.AccountId, c.Region, layer));
        // Deleting a version that does not exist succeeds, as in AWS. Functions that already use it keep running.
        c.Store().Write(s =>
        {
            if (s.Get<LayerVersionRecord>("layerversion", LayerKey(layer, version)) is { } record)
            {
                record.Deleted = true;
                s.Put("layerversion", LayerKey(layer, version), record);
            }
        });
        return NoContent(c, 204);
    }

    // ---------------------------------------------------------------- layer version permissions

    private static string LayerPolicyDocument(LayerVersionRecord v) => new JsonObject
    {
        ["Version"] = "2012-10-17", ["Id"] = "default", ["Statement"] = new JsonArray(v.Statements.Select(s => JsonNode.Parse(s.Document)!).ToArray()),
    }.ToJsonString(Wire.Options);

    private Task AddLayerPermission(AwsContext c, Dictionary<string, string> args)
    {
        var layer = CheckLayerName(args["name"]);
        var version = ParseLayerVersion(args["version"]);
        var arn = LayerVersionArn(c.AccountId, c.Region, layer, version);
        c.Authorize("lambda:AddLayerVersionPermission", LayerArn(c.AccountId, c.Region, layer));
        var b = c.Json;
        var sid = Str(b, "StatementId") ?? throw Invalid("StatementId is required.");
        var action = Str(b, "Action") ?? throw Invalid("Action is required.");
        var principal = Str(b, "Principal") ?? throw Invalid("Principal is required.");
        if (!Regex.IsMatch(sid, @"^[a-zA-Z0-9-_]+$") || sid.Length > 100) throw Invalid($"1 validation error detected: Value '{sid}' at 'statementId' failed to satisfy constraint: Member must satisfy regular expression pattern: ([a-zA-Z0-9-_]+)");
        if (action != "lambda:GetLayerVersion") throw Invalid($"1 validation error detected: Value '{action}' at 'action' failed to satisfy constraint: Member must satisfy regular expression pattern: lambda:GetLayerVersion");
        if (principal != "*" && !Regex.IsMatch(principal, @"^\d{12}$")) throw Invalid($"1 validation error detected: Value '{principal}' at 'principal' failed to satisfy constraint: Member must satisfy regular expression pattern: \\d{{12}}|\\*|arn:(aws[a-zA-Z-]*):iam::\\d{{12}}:root");
        var statement = new JsonObject
        {
            ["Sid"] = sid, ["Effect"] = "Allow", ["Principal"] = principal == "*" ? "*" : new JsonObject { ["AWS"] = $"arn:aws:iam::{principal}:root" }, ["Action"] = action, ["Resource"] = arn,
        };
        if (Str(b, "OrganizationId") is { } org) statement["Condition"] = new JsonObject { ["StringEquals"] = new JsonObject { ["aws:PrincipalOrgID"] = org } };
        var text = statement.ToJsonString(Wire.Options);
        var revision = c.Store().Write(s =>
        {
            var record = s.Get<LayerVersionRecord>("layerversion", LayerKey(layer, version));
            if (record is null || record.Deleted) throw Missing($"Layer version {arn} does not exist.");
            if (Str(b, "RevisionId") is { } want && want != record.RevisionId) throw Precondition("The Revision Id provided does not match the latest Revision Id. Call the GetLayerPolicy API to retrieve the latest Revision Id");
            if (record.Statements.Any(x => x.Sid == sid)) throw Conflict($"The statement id ({sid}) provided already exists. Please provide a new statement id, or remove the existing statement.");
            record.Statements.Add(new PolicyStatement { Sid = sid, Document = text });
            record.RevisionId = NewRevision();
            s.Put("layerversion", LayerKey(layer, version), record);
            return record.RevisionId;
        });
        return Reply(c, new JsonObject { ["Statement"] = text, ["RevisionId"] = revision }, 201);
    }

    private Task GetLayerPolicy(AwsContext c, Dictionary<string, string> args)
    {
        var layer = CheckLayerName(args["name"]);
        var version = ParseLayerVersion(args["version"]);
        var arn = LayerVersionArn(c.AccountId, c.Region, layer, version);
        c.Authorize("lambda:GetLayerVersionPolicy", LayerArn(c.AccountId, c.Region, layer));
        var record = c.Store().Read(s => s.Get<LayerVersionRecord>("layerversion", LayerKey(layer, version)));
        if (record is null || record.Deleted) throw Missing($"Layer version {arn} does not exist.");
        if (record.Statements.Count == 0) throw Missing("No policy is associated with the given resource.");
        return Reply(c, new JsonObject { ["Policy"] = LayerPolicyDocument(record), ["RevisionId"] = record.RevisionId });
    }

    private Task RemoveLayerPermission(AwsContext c, Dictionary<string, string> args)
    {
        var layer = CheckLayerName(args["name"]);
        var version = ParseLayerVersion(args["version"]);
        var arn = LayerVersionArn(c.AccountId, c.Region, layer, version);
        c.Authorize("lambda:RemoveLayerVersionPermission", LayerArn(c.AccountId, c.Region, layer));
        c.Store().Write(s =>
        {
            var record = s.Get<LayerVersionRecord>("layerversion", LayerKey(layer, version));
            if (record is null || record.Deleted) throw Missing($"Layer version {arn} does not exist.");
            if (c.Http.Request.Query["RevisionId"].ToString() is { Length: > 0 } want && want != record.RevisionId) throw Precondition("The Revision Id provided does not match the latest Revision Id. Call the GetLayerPolicy API to retrieve the latest Revision Id");
            if (record.Statements.RemoveAll(x => x.Sid == args["sid"]) == 0) throw Missing($"No policy is associated with the given resource.");
            record.RevisionId = NewRevision();
            s.Put("layerversion", LayerKey(layer, version), record);
        });
        return NoContent(c, 204);
    }
}
