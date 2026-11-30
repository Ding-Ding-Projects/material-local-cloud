using System.Net;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class DynamoItemTests : DynamoTestBase
{
    [Fact]
    public async Task Put_get_and_delete_round_trip_every_value_type()
    {
        await CreateHashTable();
        var db = Db();
        var item = new Dictionary<string, AttributeValue>
        {
            ["pk"] = S("a"), ["s"] = S("text"), ["n"] = N("12.50"), ["b"] = new() { B = new MemoryStream([1, 2, 3]) }, ["t"] = new() { BOOL = true }, ["z"] = new() { NULL = true },
            ["ss"] = new() { SS = ["x", "y"] }, ["ns"] = new() { NS = ["1", "2.5"] }, ["bs"] = new() { BS = [new MemoryStream([9]), new MemoryStream([8])] },
            ["l"] = new() { L = [S("one"), N("2"), new AttributeValue { L = [S("deep")] }] }, ["m"] = new() { M = new() { ["k"] = S("v"), ["inner"] = new AttributeValue { M = new() { ["q"] = N("1") } } } },
        };
        await db.PutItemAsync("items", item);
        var read = (await db.GetItemAsync("items", new() { ["pk"] = S("a") })).Item;
        Assert.Equal("text", read["s"].S);
        Assert.Equal("12.5", read["n"].N);
        Assert.Equal(new byte[] { 1, 2, 3 }, read["b"].B.ToArray());
        Assert.True(read["t"].BOOL);
        Assert.True(read["z"].NULL);
        Assert.Equal(new[] { "x", "y" }, read["ss"].SS.Order());
        Assert.Equal(new[] { "1", "2.5" }, read["ns"].NS.Order());
        Assert.Equal(2, read["bs"].BS.Count);
        Assert.Equal("deep", read["l"].L[2].L[0].S);
        Assert.Equal("1", read["m"].M["inner"].M["q"].N);
        var deleted = await db.DeleteItemAsync(new DeleteItemRequest { TableName = "items", Key = new() { ["pk"] = S("a") }, ReturnValues = ReturnValue.ALL_OLD });
        Assert.Equal("text", deleted.Attributes["s"].S);
        var gone = (await db.GetItemAsync("items", new() { ["pk"] = S("a") })).Item;
        Assert.True(gone is null || gone.Count == 0);
    }

    [Fact]
    public async Task Missing_table_and_bad_keys_report_the_exact_error_codes()
    {
        await CreateHashTable();
        var db = Db();
        Assert.Equal("ResourceNotFoundException", (await Fails(() => db.GetItemAsync("nothing", new() { ["pk"] = S("a") }))).ErrorCode);
        var wrongType = await Fails(() => db.PutItemAsync("items", new() { ["pk"] = N("1") }));
        Assert.Equal("ValidationException", wrongType.ErrorCode);
        Assert.Contains("Type mismatch for key pk expected: S actual: N", wrongType.Message);
        Assert.Contains("Missing the key pk", (await Fails(() => db.PutItemAsync("items", new() { ["x"] = S("1") }))).Message);
        Assert.Contains("empty string", (await Fails(() => db.PutItemAsync("items", new() { ["pk"] = S("") }))).Message);
        Assert.Contains("does not match the schema", (await Fails(() => db.GetItemAsync("items", new() { ["pk"] = S("a"), ["extra"] = S("b") }))).Message);
        Assert.Contains("does not match the schema", (await Fails(() => db.GetItemAsync("items", new() { ["pk"] = N("1") }))).Message);
    }

    [Fact]
    public async Task An_item_over_400_kilobytes_is_refused()
    {
        await CreateHashTable();
        var error = await Fails(() => Db().PutItemAsync("items", new() { ["pk"] = S("big"), ["data"] = S(new string('x', 400 * 1024)) }));
        Assert.Equal("ValidationException", error.ErrorCode);
        Assert.Contains("Item size has exceeded the maximum allowed size", error.Message);
        await Db().PutItemAsync("items", new() { ["pk"] = S("ok"), ["data"] = S(new string('x', 400 * 1024 - 20)) });
    }

    [Fact]
    public async Task Nesting_deeper_than_32_levels_is_refused()
    {
        await CreateHashTable();
        AttributeValue Nest(int depth) => depth == 0 ? S("leaf") : new AttributeValue { M = new() { ["n"] = Nest(depth - 1) } };
        await Db().PutItemAsync("items", new() { ["pk"] = S("deep"), ["d"] = Nest(30) });
        var error = await Fails(() => Db().PutItemAsync("items", new() { ["pk"] = S("deeper"), ["d"] = Nest(40) }));
        Assert.Contains("Nesting Levels", error.Message);
    }

    [Fact]
    public async Task A_condition_that_does_not_hold_leaves_the_item_alone_and_can_return_it()
    {
        await CreateHashTable();
        var db = Db();
        await db.PutItemAsync("items", new() { ["pk"] = S("a"), ["v"] = N("1") });
        var error = await Assert.ThrowsAsync<ConditionalCheckFailedException>(() => db.PutItemAsync(new PutItemRequest
        {
            TableName = "items", Item = new() { ["pk"] = S("a"), ["v"] = N("2") }, ConditionExpression = "attribute_not_exists(pk)",
            ReturnValuesOnConditionCheckFailure = ReturnValuesOnConditionCheckFailure.ALL_OLD,
        }));
        Assert.Equal("1", error.Item["v"].N);
        Assert.Equal("1", (await db.GetItemAsync("items", new() { ["pk"] = S("a") })).Item["v"].N);
        await db.PutItemAsync(new PutItemRequest { TableName = "items", Item = new() { ["pk"] = S("a"), ["v"] = N("3") }, ConditionExpression = "v = :old", ExpressionAttributeValues = new() { [":old"] = N("1") } });
        Assert.Equal("3", (await db.GetItemAsync("items", new() { ["pk"] = S("a") })).Item["v"].N);
    }

    [Fact]
    public async Task Update_expressions_set_remove_add_and_delete()
    {
        await CreateHashTable();
        var db = Db();
        await db.PutItemAsync("items", new()
        {
            ["pk"] = S("u"), ["count"] = N("5"), ["tags"] = new() { SS = ["a", "b", "c"] }, ["obsolete"] = S("gone"), ["arr"] = new() { L = [S("0"), S("1"), S("2")] },
            ["doc"] = new() { M = new() { ["x"] = N("1") } },
        });
        var result = await db.UpdateItemAsync(new UpdateItemRequest
        {
            TableName = "items", Key = new() { ["pk"] = S("u") }, ReturnValues = ReturnValue.ALL_NEW,
            UpdateExpression = "SET #c = #c + :one, doc.y = :y, fresh = if_not_exists(fresh, :f), arr[0] = :zero REMOVE obsolete, arr[1] ADD tags :newtag",
            ExpressionAttributeNames = new() { ["#c"] = "count" },
            ExpressionAttributeValues = new()
            {
                [":one"] = N("1"), [":y"] = S("why"), [":f"] = S("first"), [":zero"] = S("zero"),
                [":newtag"] = new() { SS = ["d"] },
            },
        });
        var item = result.Attributes;
        Assert.Equal("6", item["count"].N);
        Assert.Equal("why", item["doc"].M["y"].S);
        Assert.Equal("first", item["fresh"].S);
        Assert.False(item.ContainsKey("obsolete"));
        Assert.Equal(new[] { "zero", "2" }, item["arr"].L.Select(v => v.S));
        var appended = await db.UpdateItemAsync(new UpdateItemRequest { TableName = "items", Key = new() { ["pk"] = S("u") }, ReturnValues = ReturnValue.ALL_NEW, UpdateExpression = "SET arr = list_append(arr, :more)", ExpressionAttributeValues = new() { [":more"] = new() { L = [S("3")] } } });
        Assert.Equal(new[] { "zero", "2", "3" }, appended.Attributes["arr"].L.Select(v => v.S));
        Assert.Equal(new[] { "a", "b", "c", "d" }, item["tags"].SS.Order());
        var dropped = await db.UpdateItemAsync(new UpdateItemRequest { TableName = "items", Key = new() { ["pk"] = S("u") }, ReturnValues = ReturnValue.ALL_NEW, UpdateExpression = "DELETE tags :dropped", ExpressionAttributeValues = new() { [":dropped"] = new() { SS = ["a"] } } });
        Assert.Equal(new[] { "b", "c", "d" }, dropped.Attributes["tags"].SS.Order());
    }

    [Fact]
    public async Task Update_returns_only_updated_attributes_when_asked_and_creates_missing_items()
    {
        await CreateHashTable();
        var db = Db();
        var created = await db.UpdateItemAsync(new UpdateItemRequest
        {
            TableName = "items", Key = new() { ["pk"] = S("new") }, UpdateExpression = "SET a = :a, doc = :d", ReturnValues = ReturnValue.UPDATED_NEW,
            ExpressionAttributeValues = new() { [":a"] = N("1"), [":d"] = new AttributeValue { M = new() { ["k"] = S("v") } } },
        });
        Assert.Equal(new[] { "a", "doc" }, created.Attributes.Keys.Order());
        var nested = await db.UpdateItemAsync(new UpdateItemRequest
        {
            TableName = "items", Key = new() { ["pk"] = S("new") }, UpdateExpression = "SET doc.k = :v", ReturnValues = ReturnValue.UPDATED_OLD,
            ExpressionAttributeValues = new() { [":v"] = S("changed") },
        });
        Assert.Equal("v", nested.Attributes["doc"].M["k"].S);
    }

    [Fact]
    public async Task Bad_update_and_condition_expressions_report_validation_errors()
    {
        await CreateHashTable();
        var db = Db();
        await db.PutItemAsync("items", new() { ["pk"] = S("e"), ["n"] = N("1"), ["s"] = S("x") });
        async Task<string> Update(string expression, Dictionary<string, string>? names = null, Dictionary<string, AttributeValue>? values = null)
        {
            var error = await Fails(() => db.UpdateItemAsync(new UpdateItemRequest { TableName = "items", Key = new() { ["pk"] = S("e") }, UpdateExpression = expression, ExpressionAttributeNames = names, ExpressionAttributeValues = values }));
            Assert.Equal("ValidationException", error.ErrorCode);
            return error.Message;
        }
        Assert.Contains("Syntax error", await Update("SET n ="));
        Assert.Contains("reserved keyword: name", await Update("SET name = :v", null, new() { [":v"] = S("a") }));
        Assert.Contains("expression attribute value used in expression is not defined; attribute value: :v", await Update("SET n = :v"));
        Assert.Contains("unused in expressions: keys: {:extra}", await Update("SET n = :v", null, new() { [":v"] = N("1"), [":extra"] = N("2") }));
        Assert.Contains("Two document paths overlap", await Update("SET a.b = :v, a = :v", null, new() { [":v"] = N("1") }));
        Assert.Contains("can only be used once", await Update("SET n = :v SET s = :v", null, new() { [":v"] = N("1") }));
        Assert.Contains("part of the key", await Update("SET pk = :v", null, new() { [":v"] = S("z") }));
        Assert.Contains("incorrect data type", await Update("SET n = s + :v", null, new() { [":v"] = N("1") }));
        Assert.Contains("document path provided in the update expression is invalid", await Update("SET absent.child = :v", null, new() { [":v"] = N("1") }));
        var condition = await Fails(() => db.PutItemAsync(new PutItemRequest { TableName = "items", Item = new() { ["pk"] = S("e") }, ConditionExpression = "n BETWEEN :hi AND :lo", ExpressionAttributeValues = new() { [":hi"] = N("9"), [":lo"] = N("1") } }));
        Assert.Contains("BETWEEN operator requires upper bound", condition.Message);
    }

    [Fact]
    public async Task Fifty_parallel_atomic_increments_add_up_exactly()
    {
        await CreateHashTable();
        var db = Db();
        await db.PutItemAsync("items", new() { ["pk"] = S("counter"), ["n"] = N("0") });
        await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => db.UpdateItemAsync(new UpdateItemRequest
        {
            TableName = "items", Key = new() { ["pk"] = S("counter") }, UpdateExpression = "ADD n :one", ExpressionAttributeValues = new() { [":one"] = N("1") },
        })));
        Assert.Equal("50", (await db.GetItemAsync("items", new() { ["pk"] = S("counter") })).Item["n"].N);
    }

    [Fact]
    public async Task A_conditional_put_race_has_exactly_one_winner()
    {
        await CreateHashTable();
        var db = Db();
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(async i =>
        {
            try
            {
                await db.PutItemAsync(new PutItemRequest { TableName = "items", Item = new() { ["pk"] = S("race"), ["who"] = N(i.ToString()) }, ConditionExpression = "attribute_not_exists(pk)" });
                return true;
            }
            catch (ConditionalCheckFailedException) { return false; }
        }));
        Assert.Single(results, r => r);
    }

    [Fact]
    public async Task Items_and_tables_survive_a_restart()
    {
        await CreateRangeTable(gsi: true);
        await Db().PutItemAsync("events", new() { ["pk"] = S("a"), ["sk"] = N("1"), ["gk"] = S("g") });
        await Engine.RestartAsync();
        var read = await Db().GetItemAsync("events", new() { ["pk"] = S("a"), ["sk"] = N("1") });
        Assert.Equal("g", read.Item["gk"].S);
        var viaIndex = await Db().QueryAsync(new QueryRequest { TableName = "events", IndexName = "by-gk", KeyConditionExpression = "gk = :g", ExpressionAttributeValues = new() { [":g"] = S("g") } });
        Assert.Single(viaIndex.Items);
    }

    [Fact]
    public async Task Projection_expressions_return_only_the_wanted_paths()
    {
        await CreateHashTable();
        var db = Db();
        await db.PutItemAsync("items", new() { ["pk"] = S("p"), ["a"] = N("1"), ["b"] = S("2"), ["doc"] = new() { M = new() { ["x"] = S("1"), ["y"] = S("2") } }, ["arr"] = new() { L = [S("0"), S("1")] } });
        var item = (await db.GetItemAsync(new GetItemRequest { TableName = "items", Key = new() { ["pk"] = S("p") }, ProjectionExpression = "a, doc.x, arr[1]" })).Item;
        Assert.Equal(new[] { "a", "arr", "doc" }, item.Keys.Order());
        Assert.Single(item["doc"].M);
        Assert.Equal("1", item["arr"].L.Single().S);
        var legacy = (await db.GetItemAsync(new GetItemRequest { TableName = "items", Key = new() { ["pk"] = S("p") }, AttributesToGet = ["b"] })).Item;
        Assert.Equal("2", legacy["b"].S);
    }

    [Fact]
    public async Task Consumed_capacity_follows_the_published_arithmetic()
    {
        await CreateHashTable();
        var db = Db();
        var write = await db.PutItemAsync(new PutItemRequest { TableName = "items", Item = new() { ["pk"] = S("c"), ["data"] = S(new string('x', 2500)) }, ReturnConsumedCapacity = ReturnConsumedCapacity.TOTAL });
        Assert.Equal(3, write.ConsumedCapacity.CapacityUnits);
        var eventual = await db.GetItemAsync(new GetItemRequest { TableName = "items", Key = new() { ["pk"] = S("c") }, ReturnConsumedCapacity = ReturnConsumedCapacity.TOTAL });
        Assert.Equal(0.5, eventual.ConsumedCapacity.CapacityUnits);
        var strong = await db.GetItemAsync(new GetItemRequest { TableName = "items", Key = new() { ["pk"] = S("c") }, ConsistentRead = true, ReturnConsumedCapacity = ReturnConsumedCapacity.TOTAL });
        Assert.Equal(1, strong.ConsumedCapacity.CapacityUnits);
    }

    [Fact]
    public async Task Legacy_parameters_are_refused_with_a_clear_message()
    {
        await CreateHashTable();
        var error = await Fails(() => Db().PutItemAsync(new PutItemRequest { TableName = "items", Item = new() { ["pk"] = S("l") }, Expected = new() { ["pk"] = new ExpectedAttributeValue { Exists = false } } }));
        Assert.Equal("ValidationException", error.ErrorCode);
        Assert.Contains("legacy parameter Expected", error.Message);
        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
    }
}
