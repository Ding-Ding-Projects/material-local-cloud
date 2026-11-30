using System.Text.Json.Nodes;
using LocalCloud.Desktop.Pages.DynamoDb;

namespace LocalCloud.Desktop.PageChecks;

internal static class DynamoDbChecks
{
    private static JsonObject Item(string pk, string sk, string state, int total) => new()
    {
        ["customer"] = new JsonObject { ["S"] = pk }, ["placed"] = new JsonObject { ["S"] = sk }, ["state"] = new JsonObject { ["S"] = state }, ["total"] = new JsonObject { ["N"] = total.ToString() },
    };

    public static async Task Run(EngineRun run)
    {
        // Pure expression and conversion rules.
        T.Check("table names follow the rules", DynamoExpr.ValidTableName("orders") && !DynamoExpr.ValidTableName("ab") && !DynamoExpr.ValidTableName("has space"));
        T.Check("number text is checked", DynamoExpr.Scalar("N", "12.5")["N"]!.ToString() == "12.5" && Throws(() => DynamoExpr.Scalar("N", "abc")));
        T.Check("boolean text is checked", DynamoExpr.Scalar("BOOL", "True")["BOOL"]!.GetValue<bool>() && Throws(() => DynamoExpr.Scalar("BOOL", "maybe")));
        var spec = new QuerySpec(QueryMode.Query, null, "customer", "S", "cust-1", new SortCondition("placed", "S", "begins_with", "2026-11", ""),
            [new FilterCondition("state", "S", "<>", "draft", ""), new FilterCondition("total", "N", "between", "5", "50"), new FilterCondition("note", "S", "attribute_not_exists", "", "")], 25, false, null);
        var built = DynamoExpr.Build(spec);
        T.Check("key condition is built", built.KeyCondition == "#p = :p AND begins_with(#s, :s0)");
        T.Check("filters are joined with AND", built.Filter == "#f0 <> :f0 AND #f1 BETWEEN :f1a AND :f1b AND attribute_not_exists(#f2)");
        T.Check("names and values are bound", built.Names["#p"]!.ToString() == "customer" && built.Values[":f1b"]!["N"]!.ToString() == "50");
        T.Check("scan has no key condition", DynamoExpr.Build(spec with { Mode = QueryMode.Scan }).KeyCondition is null);
        T.Check("query without a partition attribute is refused", Throws(() => DynamoExpr.Build(spec with { PartitionAttribute = null })));
        var typed = JsonNode.Parse("{\"id\":{\"S\":\"a\"},\"n\":{\"N\":\"3\"},\"ok\":{\"BOOL\":true},\"z\":{\"NULL\":true},\"l\":{\"L\":[{\"S\":\"x\"},{\"N\":\"1\"}]},\"m\":{\"M\":{\"k\":{\"S\":\"v\"}}},\"ss\":{\"SS\":[\"a\",\"b\"]}}")!.AsObject();
        var plain = DynamoExpr.ItemToPlain(typed);
        T.Check("typed item converts to plain JSON", plain["id"]!.ToString() == "a" && plain["n"]!.GetValue<int>() == 3 && plain["l"]!.AsArray().Count == 2 && plain["m"]!["k"]!.ToString() == "v" && plain["ss"]!.AsArray().Count == 2);
        var back = DynamoExpr.ItemFromPlain(plain);
        T.Check("plain JSON converts back, sets become lists", back["id"]!["S"]!.ToString() == "a" && back["n"]!["N"]!.ToString() == "3" && back["ss"]!["L"] is JsonArray);
        T.Check("rows convert both ways", DynamoExpr.ToRowText(typed["ss"]) == "a, b" && DynamoExpr.FromRow("NS", "1, 2")["NS"]!.AsArray().Count == 2 && Throws(() => DynamoExpr.FromRow("NS", "1, x")) && DynamoExpr.FromRow("L", "[{\"S\":\"q\"}]")["L"]!.AsArray().Count == 1 && Throws(() => DynamoExpr.FromRow("M", "[]")));
        T.Check("display shortens lists and maps", DynamoExpr.Display(typed["l"]) == "[2]" && DynamoExpr.Display(typed["m"]) == "{1}" && DynamoExpr.Display(typed["z"]) == "null");

        // Tables.
        var ops = new DynamoDbOps(run.Root);
        T.Check("no tables at first", (await ops.ListAsync()).Count == 0);
        var orders = new TableSpec("orders", "customer", "S", "placed", "S", "PAY_PER_REQUEST", 0, 0, false, "NEW_AND_OLD_IMAGES",
        [
            new IndexSpec("by-state", true, "state", "S", "placed", "S", "ALL"),
            new IndexSpec("by-total", false, "customer", "S", "total", "N", "KEYS_ONLY"),
        ]);
        await ops.CreateAsync(orders, [("team", "shop")]);
        var table = (await ops.ListAsync()).Single();
        T.Check("created table is listed with its keys", table.Name == "orders" && table.Partition == "customer" && table.Sort == "placed" && table.TypeOf("placed") == "S" && table.Billing == "PAY_PER_REQUEST");
        T.Check("indexes are described", table.Indexes.Count == 2 && table.Indexes.Single(i => i.Name == "by-state").Global && !table.Indexes.Single(i => i.Name == "by-total").Global && table.Indexes.Single(i => i.Name == "by-total").Projection == "KEYS_ONLY");
        T.Check("stream is on and has an ARN", table.StreamEnabled && table.StreamView == "NEW_AND_OLD_IMAGES" && table.StreamArn.Length > 0);
        T.Check("table has an ARN and a creation time", table.Arn.EndsWith(":table/orders", StringComparison.Ordinal) && table.Created.Year > 2000);
        T.Check("tags were stored at create", (await ops.TagsAsync(table.Arn))["team"] == "shop");
        T.Check("duplicate table is refused", await T.Throws(() => ops.CreateAsync(orders), "ResourceInUse"));
        T.Check("a sort key attribute without a type is not needed to describe it", (await ops.DescribeAsync("orders")).Items == 0);

        // Items, query, scan, paging.
        var states = new[] { "paid", "shipped", "refunded" };
        for (var c = 0; c < 3; c++)
            for (var d = 1; d <= 10; d++) await ops.PutAsync("orders", Item("cust-" + c, $"2026-11-{d:00}", states[d % 3], d * 10 + c));
        T.Check("thirty items stored", (await ops.RunAsync("orders", Scan(null, 100))).Count == 30);
        var q = await ops.RunAsync("orders", spec with { PartitionValue = "cust-1", Sort = null, Filters = [], Limit = 100 });
        T.Check("query returns one partition", q.Count == 10 && q.Items.All(i => i["customer"]!["S"]!.ToString() == "cust-1"));
        q = await ops.RunAsync("orders", spec with { PartitionValue = "cust-1", Sort = new SortCondition("placed", "S", "begins_with", "2026-11-0", ""), Filters = [], Limit = 100 });
        T.Check("sort key begins_with narrows it", q.Count == 9);
        q = await ops.RunAsync("orders", spec with { PartitionValue = "cust-1", Sort = new SortCondition("placed", "S", "between", "2026-11-02", "2026-11-04"), Filters = [], Limit = 100 });
        T.Check("sort key between narrows it", q.Count == 3);
        q = await ops.RunAsync("orders", spec with { PartitionValue = "cust-1", Sort = null, Filters = [new FilterCondition("state", "S", "=", "paid", "")], Limit = 100 });
        T.Check("a filter keeps scanned count above count", q.Count > 0 && q.Count < q.Scanned && q.Items.All(i => i["state"]!["S"]!.ToString() == "paid"));
        q = await ops.RunAsync("orders", spec with { Index = "by-state", PartitionAttribute = "state", PartitionValue = "paid", Sort = null, Filters = [], Limit = 100 });
        T.Check("query on an index", q.Count > 0 && q.Items.All(i => i["state"]!["S"]!.ToString() == "paid"));
        var pages = 0; var seen = 0; JsonObject? start = null;
        do
        {
            var page = await ops.RunAsync("orders", Scan(start, 7));
            seen += page.Count; pages++; start = page.LastKey;
        } while (start is not null && pages < 20);
        T.Check("paging with the last key reaches every item once", seen == 30 && pages == 5, $"seen {seen} pages {pages}");
        T.Check("a malformed expression value is refused before the call", Throws(() => DynamoExpr.Build(Scan(null, 5) with { Filters = [new FilterCondition("total", "N", "=", "x", "")] })));
        T.Check("querying a missing table fails", await T.Throws(() => ops.RunAsync("nothing", Scan(null, 5)), "ResourceNotFound"));

        // Get, put, delete.
        var key = DynamoDbOps.KeyOf(table, Item("cust-0", "2026-11-05", "", 0));
        var got = await ops.GetAsync("orders", key);
        T.Check("get returns the item", got is not null && got["total"]!["N"]!.ToString() == "50");
        await ops.PutAsync("orders", Item("cust-0", "2026-11-05", "edited", 99));
        T.Check("put replaces it", (await ops.GetAsync("orders", key))!["state"]!["S"]!.ToString() == "edited");
        await ops.DeleteItemAsync("orders", key);
        T.Check("delete removes it", await ops.GetAsync("orders", key) is null);
        var many = (await ops.RunAsync("orders", Scan(null, 100))).Items.Take(28).Select(i => DynamoDbOps.KeyOf(table, i)).ToList();
        T.Check("bulk delete handles more than one batch", await ops.DeleteItemsAsync("orders", many) == 28 && (await ops.RunAsync("orders", Scan(null, 100))).Count == 1);
        T.Check("an item without its key is refused", await T.Throws(() => ops.PutAsync("orders", new JsonObject { ["state"] = new JsonObject { ["S"] = "x" } })));

        // Streams.
        T.Check("stream records were captured", (await ops.StreamRecordsAsync(table.StreamArn, 200)).Count >= 30);

        // Settings, index, TTL, tags.
        await ops.UpdateSettingsAsync(table, "PROVISIONED", 5, 4, true, null);
        await Settle(ops);
        var changed = await ops.DescribeAsync("orders");
        T.Check("billing moves to provisioned with capacity", changed.Billing == "PROVISIONED" && changed.Read == 5 && changed.Write == 4);
        T.Check("deletion protection is on and the stream is off", changed.DeletionProtection && !changed.StreamEnabled);
        T.Check("a protected table cannot be deleted", await T.Throws(() => ops.DeleteAsync("orders")));
        await ops.UpdateSettingsAsync(changed, "PAY_PER_REQUEST", 0, 0, false, null);
        await Settle(ops);
        await ops.AddIndexAsync(await ops.DescribeAsync("orders"), new IndexSpec("by-total-global", true, "total", "N", null, "S", "ALL"));
        T.Check("an index can be added", await T.Until(async () => (await ops.DescribeAsync("orders")).Indexes.Any(i => i.Name == "by-total-global")));
        await Settle(ops);
        await ops.DeleteIndexAsync("orders", "by-total-global");
        T.Check("an index can be deleted", await T.Until(async () => (await ops.DescribeAsync("orders")).Indexes.All(i => i.Name != "by-total-global")));
        await Settle(ops);
        await ops.SetTtlAsync("orders", "expires", true);
        var ttl = await ops.TtlAsync("orders");
        T.Check("TTL is switched on for an attribute", ttl.Status is "ENABLED" or "ENABLING" && ttl.Attribute == "expires");
        await ops.SetTagsAsync(table.Arn, [("env", "dev")]);
        var tags = await ops.TagsAsync(table.Arn);
        T.Check("tags are replaced", tags.Count == 1 && tags["env"] == "dev");

        // Many tables, delete, denied.
        for (var i = 0; i < 4; i++) await ops.CreateAsync(new TableSpec("extra-" + i, "id", "S", null, "S", "PAY_PER_REQUEST", 0, 0, false, null, []));
        T.Check("every table is listed", (await ops.ListAsync()).Count == 5);
        foreach (var t in await ops.ListAsync()) await ops.DeleteAsync(t.Name);
        T.Check("every table can be deleted", await T.Until(async () => (await ops.ListAsync()).Count == 0));
        T.Check("deleting a missing table fails", await T.Throws(() => ops.DeleteAsync("orders"), "ResourceNotFound"));
        using var nobody = await run.NobodyAsync();
        var denied = await T.Failure(() => new DynamoDbOps(nobody).ListAsync());
        T.Check("a user without permission is denied", denied is not null && denied.Code.StartsWith("AccessDenied", StringComparison.Ordinal), denied?.Code);
    }

    private static async Task Settle(DynamoDbOps ops)
    {
        var ok = await T.Until(async () => await ops.DescribeAsync("orders") is { Status: "ACTIVE" } d && d.Indexes.All(i => i.Status == "ACTIVE"), 40);
        if (!ok) T.Check("the table became active again", false, (await ops.DescribeAsync("orders")).Status);
    }

    private static QuerySpec Scan(JsonObject? start, int limit) => new(QueryMode.Scan, null, null, "S", "", null, [], limit, false, start);

    private static bool Throws(Action a)
    {
        try { a(); return false; } catch (FormatException) { return true; }
    }
}
