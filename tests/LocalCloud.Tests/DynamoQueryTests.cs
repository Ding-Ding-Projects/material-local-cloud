using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class DynamoQueryTests : DynamoTestBase
{
    private async Task Fill(string table, IEnumerable<string> numbers, string partition = "p")
    {
        foreach (var n in numbers) await Db().PutItemAsync(table, new() { ["pk"] = S(partition), ["sk"] = N(n), ["label"] = S("n" + n) });
    }

    private static readonly IEqualityComparer<string> Comparer = EqualityComparer<string>.Create((a, b) => Oracle.Scale(a!) == Oracle.Scale(b!), x => Oracle.Scale(x).GetHashCode());

    /// <summary>An independent reading of a decimal string, scaled to an integer, to check the order the engine returns.</summary>
    private static class Oracle
    {
        public static System.Numerics.BigInteger Scale(string text)
        {
            var exponent = 0;
            var e = text.IndexOfAny(['e', 'E']);
            if (e >= 0) { exponent = int.Parse(text[(e + 1)..]); text = text[..e]; }
            var negative = text.StartsWith('-');
            text = text.TrimStart('-', '+');
            var point = text.IndexOf('.');
            var fraction = point < 0 ? 0 : text.Length - point - 1;
            var digits = System.Numerics.BigInteger.Parse(text.Replace(".", ""));
            var scaled = digits * System.Numerics.BigInteger.Pow(10, exponent - fraction + 200);
            return negative ? -scaled : scaled;
        }
    }

    private static Dictionary<string, AttributeValue> Values(params (string, AttributeValue)[] pairs) => pairs.ToDictionary(p => p.Item1, p => p.Item2);

    [Fact]
    public async Task Query_orders_numbers_by_value_including_negatives_exponents_and_38_digits()
    {
        await CreateRangeTable();
        var numbers = new[] { "10", "-5", "2", "-100", "0", "1.5", "1E+2", "-0.25", "123456789012345678901234567890123456", "0.00001", "-1E+30", "99999999999999999999999999999999999999" };
        await Fill("events", numbers);
        var result = await Db().QueryAsync(new QueryRequest { TableName = "events", KeyConditionExpression = "pk = :p", ExpressionAttributeValues = Values((":p", S("p"))) });
        Assert.Equal(numbers.OrderBy(Oracle.Scale), result.Items.Select(i => i["sk"].N), Comparer);
        var backwards = await Db().QueryAsync(new QueryRequest { TableName = "events", KeyConditionExpression = "pk = :p", ExpressionAttributeValues = Values((":p", S("p"))), ScanIndexForward = false, Limit = 2 });
        Assert.Equal("99999999999999999999999999999999999999", backwards.Items[0]["sk"].N);
        Assert.Equal("123456789012345678901234567890123456", backwards.Items[1]["sk"].N);
    }

    [Fact]
    public async Task Sort_key_conditions_select_exact_ranges()
    {
        await CreateRangeTable();
        await Fill("events", Enumerable.Range(1, 20).Select(i => i.ToString()));
        async Task<int[]> Run(string condition, params (string, AttributeValue)[] values)
        {
            var all = new List<int>();
            Dictionary<string, AttributeValue>? start = null;
            do
            {
                var page = await Db().QueryAsync(new QueryRequest { TableName = "events", KeyConditionExpression = condition, ExpressionAttributeValues = Values([(":p", S("p")), .. values]), ExclusiveStartKey = start, Limit = 7 });
                all.AddRange(page.Items.Select(i => int.Parse(i["sk"].N)));
                start = page.LastEvaluatedKey is { Count: > 0 } ? page.LastEvaluatedKey : null;
            } while (start is not null);
            return [.. all];
        }
        Assert.Equal(Enumerable.Range(1, 20), await Run("pk = :p"));
        Assert.Equal(new[] { 5 }, await Run("pk = :p AND sk = :a", (":a", N("5"))));
        Assert.Equal(Enumerable.Range(1, 4), await Run("pk = :p AND sk < :a", (":a", N("5"))));
        Assert.Equal(Enumerable.Range(1, 5), await Run("pk = :p AND sk <= :a", (":a", N("5"))));
        Assert.Equal(Enumerable.Range(16, 5), await Run("pk = :p AND sk > :a", (":a", N("15"))));
        Assert.Equal(Enumerable.Range(15, 6), await Run("pk = :p AND sk >= :a", (":a", N("15"))));
        Assert.Equal(Enumerable.Range(8, 5), await Run("pk = :p AND sk BETWEEN :a AND :b", (":a", N("8")), (":b", N("12"))));
    }

    [Fact]
    public async Task Begins_with_works_on_string_sort_keys_with_unusual_characters()
    {
        await CreateRangeTable("names", "S");
        var names = new[] { "app", "apple", "apple pie", "apricot", "apéro", "b", "ap\u0001z", "AP" };
        foreach (var n in names) await Db().PutItemAsync("names", new() { ["pk"] = S("p"), ["sk"] = S(n) });
        var result = await Db().QueryAsync(new QueryRequest { TableName = "names", KeyConditionExpression = "pk = :p AND begins_with(sk, :b)", ExpressionAttributeValues = Values((":p", S("p")), (":b", S("app"))) });
        Assert.Equal(new[] { "app", "apple", "apple pie" }, result.Items.Select(i => i["sk"].S));
        var accent = await Db().QueryAsync(new QueryRequest { TableName = "names", KeyConditionExpression = "pk = :p AND begins_with(sk, :b)", ExpressionAttributeValues = Values((":p", S("p")), (":b", S("apé"))) });
        Assert.Equal("apéro", accent.Items.Single()["sk"].S);
        var everything = await Db().QueryAsync(new QueryRequest { TableName = "names", KeyConditionExpression = "pk = :p", ExpressionAttributeValues = Values((":p", S("p"))) });
        Assert.Equal(names.OrderBy(n => n, StringComparer.Ordinal).Select(n => n), everything.Items.Select(i => i["sk"].S).OrderBy(n => n, StringComparer.Ordinal));
        // Strings sort by UTF-8 bytes, which for these names is ordinal order of the code points.
        Assert.Equal(everything.Items.Select(i => i["sk"].S).ToList(), everything.Items.Select(i => i["sk"].S).OrderBy(n => System.Text.Encoding.UTF8.GetBytes(n), Comparer<byte[]>.Create((a, b) => a.AsSpan().SequenceCompareTo(b))).ToList());
    }

    [Fact]
    public async Task Query_errors_name_the_missing_pieces()
    {
        await CreateRangeTable();
        var db = Db();
        async Task<string> Bad(Action<QueryRequest> change)
        {
            var r = new QueryRequest { TableName = "events", KeyConditionExpression = "pk = :p", ExpressionAttributeValues = Values((":p", S("p"))) };
            change(r);
            var error = await Fails(() => db.QueryAsync(r));
            Assert.Equal("ValidationException", error.ErrorCode);
            return error.Message;
        }
        Assert.Contains("missed key schema element: pk", await Bad(r => { r.KeyConditionExpression = "sk = :p"; r.ExpressionAttributeValues = Values((":p", N("1"))); }));
        Assert.Contains("Query key condition not supported", await Bad(r => r.KeyConditionExpression = "pk > :p"));
        Assert.Contains("Condition parameter type does not match", await Bad(r => r.ExpressionAttributeValues = Values((":p", N("1")))));
        Assert.Contains("Invalid operator used in KeyConditionExpression: OR", await Bad(r => r.KeyConditionExpression = "pk = :p OR sk = :p"));
        Assert.Contains("non-primary key attributes", await Bad(r => r.FilterExpression = "sk > :p"));
        Assert.Contains("does not have the specified index", await Bad(r => r.IndexName = "nope"));
        Assert.Contains("KeyConditionExpression parameter must be specified", await Bad(r => { r.KeyConditionExpression = null; r.ExpressionAttributeValues = null; }));
        Assert.Contains("starting key is invalid", await Bad(r => r.ExclusiveStartKey = new() { ["pk"] = S("p") }));
    }

    [Fact]
    public async Task Filters_projections_counts_and_page_limits_behave()
    {
        await CreateRangeTable();
        await Fill("events", Enumerable.Range(1, 10).Select(i => i.ToString()));
        var db = Db();
        var filtered = await db.QueryAsync(new QueryRequest
        {
            TableName = "events", KeyConditionExpression = "pk = :p", FilterExpression = "contains(label, :c)", ExpressionAttributeValues = Values((":p", S("p")), (":c", S("n1"))), Limit = 3, ProjectionExpression = "sk",
        });
        Assert.Equal(3, filtered.ScannedCount);
        Assert.Equal(new[] { "1", "10" }.Where(x => int.Parse(x) <= 3), filtered.Items.Select(i => i["sk"].N));
        Assert.All(filtered.Items, i => Assert.Single(i));
        Assert.NotEmpty(filtered.LastEvaluatedKey);
        var count = await db.QueryAsync(new QueryRequest { TableName = "events", KeyConditionExpression = "pk = :p", ExpressionAttributeValues = Values((":p", S("p"))), Select = Select.COUNT });
        Assert.Equal(10, count.Count);
        Assert.True(count.Items is null || count.Items.Count == 0);
        var big = new string('x', 100 * 1024);
        for (var i = 0; i < 25; i++) await db.PutItemAsync("events", new() { ["pk"] = S("big"), ["sk"] = N(i.ToString()), ["blob"] = S(big) });
        var first = await db.QueryAsync(new QueryRequest { TableName = "events", KeyConditionExpression = "pk = :p", ExpressionAttributeValues = Values((":p", S("big"))) });
        Assert.InRange(first.Items.Count, 9, 11);
        Assert.NotEmpty(first.LastEvaluatedKey);
        var rest = await db.QueryAsync(new QueryRequest { TableName = "events", KeyConditionExpression = "pk = :p", ExpressionAttributeValues = Values((":p", S("big"))), ExclusiveStartKey = first.LastEvaluatedKey });
        Assert.Equal(25, first.Items.Count + rest.Items.Count + (rest.LastEvaluatedKey is { Count: > 0 } ? (await db.QueryAsync(new QueryRequest { TableName = "events", KeyConditionExpression = "pk = :p", ExpressionAttributeValues = Values((":p", S("big"))), ExclusiveStartKey = rest.LastEvaluatedKey })).Items.Count : 0));
    }

    [Fact]
    public async Task Global_and_local_indexes_keep_their_projections_and_follow_updates()
    {
        await CreateRangeTable("idx", "N", gsi: true, lsi: true);
        var db = Db();
        await db.PutItemAsync("idx", new() { ["pk"] = S("a"), ["sk"] = N("1"), ["gk"] = S("g1"), ["lk"] = S("b"), ["extra"] = S("hidden") });
        await db.PutItemAsync("idx", new() { ["pk"] = S("a"), ["sk"] = N("2"), ["gk"] = S("g1"), ["lk"] = S("a") });
        await db.PutItemAsync("idx", new() { ["pk"] = S("a"), ["sk"] = N("3") });
        var g = await db.QueryAsync(new QueryRequest { TableName = "idx", IndexName = "by-gk", KeyConditionExpression = "gk = :g", ExpressionAttributeValues = Values((":g", S("g1"))) });
        Assert.Equal(new[] { "1", "2" }, g.Items.Select(i => i["sk"].N));
        Assert.DoesNotContain("extra", g.Items[0].Keys);
        Assert.Contains("gk", g.Items[0].Keys);
        var l = await db.QueryAsync(new QueryRequest { TableName = "idx", IndexName = "by-lk", KeyConditionExpression = "pk = :p", ExpressionAttributeValues = Values((":p", S("a"))) });
        Assert.Equal(new[] { "a", "b" }, l.Items.Select(i => i["lk"].S));
        Assert.Contains("extra", l.Items[1].Keys);
        await db.UpdateItemAsync(new UpdateItemRequest { TableName = "idx", Key = new() { ["pk"] = S("a"), ["sk"] = N("1") }, UpdateExpression = "SET gk = :n", ExpressionAttributeValues = Values((":n", S("g2"))) });
        Assert.Equal("2", (await db.QueryAsync(new QueryRequest { TableName = "idx", IndexName = "by-gk", KeyConditionExpression = "gk = :g", ExpressionAttributeValues = Values((":g", S("g1"))) })).Items.Single()["sk"].N);
        Assert.Equal("1", (await db.QueryAsync(new QueryRequest { TableName = "idx", IndexName = "by-gk", KeyConditionExpression = "gk = :g", ExpressionAttributeValues = Values((":g", S("g2"))) })).Items.Single()["sk"].N);
        await db.DeleteItemAsync("idx", new() { ["pk"] = S("a"), ["sk"] = N("2") });
        Assert.Empty((await db.QueryAsync(new QueryRequest { TableName = "idx", IndexName = "by-gk", KeyConditionExpression = "gk = :g", ExpressionAttributeValues = Values((":g", S("g1"))) })).Items);
        var strong = await Fails(() => db.QueryAsync(new QueryRequest { TableName = "idx", IndexName = "by-gk", ConsistentRead = true, KeyConditionExpression = "gk = :g", ExpressionAttributeValues = Values((":g", S("g1"))) }));
        Assert.Contains("Consistent reads are not supported on global secondary indexes", strong.Message);
        var wrongType = await Fails(() => db.PutItemAsync("idx", new() { ["pk"] = S("a"), ["sk"] = N("9"), ["gk"] = N("1") }));
        Assert.Contains("Type mismatch for Index Key gk", wrongType.Message);
    }

    [Fact]
    public async Task Scan_pages_and_parallel_segments_cover_every_item_exactly_once()
    {
        await CreateHashTable();
        var db = Db();
        for (var i = 0; i < 120; i++) await db.PutItemAsync("items", new() { ["pk"] = S("k" + i), ["i"] = N(i.ToString()) });
        var paged = new List<string>();
        Dictionary<string, AttributeValue>? start = null;
        do
        {
            var page = await db.ScanAsync(new ScanRequest { TableName = "items", Limit = 25, ExclusiveStartKey = start });
            paged.AddRange(page.Items.Select(i => i["pk"].S));
            start = page.LastEvaluatedKey is { Count: > 0 } ? page.LastEvaluatedKey : null;
        } while (start is not null);
        Assert.Equal(120, paged.Distinct().Count());
        var seen = new List<string>();
        for (var segment = 0; segment < 4; segment++)
            seen.AddRange((await db.ScanAsync(new ScanRequest { TableName = "items", Segment = segment, TotalSegments = 4 })).Items.Select(i => i["pk"].S));
        Assert.Equal(120, seen.Count);
        Assert.Equal(120, seen.Distinct().Count());
        var filtered = await db.ScanAsync(new ScanRequest { TableName = "items", FilterExpression = "i >= :low AND i < :high", ExpressionAttributeValues = Values((":low", N("10")), (":high", N("20"))) });
        Assert.Equal(10, filtered.Count);
        Assert.Equal(120, filtered.ScannedCount);
        Assert.Contains("must be used together", (await Fails(() => db.ScanAsync(new ScanRequest { TableName = "items", Segment = 1 }))).Message);
        Assert.Contains("must be less than parameter TotalSegments", (await Fails(() => db.ScanAsync(new ScanRequest { TableName = "items", Segment = 4, TotalSegments = 4 }))).Message);
    }

    [Fact]
    public async Task Batch_write_and_batch_get_round_trip_and_reject_duplicates()
    {
        await CreateHashTable();
        await CreateHashTable("others");
        var db = Db();
        var writes = Enumerable.Range(0, 25).Select(i => new WriteRequest(new PutRequest(new() { ["pk"] = S("b" + i), ["v"] = N(i.ToString()) }))).ToList();
        var written = await db.BatchWriteItemAsync(new BatchWriteItemRequest { RequestItems = new() { ["items"] = writes } });
        Assert.Empty(written.UnprocessedItems);
        var got = await db.BatchGetItemAsync(new BatchGetItemRequest
        {
            RequestItems = new() { ["items"] = new KeysAndAttributes { Keys = [new() { ["pk"] = S("b3") }, new() { ["pk"] = S("b4") }, new() { ["pk"] = S("absent") }], ProjectionExpression = "v" } },
        });
        Assert.Equal(new[] { "3", "4" }, got.Responses["items"].Select(i => i["v"].N).Order());
        Assert.Empty(got.UnprocessedKeys);
        await db.BatchWriteItemAsync(new BatchWriteItemRequest { RequestItems = new() { ["items"] = [new WriteRequest(new DeleteRequest(new() { ["pk"] = S("b3") })) ], ["others"] = [new WriteRequest(new PutRequest(new() { ["pk"] = S("o") }))] } });
        Assert.True((await db.GetItemAsync("items", new() { ["pk"] = S("b3") })).Item is null or { Count: 0 });
        Assert.Equal("o", (await db.GetItemAsync("others", new() { ["pk"] = S("o") })).Item["pk"].S);
        var duplicate = await Fails(() => db.BatchWriteItemAsync(new BatchWriteItemRequest { RequestItems = new() { ["items"] = [new WriteRequest(new PutRequest(new() { ["pk"] = S("d") })), new WriteRequest(new DeleteRequest(new() { ["pk"] = S("d") }))] } }));
        Assert.Contains("duplicates", duplicate.Message);
        var tooMany = await Fails(() => db.BatchWriteItemAsync(new BatchWriteItemRequest { RequestItems = new() { ["items"] = Enumerable.Range(0, 26).Select(i => new WriteRequest(new PutRequest(new() { ["pk"] = S("t" + i) }))).ToList() } }));
        Assert.Equal("ValidationException", tooMany.ErrorCode);
        var duplicateGet = await Fails(() => db.BatchGetItemAsync(new BatchGetItemRequest { RequestItems = new() { ["items"] = new KeysAndAttributes { Keys = [new() { ["pk"] = S("x") }, new() { ["pk"] = S("x") }] } } }));
        Assert.Contains("duplicates", duplicateGet.Message);
    }
}
