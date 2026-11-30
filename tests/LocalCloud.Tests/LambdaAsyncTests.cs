using System.Text;
using System.Text.Json;
using Amazon.Lambda;
using Amazon.Lambda.Model;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.SQS;
using Amazon.SQS.Model;
using LocalCloud.Core;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>Asynchronous invocation, retries, destinations, dead letter queues and calls from other services.</summary>
public sealed class LambdaAsyncTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    public async Task InitializeAsync() => _engine = await EngineFixture.StartAsync();
    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private AmazonLambdaClient Client => _engine.Lambda();
    private AmazonSQSClient Sqs => new(_engine.Root, _engine.Configure(new AmazonSQSConfig()));

    private const string SendPolicy = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"sqs:SendMessage","Resource":"*"}]}""";
    private const string Logger = "exports.handler = async (e) => { console.log('EVENT ' + JSON.stringify(e)); return { done: true, echo: e }; };";
    private const string Failer = "exports.handler = async (e) => { console.log('attempt ' + JSON.stringify(e)); throw new Error('boom'); };";

    private async Task<(string Url, string Arn)> QueueAsync(string name)
    {
        var url = (await Sqs.CreateQueueAsync(new CreateQueueRequest { QueueName = name })).QueueUrl;
        var arn = (await Sqs.GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["QueueArn"] })).Attributes["QueueArn"];
        return (url, arn);
    }

    private async Task<JsonElement> ReceiveJsonAsync(string url)
    {
        JsonElement found = default;
        await LambdaKit.Eventually(async () =>
        {
            var received = await Sqs.ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, WaitTimeSeconds = 1, MaxNumberOfMessages = 1 });
            if (received.Messages.Count == 0) return false;
            found = JsonDocument.Parse(received.Messages[0].Body).RootElement.Clone();
            return true;
        }, "a message on the queue");
        return found;
    }

    private Task<string> Make(string name, string code, string? role = null, Action<CreateFunctionRequest>? tweak = null) =>
        _engine.CreateAsync(name, "nodejs22.x", "index.handler", LambdaKit.Zip(("index.js", code)), role, tweak).ContinueWith(t => t.Result.FunctionArn);

    private static async Task<int> CountAsync(EngineFixture engine, string function, string text) => (await engine.LogLinesAsync(function)).Count(l => l.StartsWith(text, StringComparison.Ordinal));

    private void Advance(TimeSpan by) => _engine.Engine.Services.Clock.Set(_engine.Engine.Services.Clock.Offset + by);

    // ---------------------------------------------------------------- destinations

    [Fact]
    public async Task A_successful_event_invocation_reaches_the_success_destination()
    {
        var role = await _engine.RoleAsync("dest-role", SendPolicy);
        var (url, arn) = await QueueAsync("success-q");
        await Make("ok-fn", Logger, role);
        await Client.PutFunctionEventInvokeConfigAsync(new PutFunctionEventInvokeConfigRequest { FunctionName = "ok-fn", DestinationConfig = new DestinationConfig { OnSuccess = new OnSuccess { Destination = arn } } });
        var accepted = await Client.InvokeAsync(new InvokeRequest { FunctionName = "ok-fn", InvocationType = InvocationType.Event, Payload = """{"n":1}""" });
        Assert.Equal(202, (int)accepted.HttpStatusCode);
        var record = await ReceiveJsonAsync(url);
        Assert.Equal("Success", record.GetProperty("requestContext").GetProperty("condition").GetString());
        Assert.Equal(1, record.GetProperty("requestPayload").GetProperty("n").GetInt32());
        Assert.True(record.GetProperty("responsePayload").GetProperty("done").GetBoolean());
        Assert.EndsWith(":function:ok-fn:$LATEST", record.GetProperty("requestContext").GetProperty("functionArn").GetString());
        Assert.Equal(1, await CountAsync(_engine, "ok-fn", "EVENT"));
    }

    [Fact]
    public async Task A_failing_event_is_retried_and_then_reaches_the_failure_destination()
    {
        var role = await _engine.RoleAsync("dest-role", SendPolicy);
        var (url, arn) = await QueueAsync("failure-q");
        await Make("bad-fn", Failer, role);
        await Client.PutFunctionEventInvokeConfigAsync(new PutFunctionEventInvokeConfigRequest { FunctionName = "bad-fn", MaximumRetryAttempts = 1, DestinationConfig = new DestinationConfig { OnFailure = new OnFailure { Destination = arn } } });
        await Client.InvokeAsync(new InvokeRequest { FunctionName = "bad-fn", InvocationType = InvocationType.Event, Payload = """{"n":2}""" });
        await LambdaKit.Eventually(async () => await CountAsync(_engine, "bad-fn", "attempt") == 1, "the first attempt");
        // The retry waits one minute; the engine clock lets the test skip the wait.
        await Task.Delay(500);
        Assert.Equal(1, await CountAsync(_engine, "bad-fn", "attempt"));
        Advance(TimeSpan.FromSeconds(70));
        await LambdaKit.Eventually(async () => await CountAsync(_engine, "bad-fn", "attempt") == 2, "the retry");
        var record = await ReceiveJsonAsync(url);
        Assert.Equal("RetriesExhausted", record.GetProperty("requestContext").GetProperty("condition").GetString());
        Assert.Equal(2, record.GetProperty("requestContext").GetProperty("approximateInvokeCount").GetInt32());
        Assert.Equal(2, record.GetProperty("requestPayload").GetProperty("n").GetInt32());
        Assert.Equal("Handled", record.GetProperty("responseContext").GetProperty("functionError").GetString());
        Assert.Equal("boom", record.GetProperty("responsePayload").GetProperty("errorMessage").GetString());
        await Task.Delay(1000);
        Assert.Equal(2, await CountAsync(_engine, "bad-fn", "attempt"));
    }

    [Fact]
    public async Task With_no_retries_the_original_event_goes_to_the_dead_letter_queue()
    {
        var role = await _engine.RoleAsync("dest-role", SendPolicy);
        var (url, arn) = await QueueAsync("dead-q");
        await Make("dlq-fn", Failer, role, r => r.DeadLetterConfig = new DeadLetterConfig { TargetArn = arn });
        await Client.PutFunctionEventInvokeConfigAsync(new PutFunctionEventInvokeConfigRequest { FunctionName = "dlq-fn", MaximumRetryAttempts = 0 });
        await Client.InvokeAsync(new InvokeRequest { FunctionName = "dlq-fn", InvocationType = InvocationType.Event, Payload = """{"keep":"me"}""" });
        var original = await ReceiveJsonAsync(url);
        Assert.Equal("me", original.GetProperty("keep").GetString());
        Assert.Equal(1, await CountAsync(_engine, "dlq-fn", "attempt"));
    }

    [Fact]
    public async Task An_event_that_waits_too_long_is_dropped_with_the_age_condition()
    {
        var role = await _engine.RoleAsync("dest-role", SendPolicy);
        var (url, arn) = await QueueAsync("age-q");
        await Make("age-fn", Logger, role);
        await Client.PutFunctionEventInvokeConfigAsync(new PutFunctionEventInvokeConfigRequest { FunctionName = "age-fn", MaximumEventAgeInSeconds = 60, DestinationConfig = new DestinationConfig { OnFailure = new OnFailure { Destination = arn } } });
        await Client.PutFunctionConcurrencyAsync(new PutFunctionConcurrencyRequest { FunctionName = "age-fn", ReservedConcurrentExecutions = 0 });
        await Client.InvokeAsync(new InvokeRequest { FunctionName = "age-fn", InvocationType = InvocationType.Event, Payload = """{"late":true}""" });
        await Task.Delay(1500);
        Assert.Equal(0, await CountAsync(_engine, "age-fn", "EVENT"));
        Advance(TimeSpan.FromSeconds(120));
        var record = await ReceiveJsonAsync(url);
        Assert.Equal("EventAgeExceeded", record.GetProperty("requestContext").GetProperty("condition").GetString());
        Assert.True(record.GetProperty("requestPayload").GetProperty("late").GetBoolean());
        Assert.Equal(0, await CountAsync(_engine, "age-fn", "EVENT"));
    }

    [Fact]
    public async Task Event_invoke_settings_are_stored_listed_and_removed()
    {
        var (_, arn) = await QueueAsync("eic-q");
        await Make("eic-fn", Logger);
        var put = await Client.PutFunctionEventInvokeConfigAsync(new PutFunctionEventInvokeConfigRequest { FunctionName = "eic-fn", MaximumRetryAttempts = 0, MaximumEventAgeInSeconds = 120, DestinationConfig = new DestinationConfig { OnFailure = new OnFailure { Destination = arn } } });
        Assert.Equal(0, put.MaximumRetryAttempts);
        var got = await Client.GetFunctionEventInvokeConfigAsync(new GetFunctionEventInvokeConfigRequest { FunctionName = "eic-fn" });
        Assert.Equal(120, got.MaximumEventAgeInSeconds);
        Assert.Equal(arn, got.DestinationConfig.OnFailure.Destination);
        Assert.Single((await Client.ListFunctionEventInvokeConfigsAsync(new ListFunctionEventInvokeConfigsRequest { FunctionName = "eic-fn" })).FunctionEventInvokeConfigs);
        await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.PutFunctionEventInvokeConfigAsync(new PutFunctionEventInvokeConfigRequest { FunctionName = "eic-fn", MaximumRetryAttempts = 3 }));
        await Client.DeleteFunctionEventInvokeConfigAsync(new DeleteFunctionEventInvokeConfigRequest { FunctionName = "eic-fn" });
        await Assert.ThrowsAsync<Amazon.Lambda.Model.ResourceNotFoundException>(() => Client.GetFunctionEventInvokeConfigAsync(new GetFunctionEventInvokeConfigRequest { FunctionName = "eic-fn" }));
    }

    [Fact]
    public async Task Pending_events_survive_a_restart()
    {
        await Make("slow-start", Logger);
        await Client.PutFunctionConcurrencyAsync(new PutFunctionConcurrencyRequest { FunctionName = "slow-start", ReservedConcurrentExecutions = 0 });
        await Client.InvokeAsync(new InvokeRequest { FunctionName = "slow-start", InvocationType = InvocationType.Event, Payload = """{"queued":1}""" });
        await Task.Delay(800);
        await _engine.RestartAsync();
        Assert.Equal(0, await CountAsync(_engine, "slow-start", "EVENT"));
        await Client.DeleteFunctionConcurrencyAsync(new DeleteFunctionConcurrencyRequest { FunctionName = "slow-start" });
        Advance(TimeSpan.FromSeconds(90));
        await LambdaKit.Eventually(async () => await CountAsync(_engine, "slow-start", "EVENT") == 1, "the queued event to run after the restart");
    }

    // ---------------------------------------------------------------- other services

    [Fact]
    public async Task A_bucket_notification_invokes_the_function_when_it_is_allowed_to()
    {
        var s3 = new AmazonS3Client(_engine.Root, _engine.Configure(new AmazonS3Config { ForcePathStyle = true }));
        await s3.PutBucketAsync("trigger-bucket");
        var arn = await Make("s3-fn", Logger);
        await Client.AddPermissionAsync(new Amazon.Lambda.Model.AddPermissionRequest { FunctionName = "s3-fn", StatementId = "s3", Action = "lambda:InvokeFunction", Principal = "s3.amazonaws.com", SourceArn = "arn:aws:s3:::trigger-bucket" });
        await s3.PutBucketNotificationAsync(new PutBucketNotificationRequest
        {
            BucketName = "trigger-bucket",
            LambdaFunctionConfigurations = [new LambdaFunctionConfiguration { FunctionArn = arn, Events = [Amazon.S3.EventType.ObjectCreatedPut] }],
        });
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = "trigger-bucket", Key = "incoming/data.csv", ContentBody = "a,b" });
        var lines = await _engine.WaitForLogAsync("s3-fn", l => l.Any(x => x.StartsWith("EVENT")), "the notification to invoke the function");
        using var evt = JsonDocument.Parse(lines.First(l => l.StartsWith("EVENT")).Substring(6));
        var record = evt.RootElement.GetProperty("Records")[0];
        Assert.Equal("aws:s3", record.GetProperty("eventSource").GetString());
        Assert.Equal("incoming/data.csv", record.GetProperty("s3").GetProperty("object").GetProperty("key").GetString());
        Assert.Equal("trigger-bucket", record.GetProperty("s3").GetProperty("bucket").GetProperty("name").GetString());
    }

    [Fact]
    public async Task Another_service_needs_a_permission_to_call_a_function()
    {
        var arn = await Make("target-fn", Logger);
        var targets = _engine.Engine.Services.Targets;
        const string topic = "arn:aws:sns:us-east-1:000000000000:alerts";
        TargetDispatcher.Delivery Delivery(bool wait) => new() { TargetArn = arn, SourceArn = topic, SourceService = "sns", Payload = """{"from":"topic"}""", Caller = Principal.Service("sns", "000000000000"), WaitForResult = wait };
        var denied = await Assert.ThrowsAsync<AwsException>(() => targets.SendAsync(Delivery(true)));
        Assert.Contains("not authorized", denied.Message);
        await Client.AddPermissionAsync(new Amazon.Lambda.Model.AddPermissionRequest { FunctionName = "target-fn", StatementId = "sns", Action = "lambda:InvokeFunction", Principal = "sns.amazonaws.com", SourceArn = topic });
        var result = await targets.SendAsync(Delivery(true));
        Assert.True(JsonDocument.Parse(result!).RootElement.GetProperty("done").GetBoolean());
        Assert.Null(await targets.SendAsync(Delivery(false)));
        await LambdaKit.Eventually(async () => await CountAsync(_engine, "target-fn", "EVENT") == 2, "the topic deliveries");
        // A different topic is not covered by the source condition.
        var other = new TargetDispatcher.Delivery { TargetArn = arn, SourceArn = "arn:aws:sns:us-east-1:000000000000:other", SourceService = "sns", Payload = "{}", Caller = Principal.Service("sns", "000000000000"), WaitForResult = true };
        await Assert.ThrowsAsync<AwsException>(() => targets.SendAsync(other));
    }
}
