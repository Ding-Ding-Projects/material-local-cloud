using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class DynamoTransactionTests : DynamoTestBase
{
    private static Put NewItem(string table, string key, string? condition = null, int value = 1) => new()
    {
        TableName = table, Item = new() { ["pk"] = S(key), ["v"] = N(value.ToString()) }, ConditionExpression = condition,
        ReturnValuesOnConditionCheckFailure = ReturnValuesOnConditionCheckFailure.ALL_OLD,
    };

    [Fact]
    public async Task A_transaction_writes_every_item_or_none()
    {
        await CreateHashTable();
        await CreateHashTable("ledger");
        var db = Db();
        await db.TransactWriteItemsAsync(new TransactWriteItemsRequest { TransactItems = [new TransactWriteItem { Put = NewItem("items", "a") }, new TransactWriteItem { Put = NewItem("ledger", "b") }] });
        Assert.Equal("1", (await db.GetItemAsync("items", new() { ["pk"] = S("a") })).Item["v"].N);
        Assert.Equal("1", (await db.GetItemAsync("ledger", new() { ["pk"] = S("b") })).Item["v"].N);

        var cancelled = await Assert.ThrowsAsync<TransactionCanceledException>(() => db.TransactWriteItemsAsync(new TransactWriteItemsRequest
        {
            TransactItems =
            [
                new TransactWriteItem { Put = NewItem("items", "c") },
                new TransactWriteItem { Put = NewItem("items", "a", "attribute_not_exists(pk)", 99) },
                new TransactWriteItem { Delete = new Delete { TableName = "ledger", Key = new() { ["pk"] = S("b") } } },
            ],
        }));
        Assert.Equal(new[] { "None", "ConditionalCheckFailed", "None" }, cancelled.CancellationReasons.Select(r => r.Code));
        Assert.Equal("1", cancelled.CancellationReasons[1].Item["v"].N);
        Assert.Contains("[None, ConditionalCheckFailed, None]", cancelled.Message);
        Assert.True((await db.GetItemAsync("items", new() { ["pk"] = S("c") })).Item is null or { Count: 0 });
        Assert.Equal("1", (await db.GetItemAsync("ledger", new() { ["pk"] = S("b") })).Item["v"].N);
        Assert.Equal("1", (await db.GetItemAsync("items", new() { ["pk"] = S("a") })).Item["v"].N);
    }

    [Fact]
    public async Task Update_and_condition_check_items_take_part_in_the_transaction()
    {
        await CreateHashTable();
        var db = Db();
        await db.PutItemAsync("items", new() { ["pk"] = S("acct"), ["balance"] = N("10") });
        await db.TransactWriteItemsAsync(new TransactWriteItemsRequest
        {
            TransactItems =
            [
                new TransactWriteItem { Update = new Update { TableName = "items", Key = new() { ["pk"] = S("acct") }, UpdateExpression = "SET balance = balance - :x", ConditionExpression = "balance >= :x", ExpressionAttributeValues = new() { [":x"] = N("4") } } },
                new TransactWriteItem { ConditionCheck = new ConditionCheck { TableName = "items", Key = new() { ["pk"] = S("guard") }, ConditionExpression = "attribute_not_exists(pk)" } },
            ],
        });
        Assert.Equal("6", (await db.GetItemAsync("items", new() { ["pk"] = S("acct") })).Item["balance"].N);
        var cancelled = await Assert.ThrowsAsync<TransactionCanceledException>(() => db.TransactWriteItemsAsync(new TransactWriteItemsRequest
        {
            TransactItems = [new TransactWriteItem { Update = new Update { TableName = "items", Key = new() { ["pk"] = S("acct") }, UpdateExpression = "SET balance = balance - :x", ConditionExpression = "balance >= :x", ExpressionAttributeValues = new() { [":x"] = N("40") } } }],
        }));
        Assert.Equal("ConditionalCheckFailed", cancelled.CancellationReasons.Single().Code);
        Assert.Equal("6", (await db.GetItemAsync("items", new() { ["pk"] = S("acct") })).Item["balance"].N);
    }

    [Fact]
    public async Task One_item_cannot_be_the_target_of_two_operations()
    {
        await CreateHashTable();
        var error = await Fails(() => Db().TransactWriteItemsAsync(new TransactWriteItemsRequest { TransactItems = [new TransactWriteItem { Put = NewItem("items", "same") }, new TransactWriteItem { Put = NewItem("items", "same", value: 2) }] }));
        Assert.Equal("ValidationException", error.ErrorCode);
        Assert.Contains("multiple operations on one item", error.Message);
        var many = Enumerable.Range(0, 101).Select(i => new TransactWriteItem { Put = NewItem("items", "m" + i) }).ToList();
        Assert.Equal("ValidationException", (await Fails(() => Db().TransactWriteItemsAsync(new TransactWriteItemsRequest { TransactItems = many }))).ErrorCode);
    }

    [Fact]
    public async Task A_client_request_token_makes_a_retry_a_no_op_and_rejects_different_content()
    {
        await CreateHashTable();
        var db = Db();
        await db.PutItemAsync("items", new() { ["pk"] = S("n"), ["n"] = N("0") });
        TransactWriteItemsRequest Request(string by) => new()
        {
            ClientRequestToken = "token-1",
            TransactItems = [new TransactWriteItem { Update = new Update { TableName = "items", Key = new() { ["pk"] = S("n") }, UpdateExpression = "ADD n :by", ExpressionAttributeValues = new() { [":by"] = N(by) } } }],
        };
        await db.TransactWriteItemsAsync(Request("5"));
        await db.TransactWriteItemsAsync(Request("5"));
        Assert.Equal("5", (await db.GetItemAsync("items", new() { ["pk"] = S("n") })).Item["n"].N);
        var mismatch = await Fails(() => db.TransactWriteItemsAsync(Request("7")));
        Assert.Equal("IdempotentParameterMismatchException", mismatch.ErrorCode);
        Assert.Equal("5", (await db.GetItemAsync("items", new() { ["pk"] = S("n") })).Item["n"].N);
        Engine.Engine.Services.Clock.Set(TimeSpan.FromMinutes(11));
        await db.TransactWriteItemsAsync(Request("7"));
        Assert.Equal("12", (await db.GetItemAsync("items", new() { ["pk"] = S("n") })).Item["n"].N);
    }

    [Fact]
    public async Task Transact_get_reads_several_items_and_marks_missing_ones()
    {
        await CreateHashTable();
        await Db().PutItemAsync("items", new() { ["pk"] = S("x"), ["a"] = N("1"), ["b"] = N("2") });
        var result = await Db().TransactGetItemsAsync(new TransactGetItemsRequest
        {
            TransactItems = [new TransactGetItem { Get = new Get { TableName = "items", Key = new() { ["pk"] = S("x") }, ProjectionExpression = "a" } }, new TransactGetItem { Get = new Get { TableName = "items", Key = new() { ["pk"] = S("none") } } }],
        });
        Assert.Equal(new[] { "a" }, result.Responses[0].Item.Keys);
        Assert.True(result.Responses[1].Item is null or { Count: 0 });
    }

    [Fact]
    public async Task Parallel_transfers_between_two_items_conserve_the_total()
    {
        await CreateHashTable();
        var db = Db();
        await db.PutItemAsync("items", new() { ["pk"] = S("left"), ["n"] = N("1000") });
        await db.PutItemAsync("items", new() { ["pk"] = S("right"), ["n"] = N("0") });
        var results = await Task.WhenAll(Enumerable.Range(0, 30).Select(async _ =>
        {
            try
            {
                await db.TransactWriteItemsAsync(new TransactWriteItemsRequest
                {
                    TransactItems =
                    [
                        new TransactWriteItem { Update = new Update { TableName = "items", Key = new() { ["pk"] = S("left") }, UpdateExpression = "SET n = n - :x", ConditionExpression = "n >= :x", ExpressionAttributeValues = new() { [":x"] = N("10") } } },
                        new TransactWriteItem { Update = new Update { TableName = "items", Key = new() { ["pk"] = S("right") }, UpdateExpression = "SET n = n + :x", ExpressionAttributeValues = new() { [":x"] = N("10") } } },
                    ],
                });
                return 1;
            }
            catch (TransactionCanceledException) { return 0; }
        }));
        var left = int.Parse((await db.GetItemAsync("items", new() { ["pk"] = S("left") })).Item["n"].N);
        var right = int.Parse((await db.GetItemAsync("items", new() { ["pk"] = S("right") })).Item["n"].N);
        Assert.Equal(30, results.Sum());
        Assert.Equal(1000, left + right);
        Assert.Equal(300, right);
    }
}
