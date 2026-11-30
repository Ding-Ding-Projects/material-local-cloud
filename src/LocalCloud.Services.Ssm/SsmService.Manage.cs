using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Ssm;

public sealed partial class SsmService
{
    // ---- delete ----

    private JsonObject DeleteParameter(AwsContext c)
    {
        var hit = Find(c, Required(c, "Name"), "DeleteParameter");
        hit.Store.Write(s => s.Delete("parameter", hit.Parameter.Name));
        return new JsonObject();
    }

    private JsonObject DeleteParameters(AwsContext c)
    {
        var names = (c.Json.Array("Names") ?? throw Validation("Names is required.")).Select(n => n?.GetValue<string>() ?? "").ToList();
        if (names.Count is < 1 or > 10) throw Validation("Names must have between 1 and 10 entries.");
        var deleted = new JsonArray();
        var invalid = new JsonArray();
        foreach (var name in names.Distinct())
        {
            try
            {
                var hit = Find(c, name, "DeleteParameters");
                hit.Store.Write(s => s.Delete("parameter", hit.Parameter.Name));
                deleted.Add(name);
            }
            catch (AwsException e) when (e.Code == "ParameterNotFound") { invalid.Add(name); }
        }
        return new JsonObject { ["DeletedParameters"] = deleted, ["InvalidParameters"] = invalid };
    }

    // ---- labels ----

    private static bool LabelOk(string label) =>
        LabelPattern.IsMatch(label) && !char.IsDigit(label[0])
        && !label.StartsWith("aws", StringComparison.OrdinalIgnoreCase) && !label.StartsWith("ssm", StringComparison.OrdinalIgnoreCase);

    private static List<string> LabelsIn(AwsContext c)
    {
        var labels = (c.Json.Array("Labels") ?? throw Validation("Labels is required.")).Select(l => l?.GetValue<string>() ?? "").ToList();
        if (labels.Count is < 1 or > 10) throw Validation("Labels must have between 1 and 10 entries.");
        return labels;
    }

    private JsonObject LabelVersion(AwsContext c)
    {
        var labels = LabelsIn(c);
        var wanted = c.Json.Number("ParameterVersion");
        var hit = Find(c, Required(c, "Name"), "LabelParameterVersion");
        var invalid = labels.Where(l => !LabelOk(l)).ToList();
        long applied = 0;
        hit.Store.Write(s =>
        {
            var p = s.Get<ParameterEntity>("parameter", hit.Parameter.Name) ?? throw NotFound();
            var version = wanted is null ? p.Latest : p.Versions.FirstOrDefault(v => v.Version == wanted)
                ?? throw new AwsException("ParameterVersionNotFound", $"Systems Manager can't find the specified version {wanted} of the parameter.");
            var fresh = labels.Except(invalid).Distinct().ToList();
            if (version.Labels.Union(fresh).Count() > 10)
                throw new AwsException("ParameterVersionLabelLimitExceeded", "A parameter version can have 10 labels at most. Remove a label from this version, or use a different version.");
            foreach (var label in fresh)
            {
                // A label sits on one version, so it moves from wherever it was.
                foreach (var other in p.Versions.Where(v => v != version)) other.Labels.Remove(label);
                if (!version.Labels.Contains(label)) version.Labels.Add(label);
            }
            applied = version.Version;
            s.Put("parameter", p.Name, p);
        });
        return new JsonObject { ["InvalidLabels"] = Strings(invalid), ["ParameterVersion"] = applied };
    }

    private JsonObject UnlabelVersion(AwsContext c)
    {
        var labels = LabelsIn(c);
        var wanted = c.Json.Number("ParameterVersion") ?? throw Validation("ParameterVersion is required.");
        var hit = Find(c, Required(c, "Name"), "UnlabelParameterVersion");
        var removed = new List<string>();
        var invalid = new List<string>();
        hit.Store.Write(s =>
        {
            var p = s.Get<ParameterEntity>("parameter", hit.Parameter.Name) ?? throw NotFound();
            var version = p.Versions.FirstOrDefault(v => v.Version == wanted)
                ?? throw new AwsException("ParameterVersionNotFound", $"Systems Manager can't find the specified version {wanted} of the parameter.");
            foreach (var label in labels.Distinct())
                if (version.Labels.Remove(label)) removed.Add(label);
                else invalid.Add(label);
            s.Put("parameter", p.Name, p);
        });
        return new JsonObject { ["RemovedLabels"] = Strings(removed), ["InvalidLabels"] = Strings(invalid) };
    }

    // ---- tags ----

    private Hit ForTags(AwsContext c, string op)
    {
        if (Required(c, "ResourceType") != "Parameter") throw AwsException.NotBuilt("ssm", op + " for " + c.Json.Text("ResourceType"));
        var id = Required(c, "ResourceId");
        try { return Find(c, id, op); }
        catch (AwsException e) when (e.Code == "ParameterNotFound") { throw new AwsException("InvalidResourceId", "The resource ID is not valid. Verify the ID and try again."); }
    }

    private JsonObject AddTags(AwsContext c)
    {
        var hit = ForTags(c, "AddTagsToResource");
        var tags = TagsIn(c.Json, hit.Parameter.Tags);
        hit.Store.Write(s =>
        {
            var p = s.Get<ParameterEntity>("parameter", hit.Parameter.Name) ?? throw NotFound();
            p.Tags = tags;
            s.Put("parameter", p.Name, p);
        });
        return new JsonObject();
    }

    private JsonObject RemoveTags(AwsContext c)
    {
        var hit = ForTags(c, "RemoveTagsFromResource");
        var keys = (c.Json.Array("TagKeys") ?? throw Validation("TagKeys is required.")).Select(k => k?.GetValue<string>() ?? "").ToList();
        hit.Store.Write(s =>
        {
            var p = s.Get<ParameterEntity>("parameter", hit.Parameter.Name) ?? throw NotFound();
            foreach (var key in keys) p.Tags.Remove(key);
            s.Put("parameter", p.Name, p);
        });
        return new JsonObject();
    }

    private JsonObject ListTags(AwsContext c)
    {
        var hit = ForTags(c, "ListTagsForResource");
        return new JsonObject
        {
            ["TagList"] = new JsonArray(hit.Parameter.Tags.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => (JsonNode)new JsonObject { ["Key"] = t.Key, ["Value"] = t.Value }).ToArray()),
        };
    }

    // ---- background: expiration policies ----

    public async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { Sweep(); }
            catch (Exception e) when (e is not OperationCanceledException) { _engine.Log.Add(new RequestRecord(Guid.NewGuid().ToString(), _engine.Clock.Now, "ssm", "sweep-error", "", "", "", "", "", 500, 0, 0, e.GetType().Name + ": " + e.Message, [])); }
            try { await _wake.WaitAsync(TimeSpan.FromSeconds(5), stop); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Deletes parameters whose Expiration policy is due.</summary>
    public void Sweep()
    {
        foreach (var (account, region) in _engine.Stores.Locations(Name))
        {
            var store = Store(account, region);
            var now = _engine.Clock.Now;
            bool Due(ParameterEntity p) => p.Latest.Policies.Any(x => x.Type == "Expiration" && x.Expires <= now);
            if (!store.Read(s => s.List<ParameterEntity>("parameter")).Any(Due)) continue;
            store.Write(s =>
            {
                foreach (var p in s.List<ParameterEntity>("parameter").Where(Due)) s.Delete("parameter", p.Name);
            });
        }
    }
}
