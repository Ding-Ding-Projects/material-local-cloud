using System.Text.Json.Nodes;

namespace LocalCloud.Services.DynamoDb;

/// <summary>Capacity units by the published rules: reads in 4 KB steps, writes in 1 KB steps, half price for eventually consistent reads, double for transactions.</summary>
internal sealed class CapacityTally
{
    private sealed class Use
    {
        public double Table;
        public double Read;
        public double Write;
        public Dictionary<string, double> Global = new(StringComparer.Ordinal);
        public Dictionary<string, double> Local = new(StringComparer.Ordinal);
        public double Total => Table + Global.Values.Sum() + Local.Values.Sum();
    }

    private readonly string _mode;
    private readonly Dictionary<string, Use> _tables = new(StringComparer.Ordinal);

    public CapacityTally(string? mode)
    {
        _mode = mode ?? "NONE";
        if (_mode is not ("NONE" or "TOTAL" or "INDEXES"))
            throw LocalCloud.Core.AwsException.Invalid($"1 validation error detected: Value '{_mode}' at 'returnConsumedCapacity' failed to satisfy constraint: Member must satisfy enum value set: [INDEXES, TOTAL, NONE]");
    }

    public bool Enabled => _mode != "NONE";

    public static double ReadUnits(long bytes, bool consistent, bool transactional)
    {
        var steps = Math.Max(1, (bytes + 4095) / 4096);
        return transactional ? steps * 2 : consistent ? steps : steps * 0.5;
    }

    public static double WriteUnits(long bytes, bool transactional)
    {
        var steps = Math.Max(1, (bytes + 1023) / 1024);
        return transactional ? steps * 2 : steps;
    }

    private Use Of(string table) => _tables.TryGetValue(table, out var u) ? u : _tables[table] = new Use();

    public void AddRead(string table, double units, TableDef? def = null, string? index = null)
    {
        var use = Of(table);
        use.Read += units;
        AddTo(use, def, index, units);
    }

    public void AddWrite(string table, double units, IReadOnlyDictionary<string, double>? indexUnits = null, TableDef? def = null)
    {
        var use = Of(table);
        use.Write += units + (indexUnits?.Values.Sum() ?? 0);
        use.Table += units;
        if (indexUnits is null || def is null) return;
        foreach (var (name, u) in indexUnits) AddTo(use, def, name, u, true);
    }

    private static void AddTo(Use use, TableDef? def, string? index, double units, bool alreadyCounted = false)
    {
        if (index is null) { if (!alreadyCounted) use.Table += units; return; }
        var local = def?.FindIndex(index)?.Local == true;
        var bucket = local ? use.Local : use.Global;
        bucket[index] = bucket.GetValueOrDefault(index) + units;
    }

    public JsonNode? Single(string table) => Enabled && _tables.TryGetValue(table, out var use) ? Build(table, use) : null;

    public JsonNode? All() => Enabled ? new JsonArray(_tables.Select(p => (JsonNode?)Build(p.Key, p.Value)).ToArray()) : null;

    private JsonObject Build(string table, Use use)
    {
        var o = new JsonObject { ["TableName"] = table, ["CapacityUnits"] = use.Total };
        if (_mode != "INDEXES") return o;
        if (use.Read > 0) o["ReadCapacityUnits"] = use.Read;
        if (use.Write > 0) o["WriteCapacityUnits"] = use.Write;
        o["Table"] = new JsonObject { ["CapacityUnits"] = use.Table };
        if (use.Global.Count > 0) o["GlobalSecondaryIndexes"] = new JsonObject(use.Global.Select(p => KeyValuePair.Create<string, JsonNode?>(p.Key, new JsonObject { ["CapacityUnits"] = p.Value })));
        if (use.Local.Count > 0) o["LocalSecondaryIndexes"] = new JsonObject(use.Local.Select(p => KeyValuePair.Create<string, JsonNode?>(p.Key, new JsonObject { ["CapacityUnits"] = p.Value })));
        return o;
    }
}
