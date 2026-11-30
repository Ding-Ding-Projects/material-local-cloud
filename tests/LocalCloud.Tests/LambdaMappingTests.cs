using System.Text.Json;
using Amazon.Lambda;
using Amazon.Lambda.Model;
using Amazon.SQS;
using Amazon.SQS.Model;
using Ddb = Amazon.DynamoDBv2;
using DdbModel = Amazon.DynamoDBv2.Model;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>Event source mappings from SQS queues and DynamoDB streams to real functions.</summary>
public sealed class LambdaMappingTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    public async Task InitializeAsync() => _engine = await EngineFixture.StartAsync();
    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private AmazonLambdaClient Client => _engine.Lambda();
    private AmazonSQSClient Sqs => new(_engine.Root, _engine.Configure(new AmazonSQSConfig()));
    private Ddb.AmazonDynamoDBClient Db => new(_engine.Root, _engine.Configure(new Ddb.AmazonDynamoDBConfig()));

    private const string SqsPolicy = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":["sqs:ReceiveMessage","sqs:DeleteMessage","sqs:GetQueueAttributes","sqs:SendMessage"],"Resource":"*"}]}""";
    private const string StreamPolicy = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":["dynamodb:GetRecords","dynamodb:GetShardIterator","dynamodb:DescribeStream","dynamodb:ListStreams","sqs:SendMessage"],"Resource":"*"}]}""";

    // Logs every batch. A body that contains "fail" is reported as a failed item; "slow" holds the call; THROW_ON makes the whole call fail.
    private const string QueueHandler = """
        exports.handler = async (e) => {
          const t0 = Date.now();
          const bodies = e.Records.map(r => r.body);
          console.log('BATCH ' + JSON.stringify(bodies));
          console.log('T0 ' + t0);
          if (bodies.some(b => b.includes('slow'))) await new Promise(r => setTimeout(r, 1500));
          console.log('T1 ' + Date.now());
          if (process.env.THROW_ON && bodies.some(b => b.includes(process.env.THROW_ON))) throw new Error('boom');
          if (process.env.REPORT === '1') return { batchItemFailures: e.Records.filter(r => r.body.includes('fail')).map(r => ({ itemIdentifier: r.messageId })) };
          return 'ok';
        };
        """;

    private const string StreamHandler = """
        exports.handler = async (e) => {
          const items = e.Records.map(r => ({ name: r.eventName, id: ((r.dynamodb.NewImage || r.dynamodb.OldImage || r.dynamodb.Keys).pk || {}).S, seq: r.dynamodb.SequenceNumber, status: ((r.dynamodb.NewImage || {}).status || {}).S }));
          console.log('RECORDS ' + JSON.stringify(items));
          if (e.Records.some(r => ((r.dynamodb.NewImage || {}).pk || {}).S === 'poison')) {
            if (process.env.REPORT === '1') return { batchItemFailures: e.Records.filter(r => r.dynamodb.NewImage.pk.S === 'poison').map(r => ({ itemIdentifier: r.dynamodb.SequenceNumber })) };
            throw new Error('poison');
          }
          return 'ok';
        };
        """;

    private async Task<(string Url, string Arn)> QueueAsync(string name, Dictionary<string, string>? attributes = null)
    {
        var request = new CreateQueueRequest { QueueName = name, Attributes = attributes ?? [] };
        if (name.EndsWith(".fifo")) request.Attributes["FifoQueue"] = "true";
        var url = (await Sqs.CreateQueueAsync(request)).QueueUrl;
        var arn = (await Sqs.GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["QueueArn"] })).Attributes["QueueArn"];
        return (url, arn);
    }

    private async Task<string> Function(string name, string code, string policy, Dictionary<string, string>? env = null)
    {
        var role = await _engine.RoleAsync("role-" + name, policy);
        var created = await _engine.CreateAsync(name, "nodejs22.x", "index.handler", LambdaKit.Zip(("index.js", code)), role, r =>
        {
            r.Timeout = 20;
            if (env is not null) r.Environment = new Amazon.Lambda.Model.Environment { Variables = env };
        });
        return created.FunctionArn;
    }

    private async Task<CreateEventSourceMappingResponse> Map(CreateEventSourceMappingRequest request)
    {
        var created = await Client.CreateEventSourceMappingAsync(request);
        await LambdaKit.Eventually(async () => (await Client.GetEventSourceMappingAsync(new GetEventSourceMappingRequest { UUID = created.UUID })).State == "Enabled", "the mapping to become enabled");
        return created;
    }

    private static async Task SendAsync(AmazonSQSClient sqs, string url, params string[] bodies)
    {
        foreach (var body in bodies) await sqs.SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = body });
    }

    private static List<string[]> Batches(IEnumerable<string> lines) =>
        lines.Where(l => l.StartsWith("BATCH ")).Select(l => JsonSerializer.Deserialize<string[]>(l[6..])!).ToList();

    private async Task<List<string[]>> BatchesWhileAsync(string function, Func<List<string[]>, bool> done, string what, int seconds = 40) =>
        Batches(await _engine.WaitForLogAsync(function, l => done(Batches(l)), what, seconds));

    private async Task<int> VisibleAsync(string url)
    {
        var a = (await Sqs.GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["ApproximateNumberOfMessages", "ApproximateNumberOfMessagesNotVisible"] })).Attributes;
        return int.Parse(a["ApproximateNumberOfMessages"]) + int.Parse(a["ApproximateNumberOfMessagesNotVisible"]);
    }

    // ---------------------------------------------------------------- SQS

    [Fact]
    public async Task A_queue_mapping_hands_batches_to_the_function_and_deletes_what_succeeded()
    {
        var (url, arn) = await QueueAsync("work");
        var fn = await Function("q-fn", QueueHandler, SqsPolicy);
        var mapping = await Map(new CreateEventSourceMappingRequest { FunctionName = "q-fn", EventSourceArn = arn, BatchSize = 2 });
        Assert.Equal(2, mapping.BatchSize);
        Assert.Equal(fn, mapping.FunctionArn);
        Assert.Equal(arn, mapping.EventSourceArn);
        await SendAsync(Sqs, url, "m1", "m2", "m3", "m4", "m5");
        var batches = await BatchesWhileAsync("q-fn", b => b.SelectMany(x => x).Distinct().Count() == 5, "all five messages");
        Assert.All(batches, b => Assert.InRange(b.Length, 1, 2));
        Assert.Equal(["m1", "m2", "m3", "m4", "m5"], batches.SelectMany(b => b).OrderBy(x => x));
        await LambdaKit.Eventually(async () => await VisibleAsync(url) == 0, "the queue to be empty");
        await LambdaKit.Eventually(async () => (await Client.GetEventSourceMappingAsync(new GetEventSourceMappingRequest { UUID = mapping.UUID })).LastProcessingResult == "OK", "the last result to read OK");
    }

    [Fact]
    public async Task A_partial_batch_response_deletes_only_the_items_that_worked_and_retries_the_rest_until_the_dead_letter_queue()
    {
        var (_, deadArn) = await QueueAsync("work-dead");
        var (url, arn) = await QueueAsync("work", new() { ["VisibilityTimeout"] = "2", ["RedrivePolicy"] = $$"""{"deadLetterTargetArn":"{{deadArn}}","maxReceiveCount":2}""" });
        await Function("partial-fn", QueueHandler, SqsPolicy, new() { ["REPORT"] = "1" });
        await Map(new CreateEventSourceMappingRequest { FunctionName = "partial-fn", EventSourceArn = arn, BatchSize = 10, FunctionResponseTypes = ["ReportBatchItemFailures"] });
        await SendAsync(Sqs, url, "ok-1", "fail-1", "ok-2");
        var batches = await BatchesWhileAsync("partial-fn", b => b.Count(x => x.Contains("fail-1")) >= 2 && b.SelectMany(x => x).Contains("ok-2"), "the failed item to come back");
        Assert.Equal(1, batches.SelectMany(b => b).Count(x => x == "ok-1"));
        Assert.Equal(1, batches.SelectMany(b => b).Count(x => x == "ok-2"));
        Assert.Equal(2, batches.SelectMany(b => b).Count(x => x == "fail-1"));
        var dead = (await Sqs.GetQueueUrlAsync("work-dead")).QueueUrl;
        await LambdaKit.Eventually(async () =>
        {
            var received = await Sqs.ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = dead, WaitTimeSeconds = 1 });
            return received.Messages?.Any(m => m.Body == "fail-1") == true;
        }, "the failed message in the dead letter queue", 40);
    }

    [Fact]
    public async Task A_failed_call_leaves_the_batch_on_the_queue_so_it_comes_back()
    {
        var (url, arn) = await QueueAsync("work", new() { ["VisibilityTimeout"] = "1" });
        await Function("throws-fn", QueueHandler, SqsPolicy, new() { ["THROW_ON"] = "poison" });
        await Map(new CreateEventSourceMappingRequest { FunctionName = "throws-fn", EventSourceArn = arn, BatchSize = 5 });
        await SendAsync(Sqs, url, "poison-1");
        var batches = await BatchesWhileAsync("throws-fn", b => b.Count(x => x.Contains("poison-1")) >= 3, "the message to be delivered again and again");
        Assert.True(batches.Count(x => x.Contains("poison-1")) >= 3);
        Assert.Equal(1, await VisibleAsync(url));
        var result = await Client.ListEventSourceMappingsAsync(new ListEventSourceMappingsRequest { FunctionName = "throws-fn" });
        Assert.StartsWith("PROBLEM", result.EventSourceMappings[0].LastProcessingResult);
    }

    [Fact]
    public async Task A_filter_hands_over_only_matching_messages_and_drops_the_rest()
    {
        var (url, arn) = await QueueAsync("work");
        await Function("filter-fn", QueueHandler, SqsPolicy);
        var mapping = await Map(new CreateEventSourceMappingRequest
        {
            FunctionName = "filter-fn", EventSourceArn = arn,
            FilterCriteria = new FilterCriteria { Filters = [new Filter { Pattern = """{"body":{"type":["order"],"amount":[{"numeric":[">",10]}]}}""" }] },
        });
        Assert.Equal("""{"body":{"type":["order"],"amount":[{"numeric":[">",10]}]}}""", Assert.Single(mapping.FilterCriteria.Filters).Pattern);
        await SendAsync(Sqs, url, """{"type":"order","amount":50}""", """{"type":"order","amount":5}""", """{"type":"refund","amount":99}""", "not json at all");
        var batches = await BatchesWhileAsync("filter-fn", b => b.Count > 0, "the matching message");
        await LambdaKit.Eventually(async () => await VisibleAsync(url) == 0, "the queue to be empty");
        await Task.Delay(1500);
        var seen = Batches(await _engine.LogLinesAsync("filter-fn")).SelectMany(b => b).ToList();
        Assert.Equal(["""{"type":"order","amount":50}"""], seen);
        Assert.NotEmpty(batches);
    }

    [Fact]
    public async Task A_batching_window_collects_messages_before_one_call()
    {
        var (url, arn) = await QueueAsync("work");
        await Function("window-fn", QueueHandler, SqsPolicy);
        await Map(new CreateEventSourceMappingRequest { FunctionName = "window-fn", EventSourceArn = arn, BatchSize = 10, MaximumBatchingWindowInSeconds = 4 });
        var started = DateTime.UtcNow;
        await SendAsync(Sqs, url, "w1");
        await Task.Delay(700);
        await SendAsync(Sqs, url, "w2");
        await Task.Delay(700);
        await SendAsync(Sqs, url, "w3");
        var batches = await BatchesWhileAsync("window-fn", b => b.SelectMany(x => x).Count() >= 3, "one batch of three");
        var waited = DateTime.UtcNow - started;
        Assert.Equal(["w1", "w2", "w3"], Assert.Single(batches).OrderBy(x => x));
        Assert.True(waited.TotalSeconds >= 3.3, $"the call came after {waited.TotalSeconds:F1} seconds, before the 4 second window ended");
    }

    [Fact]
    public async Task Maximum_concurrency_limits_how_many_calls_run_at_once()
    {
        var (url, arn) = await QueueAsync("work", new() { ["VisibilityTimeout"] = "60" });
        await Function("conc-fn", QueueHandler, SqsPolicy);
        await Map(new CreateEventSourceMappingRequest { FunctionName = "conc-fn", EventSourceArn = arn, BatchSize = 1, ScalingConfig = new ScalingConfig { MaximumConcurrency = 2 } });
        await SendAsync(Sqs, url, Enumerable.Range(0, 8).Select(i => "slow-" + i).ToArray());
        var lines = await _engine.WaitForLogAsync("conc-fn", l => l.Count(x => x.StartsWith("T1 ")) >= 8, "eight calls", 60);
        var starts = lines.Where(l => l.StartsWith("T0 ")).Select(l => long.Parse(l[3..])).OrderBy(x => x).ToList();
        var ends = lines.Where(l => l.StartsWith("T1 ")).Select(l => long.Parse(l[3..])).OrderBy(x => x).ToList();
        var peak = starts.Max(s => starts.Count(o => o <= s) - ends.Count(e => e <= s));
        Assert.InRange(peak, 2, 2);
        Assert.Equal(8, Batches(lines).SelectMany(b => b).Distinct().Count());
    }

    [Fact]
    public async Task A_fifo_queue_keeps_its_order()
    {
        var (url, arn) = await QueueAsync("ordered.fifo", new() { ["ContentBasedDeduplication"] = "true" });
        await Function("fifo-fn", QueueHandler, SqsPolicy);
        await Map(new CreateEventSourceMappingRequest { FunctionName = "fifo-fn", EventSourceArn = arn, BatchSize = 3 });
        for (var i = 1; i <= 7; i++) await Sqs.SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "f" + i, MessageGroupId = "g" });
        var batches = await BatchesWhileAsync("fifo-fn", b => b.SelectMany(x => x).Count() >= 7, "seven messages");
        Assert.Equal(["f1", "f2", "f3", "f4", "f5", "f6", "f7"], batches.SelectMany(b => b));
        Assert.All(batches, b => Assert.InRange(b.Length, 1, 3));
    }

    [Fact]
    public async Task A_mapping_can_be_disabled_updated_and_deleted_and_its_state_changes_are_reported()
    {
        var (url, arn) = await QueueAsync("work");
        await Function("life-fn", QueueHandler, SqsPolicy);
        var created = await Client.CreateEventSourceMappingAsync(new CreateEventSourceMappingRequest { FunctionName = "life-fn", EventSourceArn = arn, BatchSize = 5 });
        Assert.Equal("Creating", created.State);
        await LambdaKit.Eventually(async () => (await Client.GetEventSourceMappingAsync(new GetEventSourceMappingRequest { UUID = created.UUID })).State == "Enabled", "enabled");
        var disabling = await Client.UpdateEventSourceMappingAsync(new UpdateEventSourceMappingRequest { UUID = created.UUID, Enabled = false });
        Assert.Equal("Disabling", disabling.State);
        await LambdaKit.Eventually(async () => (await Client.GetEventSourceMappingAsync(new GetEventSourceMappingRequest { UUID = created.UUID })).State == "Disabled", "disabled");
        await SendAsync(Sqs, url, "held-1");
        await Task.Delay(2500);
        Assert.Empty(Batches(await _engine.LogLinesAsync("life-fn")));
        Assert.Equal(1, await VisibleAsync(url));
        await Client.UpdateEventSourceMappingAsync(new UpdateEventSourceMappingRequest { UUID = created.UUID, Enabled = true, BatchSize = 3 });
        await LambdaKit.Eventually(async () => (await Client.GetEventSourceMappingAsync(new GetEventSourceMappingRequest { UUID = created.UUID })).State == "Enabled", "enabled again");
        Assert.Equal(3, (await Client.GetEventSourceMappingAsync(new GetEventSourceMappingRequest { UUID = created.UUID })).BatchSize);
        await BatchesWhileAsync("life-fn", b => b.SelectMany(x => x).Contains("held-1"), "the held message");
        var deleting = await Client.DeleteEventSourceMappingAsync(new DeleteEventSourceMappingRequest { UUID = created.UUID });
        Assert.Equal("Deleting", deleting.State);
        await LambdaKit.Eventually(async () =>
        {
            try { await Client.GetEventSourceMappingAsync(new GetEventSourceMappingRequest { UUID = created.UUID }); return false; }
            catch (Amazon.Lambda.Model.ResourceNotFoundException) { return true; }
        }, "the mapping to disappear");
        await SendAsync(Sqs, url, "after-delete");
        await Task.Delay(2500);
        Assert.DoesNotContain("after-delete", Batches(await _engine.LogLinesAsync("life-fn")).SelectMany(b => b));
    }

    [Fact]
    public async Task A_mapping_resumes_after_a_restart()
    {
        var (url, arn) = await QueueAsync("work");
        await Function("resume-fn", QueueHandler, SqsPolicy);
        await Map(new CreateEventSourceMappingRequest { FunctionName = "resume-fn", EventSourceArn = arn });
        await SendAsync(Sqs, url, "before");
        await BatchesWhileAsync("resume-fn", b => b.SelectMany(x => x).Contains("before"), "the first message");
        await _engine.RestartAsync();
        var queue = (await Sqs.GetQueueUrlAsync("work")).QueueUrl;
        await SendAsync(Sqs, queue, "after");
        var batches = await BatchesWhileAsync("resume-fn", b => b.SelectMany(x => x).Contains("after"), "a message after the restart");
        Assert.Equal(1, batches.SelectMany(b => b).Count(x => x == "before"));
    }

    [Fact]
    public async Task Bad_mappings_are_refused_with_clear_messages()
    {
        var (_, arn) = await QueueAsync("work");
        var (_, fifoArn) = await QueueAsync("ordered.fifo");
        await Function("val-fn", QueueHandler, SqsPolicy);
        var noPermission = await _engine.RoleAsync("bare-role");
        await _engine.CreateAsync("bare-fn", "nodejs22.x", "index.handler", LambdaKit.Zip(("index.js", QueueHandler)), noPermission);
        async Task<string> Fails(CreateEventSourceMappingRequest r) => (await Assert.ThrowsAnyAsync<AmazonLambdaException>(() => Client.CreateEventSourceMappingAsync(r))).Message;
        Assert.Contains("permissions", await Fails(new CreateEventSourceMappingRequest { FunctionName = "bare-fn", EventSourceArn = arn }));
        Assert.Contains("does not exist", await Fails(new CreateEventSourceMappingRequest { FunctionName = "val-fn", EventSourceArn = "arn:aws:sqs:us-east-1:000000000000:nosuch" }));
        Assert.Contains("batch size", await Fails(new CreateEventSourceMappingRequest { FunctionName = "val-fn", EventSourceArn = fifoArn, BatchSize = 11 }));
        Assert.Contains("FIFO", await Fails(new CreateEventSourceMappingRequest { FunctionName = "val-fn", EventSourceArn = fifoArn, BatchSize = 5, MaximumBatchingWindowInSeconds = 5 }));
        Assert.Contains("window", await Fails(new CreateEventSourceMappingRequest { FunctionName = "val-fn", EventSourceArn = arn, BatchSize = 50 }));
        Assert.Contains("concurrency", await Fails(new CreateEventSourceMappingRequest { FunctionName = "val-fn", EventSourceArn = arn, ScalingConfig = new ScalingConfig { MaximumConcurrency = 1 } }));
        Assert.Contains("filter pattern", await Fails(new CreateEventSourceMappingRequest { FunctionName = "val-fn", EventSourceArn = arn, FilterCriteria = new FilterCriteria { Filters = [new Filter { Pattern = """{"body":[{"cidr":"10.0.0.0/8"}]}""" }] } }));
        Assert.Contains("kinesis", await Fails(new CreateEventSourceMappingRequest { FunctionName = "val-fn", EventSourceArn = "arn:aws:kinesis:us-east-1:000000000000:stream/s", StartingPosition = EventSourcePosition.LATEST }));
        await Assert.ThrowsAsync<Amazon.Lambda.Model.ResourceNotFoundException>(() => Client.CreateEventSourceMappingAsync(new CreateEventSourceMappingRequest { FunctionName = "nosuch-fn", EventSourceArn = arn }));
        await Client.CreateEventSourceMappingAsync(new CreateEventSourceMappingRequest { FunctionName = "val-fn", EventSourceArn = arn });
        var duplicate = await Assert.ThrowsAsync<ResourceConflictException>(() => Client.CreateEventSourceMappingAsync(new CreateEventSourceMappingRequest { FunctionName = "val-fn", EventSourceArn = arn }));
        Assert.Contains("already exists", duplicate.Message);
    }

    [Fact]
    public async Task Mappings_are_listed_by_function_and_by_source_in_pages()
    {
        var queues = new List<string>();
        foreach (var n in new[] { "qa", "qb", "qc" }) queues.Add((await QueueAsync(n)).Arn);
        await Function("list-fn", QueueHandler, SqsPolicy);
        await Function("other-fn", QueueHandler, SqsPolicy);
        foreach (var q in queues) await Client.CreateEventSourceMappingAsync(new CreateEventSourceMappingRequest { FunctionName = "list-fn", EventSourceArn = q, Enabled = false });
        await Client.CreateEventSourceMappingAsync(new CreateEventSourceMappingRequest { FunctionName = "other-fn", EventSourceArn = queues[0], Enabled = false });
        var first = await Client.ListEventSourceMappingsAsync(new ListEventSourceMappingsRequest { FunctionName = "list-fn", MaxItems = 2 });
        Assert.Equal(2, first.EventSourceMappings.Count);
        var second = await Client.ListEventSourceMappingsAsync(new ListEventSourceMappingsRequest { FunctionName = "list-fn", MaxItems = 2, Marker = first.NextMarker });
        Assert.Single(second.EventSourceMappings);
        Assert.Equal(2, (await Client.ListEventSourceMappingsAsync(new ListEventSourceMappingsRequest { EventSourceArn = queues[0] })).EventSourceMappings.Count);
        Assert.Equal(4, (await Client.ListEventSourceMappingsAsync(new ListEventSourceMappingsRequest())).EventSourceMappings.Count);
    }

    [Fact]
    public async Task Deleting_a_function_removes_its_mappings()
    {
        var (_, arn) = await QueueAsync("work");
        await Function("gone-fn", QueueHandler, SqsPolicy);
        await Map(new CreateEventSourceMappingRequest { FunctionName = "gone-fn", EventSourceArn = arn });
        await Client.DeleteFunctionAsync(new DeleteFunctionRequest { FunctionName = "gone-fn" });
        Assert.Empty((await Client.ListEventSourceMappingsAsync(new ListEventSourceMappingsRequest())).EventSourceMappings);
    }

    // ---------------------------------------------------------------- DynamoDB streams

    private async Task<string> StreamTableAsync(string name = "events")
    {
        var created = await Db.CreateTableAsync(new DdbModel.CreateTableRequest
        {
            TableName = name, AttributeDefinitions = [new DdbModel.AttributeDefinition("pk", Ddb.ScalarAttributeType.S)], KeySchema = [new DdbModel.KeySchemaElement("pk", Ddb.KeyType.HASH)],
            BillingMode = Ddb.BillingMode.PAY_PER_REQUEST, StreamSpecification = new DdbModel.StreamSpecification { StreamEnabled = true, StreamViewType = Ddb.StreamViewType.NEW_AND_OLD_IMAGES },
        });
        return created.TableDescription.LatestStreamArn;
    }

    private Task PutAsync(string table, string pk, string status = "new") =>
        Db.PutItemAsync(table, new Dictionary<string, DdbModel.AttributeValue> { ["pk"] = new() { S = pk }, ["status"] = new() { S = status } });

    private static List<(string Name, string Id, string Seq, string? Status)> Records(IEnumerable<string> lines) =>
        lines.Where(l => l.StartsWith("RECORDS ")).SelectMany(l => JsonSerializer.Deserialize<JsonElement>(l[8..]).EnumerateArray()
            .Select(r => (r.GetProperty("name").GetString()!, r.GetProperty("id").GetString()!, r.GetProperty("seq").GetString()!, r.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null))).ToList();

    private async Task<List<(string Name, string Id, string Seq, string? Status)>> RecordsWhileAsync(string function, Func<List<(string Name, string Id, string Seq, string? Status)>, bool> done, string what, int seconds = 40) =>
        Records(await _engine.WaitForLogAsync(function, l => done(Records(l)), what, seconds));

    [Fact]
    public async Task The_starting_position_decides_which_stream_records_a_function_sees()
    {
        var stream = await StreamTableAsync();
        await PutAsync("events", "old-1");
        await PutAsync("events", "old-2");
        await Task.Delay(1300);
        var cutoff = DateTime.UtcNow;
        await Task.Delay(300);
        await PutAsync("events", "mid-1");
        await Function("trim-fn", StreamHandler, StreamPolicy);
        await Function("latest-fn", StreamHandler, StreamPolicy);
        await Function("stamp-fn", StreamHandler, StreamPolicy);
        await Map(new CreateEventSourceMappingRequest { FunctionName = "trim-fn", EventSourceArn = stream, StartingPosition = EventSourcePosition.TRIM_HORIZON });
        await Map(new CreateEventSourceMappingRequest { FunctionName = "latest-fn", EventSourceArn = stream, StartingPosition = EventSourcePosition.LATEST });
        await Map(new CreateEventSourceMappingRequest { FunctionName = "stamp-fn", EventSourceArn = stream, StartingPosition = EventSourcePosition.AT_TIMESTAMP, StartingPositionTimestamp = cutoff });
        await PutAsync("events", "new-1");
        var trim = await RecordsWhileAsync("trim-fn", r => r.Count >= 4, "four records for TRIM_HORIZON");
        Assert.Equal(["old-1", "old-2", "mid-1", "new-1"], trim.Select(r => r.Id));
        var latest = await RecordsWhileAsync("latest-fn", r => r.Count >= 1, "a record for LATEST");
        await Task.Delay(1500);
        Assert.Equal(["new-1"], Records(await _engine.LogLinesAsync("latest-fn")).Select(r => r.Id));
        var stamped = await RecordsWhileAsync("stamp-fn", r => r.Count >= 2, "two records for AT_TIMESTAMP");
        await Task.Delay(1500);
        Assert.Equal(["mid-1", "new-1"], Records(await _engine.LogLinesAsync("stamp-fn")).Select(r => r.Id));
        Assert.NotEmpty(latest);
        Assert.NotEmpty(stamped);
    }

    [Fact]
    public async Task A_stream_filter_skips_records_that_do_not_match()
    {
        var stream = await StreamTableAsync();
        await Function("sfilter-fn", StreamHandler, StreamPolicy);
        await Map(new CreateEventSourceMappingRequest
        {
            FunctionName = "sfilter-fn", EventSourceArn = stream, StartingPosition = EventSourcePosition.TRIM_HORIZON,
            FilterCriteria = new FilterCriteria { Filters = [new Filter { Pattern = """{"eventName":["INSERT"],"dynamodb":{"NewImage":{"status":{"S":["new"]}}}}""" }] },
        });
        await PutAsync("events", "a", "new");
        await PutAsync("events", "b", "done");
        await PutAsync("events", "a", "changed");
        await Db.DeleteItemAsync("events", new Dictionary<string, DdbModel.AttributeValue> { ["pk"] = new() { S = "a" } });
        await PutAsync("events", "c", "new");
        var records = await RecordsWhileAsync("sfilter-fn", r => r.Count >= 2, "two matching records");
        await Task.Delay(1500);
        Assert.Equal(["a", "c"], Records(await _engine.LogLinesAsync("sfilter-fn")).Select(r => r.Id));
        Assert.All(records, r => Assert.Equal("INSERT", r.Name));
    }

    [Fact]
    public async Task Bisecting_isolates_a_poison_record_and_sends_it_to_the_failure_destination()
    {
        var stream = await StreamTableAsync();
        var (url, qarn) = await QueueAsync("stream-failures");
        foreach (var id in new[] { "a", "b", "poison", "c" }) await PutAsync("events", id);
        await Function("bisect-fn", StreamHandler, StreamPolicy);
        await Map(new CreateEventSourceMappingRequest
        {
            FunctionName = "bisect-fn", EventSourceArn = stream, StartingPosition = EventSourcePosition.TRIM_HORIZON, BatchSize = 10, BisectBatchOnFunctionError = true, MaximumRetryAttempts = 1,
            DestinationConfig = new DestinationConfig { OnFailure = new OnFailure { Destination = qarn } },
        });
        var message = await ReceiveBodyAsync(url);
        using var record = JsonDocument.Parse(message);
        Assert.Equal("RetryAttemptsExhausted", record.RootElement.GetProperty("requestContext").GetProperty("condition").GetString());
        var info = record.RootElement.GetProperty("DDBStreamBatchInfo");
        Assert.Equal(1, info.GetProperty("batchSize").GetInt32());
        Assert.Equal(info.GetProperty("startSequenceNumber").GetString(), info.GetProperty("endSequenceNumber").GetString());
        Assert.Equal(stream, info.GetProperty("streamArn").GetString());
        var all = Records(await _engine.LogLinesAsync("bisect-fn"));
        var poison = all.First(r => r.Id == "poison" && r.Seq == info.GetProperty("startSequenceNumber").GetString());
        Assert.Equal("INSERT", poison.Name);
        // The healthy neighbours were processed on their own; the first whole batch failed and was then halved.
        var lines = await _engine.LogLinesAsync("bisect-fn");
        Assert.Contains(lines, l => l.StartsWith("RECORDS ") && l.Contains("\"id\":\"a\"") && l.Contains("\"id\":\"poison\"") && l.Contains("\"id\":\"c\""));
        Assert.Contains(lines, l => l.StartsWith("RECORDS ") && !l.Contains("poison") && l.Contains("\"id\":\"a\""));
        Assert.Contains(lines, l => l.StartsWith("RECORDS ") && !l.Contains("poison") && l.Contains("\"id\":\"c\""));
        await Task.Delay(1500);
        Assert.Null(await TryReceiveBodyAsync(url));
    }

    [Fact]
    public async Task Reported_item_failures_are_retried_while_the_rest_move_on()
    {
        var stream = await StreamTableAsync();
        var (url, qarn) = await QueueAsync("stream-failures");
        await Function("report-fn", StreamHandler, StreamPolicy, new() { ["REPORT"] = "1" });
        await Map(new CreateEventSourceMappingRequest
        {
            FunctionName = "report-fn", EventSourceArn = stream, StartingPosition = EventSourcePosition.TRIM_HORIZON, BatchSize = 10, MaximumRetryAttempts = 1,
            FunctionResponseTypes = ["ReportBatchItemFailures"], DestinationConfig = new DestinationConfig { OnFailure = new OnFailure { Destination = qarn } },
        });
        await PutAsync("events", "x");
        await PutAsync("events", "poison");
        await PutAsync("events", "y");
        var record = JsonDocument.Parse(await ReceiveBodyAsync(url)).RootElement;
        Assert.Equal("RetryAttemptsExhausted", record.GetProperty("requestContext").GetProperty("condition").GetString());
        var records = Records(await _engine.LogLinesAsync("report-fn"));
        // The batch counts as done up to the lowest failed record: the one before it is not repeated, the one after it is.
        Assert.Equal(1, records.Count(r => r.Id == "x"));
        Assert.True(records.Count(r => r.Id == "y") >= 1);
        Assert.True(records.Count(r => r.Id == "poison") >= 2);
    }

    [Fact]
    public async Task A_stream_mapping_remembers_its_place_across_a_restart()
    {
        var stream = await StreamTableAsync();
        await Function("keep-fn", StreamHandler, StreamPolicy);
        await Map(new CreateEventSourceMappingRequest { FunctionName = "keep-fn", EventSourceArn = stream, StartingPosition = EventSourcePosition.TRIM_HORIZON });
        await PutAsync("events", "one");
        await PutAsync("events", "two");
        await RecordsWhileAsync("keep-fn", r => r.Count >= 2, "the first two records");
        await Task.Delay(800);
        await _engine.RestartAsync();
        await PutAsync("events", "three");
        var records = await RecordsWhileAsync("keep-fn", r => r.Any(x => x.Id == "three"), "the record after the restart");
        Assert.Equal(["one", "two", "three"], records.Select(r => r.Id));
    }

    [Fact]
    public async Task A_stream_mapping_needs_a_role_that_may_read_the_stream_and_refuses_unsupported_settings()
    {
        var stream = await StreamTableAsync();
        await Function("sbare-fn", StreamHandler, SqsPolicy);
        var denied = await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.CreateEventSourceMappingAsync(new CreateEventSourceMappingRequest { FunctionName = "sbare-fn", EventSourceArn = stream, StartingPosition = EventSourcePosition.LATEST }));
        Assert.Contains("Cannot access stream", denied.Message);
        await Function("sval-fn", StreamHandler, StreamPolicy);
        Assert.Contains("StartingPosition", (await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.CreateEventSourceMappingAsync(new CreateEventSourceMappingRequest { FunctionName = "sval-fn", EventSourceArn = stream }))).Message);
        Assert.Contains("ParallelizationFactor", (await Assert.ThrowsAnyAsync<AmazonLambdaException>(() => Client.CreateEventSourceMappingAsync(new CreateEventSourceMappingRequest { FunctionName = "sval-fn", EventSourceArn = stream, StartingPosition = EventSourcePosition.LATEST, ParallelizationFactor = 4 }))).Message);
        await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.CreateEventSourceMappingAsync(new CreateEventSourceMappingRequest { FunctionName = "sval-fn", EventSourceArn = stream, StartingPosition = EventSourcePosition.LATEST, MaximumRecordAgeInSeconds = 5 }));
        var created = await Client.CreateEventSourceMappingAsync(new CreateEventSourceMappingRequest { FunctionName = "sval-fn", EventSourceArn = stream, StartingPosition = EventSourcePosition.LATEST, MaximumRetryAttempts = 3, BisectBatchOnFunctionError = true });
        Assert.Equal(3, created.MaximumRetryAttempts);
        Assert.True(created.BisectBatchOnFunctionError);
        Assert.Equal(100, created.BatchSize);
        await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.UpdateEventSourceMappingAsync(new UpdateEventSourceMappingRequest { UUID = created.UUID, MaximumRetryAttempts = 20000 }));
    }

    private async Task<string?> TryReceiveBodyAsync(string url)
    {
        var received = await Sqs.ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, WaitTimeSeconds = 1 });
        return received.Messages is not { Count: > 0 } ? null : received.Messages[0].Body;
    }

    private async Task<string> ReceiveBodyAsync(string url)
    {
        string? body = null;
        await LambdaKit.Eventually(async () => (body = await TryReceiveBodyAsync(url)) is not null, "a message on the queue", 60);
        return body!;
    }
}
