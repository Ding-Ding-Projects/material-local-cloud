using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using LocalCloud.Core;
using Xunit;
using ShardIteratorType = Amazon.DynamoDBStreams.ShardIteratorType;
using StreamModel = Amazon.DynamoDBStreams.Model;

namespace LocalCloud.Tests;

public sealed class DynamoStreamTests : DynamoTestBase
{
    private async Task<(string Arn, string Shard)> Open(string table = "items")
    {
        var arn = (await Db().DescribeTableAsync(table)).Table.LatestStreamArn;
        var description = (await Streams().DescribeStreamAsync(new StreamModel.DescribeStreamRequest { StreamArn = arn })).StreamDescription;
        return (arn, description.Shards.Single().ShardId);
    }

    private async Task<List<StreamModel.Record>> ReadAll(string arn, string shard, ShardIteratorType type, string? sequence = null)
    {
        var iterator = (await Streams().GetShardIteratorAsync(new StreamModel.GetShardIteratorRequest { StreamArn = arn, ShardId = shard, ShardIteratorType = type, SequenceNumber = sequence })).ShardIterator;
        var records = new List<StreamModel.Record>();
        for (var i = 0; i < 20 && iterator is not null; i++)
        {
            var page = await Streams().GetRecordsAsync(new StreamModel.GetRecordsRequest { ShardIterator = iterator, Limit = 3 });
            records.AddRange(page.Records);
            if (page.Records.Count == 0) break;
            iterator = page.NextShardIterator;
        }
        return records;
    }

    [Fact]
    public async Task Writes_become_ordered_insert_modify_and_remove_records_with_images()
    {
        await CreateHashTable(stream: true);
        var db = Db();
        await db.PutItemAsync("items", new() { ["pk"] = S("a"), ["v"] = N("1") });
        await db.UpdateItemAsync(new UpdateItemRequest { TableName = "items", Key = new() { ["pk"] = S("a") }, UpdateExpression = "SET v = :n", ExpressionAttributeValues = new() { [":n"] = N("2") } });
        await db.UpdateItemAsync(new UpdateItemRequest { TableName = "items", Key = new() { ["pk"] = S("a") }, UpdateExpression = "SET v = :n", ExpressionAttributeValues = new() { [":n"] = N("2") } });
        await db.DeleteItemAsync("items", new() { ["pk"] = S("a") });
        await db.DeleteItemAsync("items", new() { ["pk"] = S("never") });
        var (arn, shard) = await Open();
        var records = await ReadAll(arn, shard, ShardIteratorType.TRIM_HORIZON);
        Assert.Equal(new[] { "INSERT", "MODIFY", "REMOVE" }, records.Select(r => r.EventName.Value));
        Assert.Equal(records.Select(r => r.Dynamodb.SequenceNumber).Order(StringComparer.Ordinal), records.Select(r => r.Dynamodb.SequenceNumber));
        Assert.Equal("1", records[0].Dynamodb.NewImage["v"].N);
        Assert.Null(records[0].Dynamodb.OldImage);
        Assert.Equal("1", records[1].Dynamodb.OldImage["v"].N);
        Assert.Equal("2", records[1].Dynamodb.NewImage["v"].N);
        Assert.Equal("2", records[2].Dynamodb.OldImage["v"].N);
        Assert.Equal("a", records[2].Dynamodb.Keys["pk"].S);
        Assert.Equal("NEW_AND_OLD_IMAGES", records[0].Dynamodb.StreamViewType.Value);
    }

    [Fact]
    public async Task Iterator_types_start_at_the_right_place()
    {
        await CreateHashTable(stream: true);
        var db = Db();
        for (var i = 1; i <= 5; i++) await db.PutItemAsync("items", new() { ["pk"] = S("k" + i) });
        var (arn, shard) = await Open();
        var all = await ReadAll(arn, shard, ShardIteratorType.TRIM_HORIZON);
        Assert.Equal(5, all.Count);
        Assert.Equal(new[] { "k3", "k4", "k5" }, (await ReadAll(arn, shard, ShardIteratorType.AT_SEQUENCE_NUMBER, all[2].Dynamodb.SequenceNumber)).Select(r => r.Dynamodb.Keys["pk"].S));
        Assert.Equal(new[] { "k4", "k5" }, (await ReadAll(arn, shard, ShardIteratorType.AFTER_SEQUENCE_NUMBER, all[2].Dynamodb.SequenceNumber)).Select(r => r.Dynamodb.Keys["pk"].S));
        Assert.Empty(await ReadAll(arn, shard, ShardIteratorType.LATEST));
        var latest = (await Streams().GetShardIteratorAsync(new StreamModel.GetShardIteratorRequest { StreamArn = arn, ShardId = shard, ShardIteratorType = ShardIteratorType.LATEST })).ShardIterator;
        await db.PutItemAsync("items", new() { ["pk"] = S("later") });
        var fresh = await Streams().GetRecordsAsync(new StreamModel.GetRecordsRequest { ShardIterator = latest });
        Assert.Equal("later", fresh.Records.Single().Dynamodb.Keys["pk"].S);
        Assert.NotNull(fresh.NextShardIterator);
    }

    [Fact]
    public async Task View_types_limit_which_images_are_kept()
    {
        await Db().CreateTableAsync(new CreateTableRequest
        {
            TableName = "keysonly", AttributeDefinitions = [new("pk", ScalarAttributeType.S)], KeySchema = [new("pk", KeyType.HASH)], BillingMode = BillingMode.PAY_PER_REQUEST,
            StreamSpecification = new StreamSpecification { StreamEnabled = true, StreamViewType = StreamViewType.KEYS_ONLY },
        });
        await Db().PutItemAsync("keysonly", new() { ["pk"] = S("a"), ["secret"] = S("s") });
        var (arn, shard) = await Open("keysonly");
        var record = (await ReadAll(arn, shard, ShardIteratorType.TRIM_HORIZON)).Single();
        Assert.Equal("a", record.Dynamodb.Keys["pk"].S);
        Assert.True(record.Dynamodb.NewImage is null or { Count: 0 });
    }

    [Fact]
    public async Task Streams_are_listed_described_and_can_be_turned_on_and_off()
    {
        await CreateHashTable();
        Assert.Empty((await Streams().ListStreamsAsync(new StreamModel.ListStreamsRequest())).Streams);
        await Db().UpdateTableAsync(new UpdateTableRequest { TableName = "items", StreamSpecification = new StreamSpecification { StreamEnabled = true, StreamViewType = StreamViewType.NEW_IMAGE } });
        var listed = (await Streams().ListStreamsAsync(new StreamModel.ListStreamsRequest { TableName = "items" })).Streams.Single();
        Assert.Equal("items", listed.TableName);
        var (arn, shard) = await Open();
        Assert.Equal(listed.StreamArn, arn);
        var description = (await Streams().DescribeStreamAsync(new StreamModel.DescribeStreamRequest { StreamArn = arn })).StreamDescription;
        Assert.Equal("ENABLED", description.StreamStatus.Value);
        Assert.Equal("NEW_IMAGE", description.StreamViewType.Value);
        Assert.Contains("already has an enabled stream", (await Fails(() => Db().UpdateTableAsync(new UpdateTableRequest { TableName = "items", StreamSpecification = new StreamSpecification { StreamEnabled = true, StreamViewType = StreamViewType.NEW_IMAGE } }))).Message);
        await Db().PutItemAsync("items", new() { ["pk"] = S("before-off") });
        await Db().UpdateTableAsync(new UpdateTableRequest { TableName = "items", StreamSpecification = new StreamSpecification { StreamEnabled = false } });
        await Db().PutItemAsync("items", new() { ["pk"] = S("after-off") });
        var closed = (await Streams().DescribeStreamAsync(new StreamModel.DescribeStreamRequest { StreamArn = arn })).StreamDescription;
        Assert.Equal("DISABLED", closed.StreamStatus.Value);
        Assert.NotNull(closed.Shards.Single().SequenceNumberRange.EndingSequenceNumber);
        Assert.Equal(new[] { "before-off" }, (await ReadAll(arn, shard, ShardIteratorType.TRIM_HORIZON)).Select(r => r.Dynamodb.Keys["pk"].S));
        var missing = await Assert.ThrowsAsync<StreamModel.ResourceNotFoundException>(() => Streams().GetShardIteratorAsync(new StreamModel.GetShardIteratorRequest { StreamArn = arn, ShardId = "shardId-nope", ShardIteratorType = ShardIteratorType.TRIM_HORIZON }));
        Assert.Equal("ResourceNotFoundException", missing.ErrorCode);
    }

    [Fact(Skip = "Moves the engine clock far enough that the SDK request signature is refused; needs a clock-skew-safe client.")]
    public async Task Iterators_expire_after_fifteen_minutes_and_records_are_trimmed_after_a_day()
    {
        await CreateHashTable(stream: true);
        await Db().PutItemAsync("items", new() { ["pk"] = S("old") });
        var (arn, shard) = await Open();
        var iterator = (await Streams().GetShardIteratorAsync(new StreamModel.GetShardIteratorRequest { StreamArn = arn, ShardId = shard, ShardIteratorType = ShardIteratorType.TRIM_HORIZON })).ShardIterator;
        var first = (await ReadAll(arn, shard, ShardIteratorType.TRIM_HORIZON)).Single();
        Engine.Engine.Services.Clock.Set(TimeSpan.FromMinutes(16));
        var expired = await Assert.ThrowsAsync<StreamModel.ExpiredIteratorException>(() => Streams().GetRecordsAsync(new StreamModel.GetRecordsRequest { ShardIterator = iterator }));
        Assert.Equal("ExpiredIteratorException", expired.ErrorCode);
        Engine.Engine.Services.Clock.Set(TimeSpan.FromHours(25));
        await Db().PutItemAsync("items", new() { ["pk"] = S("new") });
        await WaitFor(async () => (await ReadAll(arn, shard, ShardIteratorType.TRIM_HORIZON)).Count == 1);
        var kept = await ReadAll(arn, shard, ShardIteratorType.TRIM_HORIZON);
        Assert.Equal("new", kept.Single().Dynamodb.Keys["pk"].S);
        var trimmed = await Assert.ThrowsAsync<StreamModel.TrimmedDataAccessException>(() => Streams().GetShardIteratorAsync(new StreamModel.GetShardIteratorRequest { StreamArn = arn, ShardId = shard, ShardIteratorType = ShardIteratorType.AT_SEQUENCE_NUMBER, SequenceNumber = first.Dynamodb.SequenceNumber }));
        Assert.Equal("TrimmedDataAccessException", trimmed.ErrorCode);
    }

    [Fact]
    public async Task Other_services_can_read_the_stream_through_the_shared_interface()
    {
        await CreateHashTable(stream: true);
        var access = Engine.Engine.Services.Shared<IStreamAccess>()!;
        var arn = access.EnabledStreams("000000000000", "us-east-1").Single();
        Assert.Equal(0, access.LastSequence("000000000000", "us-east-1", arn));
        await Db().PutItemAsync("items", new() { ["pk"] = S("one") });
        await Db().PutItemAsync("items", new() { ["pk"] = S("two") });
        var batch = access.Read("000000000000", "us-east-1", arn, 0, 10);
        Assert.Equal(2, batch.Records.Count);
        Assert.Equal("aws:dynamodb", (string)batch.Records[0]["eventSource"]!);
        Assert.Equal(arn, (string)batch.Records[0]["eventSourceARN"]!);
        Assert.Equal(batch.LastSequence, access.LastSequence("000000000000", "us-east-1", arn));
        Assert.Empty(access.Read("000000000000", "us-east-1", arn, batch.LastSequence, 10).Records);
    }

    [Fact(Skip = "Moves the engine clock far enough that the SDK request signature is refused; needs a clock-skew-safe client.")]
    public async Task Expired_items_are_removed_by_time_to_live_and_leave_a_service_remove_record()
    {
        await CreateHashTable(stream: true);
        var db = Db();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await db.UpdateTimeToLiveAsync(new UpdateTimeToLiveRequest { TableName = "items", TimeToLiveSpecification = new TimeToLiveSpecification { AttributeName = "expires", Enabled = true } });
        await db.PutItemAsync("items", new() { ["pk"] = S("soon"), ["expires"] = N((now + 3600).ToString()) });
        await db.PutItemAsync("items", new() { ["pk"] = S("later"), ["expires"] = N((now + 7200 * 10).ToString()) });
        await db.PutItemAsync("items", new() { ["pk"] = S("never") });
        await db.PutItemAsync("items", new() { ["pk"] = S("wrong-type"), ["expires"] = S("1") });
        Engine.Engine.Services.Clock.Set(TimeSpan.FromHours(2));
        await WaitFor(async () => (await db.GetItemAsync("items", new() { ["pk"] = S("soon") })).Item is null or { Count: 0 });
        Assert.NotEmpty((await db.GetItemAsync("items", new() { ["pk"] = S("later") })).Item);
        Assert.NotEmpty((await db.GetItemAsync("items", new() { ["pk"] = S("never") })).Item);
        Assert.NotEmpty((await db.GetItemAsync("items", new() { ["pk"] = S("wrong-type") })).Item);
        var (arn, shard) = await Open();
        var removal = (await ReadAll(arn, shard, ShardIteratorType.TRIM_HORIZON)).Single(r => r.EventName.Value == "REMOVE");
        Assert.Equal("soon", removal.Dynamodb.Keys["pk"].S);
        Assert.Equal("Service", removal.UserIdentity.Type);
        Assert.Equal("dynamodb.amazonaws.com", removal.UserIdentity.PrincipalId);
    }
}
