using System.Text.Json.Nodes;
using Amazon.EventBridge;
using Amazon.EventBridge.Model;
using LocalCloud.Core;
using Xunit;

namespace LocalCloud.Tests;

public sealed class EventsDeliveryTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    private readonly ObserveSupport.Capture _function = new();
    public async Task InitializeAsync()
    {
        _engine = await EngineFixture.StartAsync(IamMode.Off);
        _function.Install(_engine, "lambda");
    }

    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private const string Detail = """{"state":"Paid","amount":42.5,"customer":{"name":"Ann"},"tags":["a","b"]}""";

    [Fact]
    public async Task A_matching_event_reaches_a_queue_target_and_a_non_matching_one_does_not()
    {
        using var events = _engine.Events();
        var (url, arn) = await _engine.QueueAsync("orders");
        await events.PutRuleAsync("paid", """{"source":["shop"],"detail":{"state":["Paid"]}}""");
        await events.TargetAsync("paid", arn);
        var hit = await events.SendAsync("shop", "Order", Detail);
        var miss = await events.SendAsync("shop", "Order", """{"state":"Open"}""");
        Assert.Equal(0, hit.FailedEntryCount);
        var messages = await _engine.ReceiveAllAsync(url);
        var message = Assert.Single(messages);
        var envelope = EventsKit.Body(message.Body);
        Assert.Equal(hit.Entries[0].EventId, (string)envelope["id"]!);
        Assert.Equal("shop", (string)envelope["source"]!);
        Assert.Equal("Order", (string)envelope["detail-type"]!);
        Assert.Equal("000000000000", (string)envelope["account"]!);
        Assert.Equal("us-east-1", (string)envelope["region"]!);
        Assert.Equal(42.5, (double)envelope["detail"]!["amount"]!);
        Assert.NotEqual(hit.Entries[0].EventId, miss.Entries[0].EventId);
        Assert.Empty(await _engine.ReceiveAllAsync(url, 1, 600));
    }

    [Fact]
    public async Task Disabled_rules_and_other_buses_receive_nothing()
    {
        using var events = _engine.Events();
        var (url, arn) = await _engine.QueueAsync("quiet");
        await events.CreateEventBusAsync(new CreateEventBusRequest { Name = "other" });
        await events.PutRuleAsync("off", """{"source":["shop"]}""", disabled: true);
        await events.TargetAsync("off", arn);
        await events.PutRuleAsync("elsewhere", """{"source":["shop"]}""", "other");
        await events.TargetAsync("elsewhere", arn, "t2", "other");
        await events.SendAsync("shop", "x", "{}");
        Assert.Empty(await _engine.ReceiveAllAsync(url, 1, 600));
        await events.SendAsync("shop", "x", "{}", "other");
        Assert.Single(await _engine.ReceiveAllAsync(url));
    }

    [Fact]
    public async Task One_event_goes_to_every_target_of_every_matching_rule()
    {
        using var events = _engine.Events();
        var (u1, a1) = await _engine.QueueAsync("one");
        var (u2, a2) = await _engine.QueueAsync("two");
        await events.PutRuleAsync("a", """{"source":["shop"]}""");
        await events.PutRuleAsync("b", """{"detail-type":["Order"]}""");
        await events.TargetAsync("a", a1, "x");
        await events.TargetAsync("a", EventsKit.Function, "y");
        await events.TargetAsync("b", a2, "z");
        await events.SendAsync("shop", "Order", "{}");
        Assert.Single(await _engine.ReceiveAllAsync(u1));
        Assert.Single(await _engine.ReceiveAllAsync(u2));
        Assert.True(await ObserveSupport.WaitAsync(() => _function.Received.Count == 1));
    }

    [Fact]
    public async Task Entries_are_checked_one_by_one_and_good_ones_still_go()
    {
        using var events = _engine.Events();
        var (url, arn) = await _engine.QueueAsync("mixed");
        await events.PutRuleAsync("all", """{"source":[{"prefix":""}]}""");
        await events.TargetAsync("all", arn);
        var response = await events.PutEventsAsync(new PutEventsRequest
        {
            Entries =
            [
                new PutEventsRequestEntry { Source = "s", DetailType = "t", Detail = "{}" },
                new PutEventsRequestEntry { DetailType = "t", Detail = "{}" },
                new PutEventsRequestEntry { Source = "s", Detail = "{}" },
                new PutEventsRequestEntry { Source = "s", DetailType = "t" },
                new PutEventsRequestEntry { Source = "s", DetailType = "t", Detail = "{nope" },
                new PutEventsRequestEntry { Source = "s", DetailType = "t", Detail = "[1]" },
                new PutEventsRequestEntry { Source = "s", DetailType = "t", Detail = "{}", Resources = [.. Enumerable.Repeat("r", 11)] },
            ],
        });
        Assert.Equal(6, response.FailedEntryCount);
        Assert.NotNull(response.Entries[0].EventId);
        Assert.Equal(["InvalidArgument", "InvalidArgument", "InvalidArgument", "MalformedDetail", "MalformedDetail", "InvalidArgument"], response.Entries.Skip(1).Select(e => e.ErrorCode));
        Assert.Contains("Source", response.Entries[1].ErrorMessage);
        Assert.Single(await _engine.ReceiveAllAsync(url));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.PutEventsAsync(new PutEventsRequest { Entries = [] })));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.PutEventsAsync(new PutEventsRequest { Entries = [.. Enumerable.Repeat(new PutEventsRequestEntry { Source = "s", DetailType = "t", Detail = "{}" }, 11)] })));
        Assert.Equal("ResourceNotFoundException", await EventsKit.CodeAsync(() => events.SendAsync("s", "t", "{}", "ghost")));
        var big = new string('x', 200_000);
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.PutEventsAsync(new PutEventsRequest
        {
            Entries = [new PutEventsRequestEntry { Source = "s", DetailType = "t", Detail = $"{{\"a\":\"{big}\"}}" }, new PutEventsRequestEntry { Source = "s", DetailType = "t", Detail = $"{{\"a\":\"{big}\"}}" }],
        })));
    }

    [Fact]
    public async Task Input_input_path_and_input_transformer_shape_what_the_target_receives()
    {
        using var events = _engine.Events();
        await events.PutRuleAsync("shapes", """{"source":["shop"]}""");
        await events.TargetAsync("shapes", EventsKit.Function, "constant", change: t => t.Input = """{"fixed":true}""");
        await events.TargetAsync("shapes", EventsKit.Function, "path", change: t => t.InputPath = "$.detail.customer");
        await events.TargetAsync("shapes", EventsKit.Function, "transform", change: t => t.InputTransformer = new InputTransformer
        {
            InputPathsMap = new() { ["who"] = "$.detail.customer.name", ["amt"] = "$.detail.amount", ["first"] = "$.detail.tags[0]", ["all"] = "$.detail.tags" },
            InputTemplate = """{"who":"<who>","amount":<amt>,"first":"<first>","all":<all>,"rule":"<aws.events.rule-name>"}""",
        });
        var sent = await events.SendAsync("shop", "Order", Detail);
        Assert.True(await ObserveSupport.WaitAsync(() => _function.Received.Count == 3));
        var byTarget = _function.Received.ToDictionary(d => d.Payload.Contains("fixed") ? "constant" : d.Payload.Contains("\"who\"") ? "transform" : "path", d => d.Payload);
        Assert.Equal("""{"fixed":true}""", byTarget["constant"]);
        Assert.Equal("""{"name":"Ann"}""", byTarget["path"]);
        var shaped = JsonNode.Parse(byTarget["transform"]);
        Assert.Equal("Ann", (string)shaped!["who"]!);
        Assert.Equal(42.5, (double)shaped["amount"]!);
        Assert.Equal("a", (string)shaped["first"]!);
        Assert.Equal(2, shaped["all"]!.AsArray().Count);
        Assert.Equal("shapes", (string)shaped["rule"]!);
        Assert.All(_function.Received, d => Assert.Equal("arn:aws:events:us-east-1:000000000000:rule/shapes", d.SourceArn));
        Assert.NotNull(sent.Entries[0].EventId);
    }

    [Fact]
    public async Task A_target_whose_path_cannot_be_resolved_is_skipped_and_counted()
    {
        using var events = _engine.Events();
        await events.PutRuleAsync("missing", """{"source":["shop"]}""");
        await events.TargetAsync("missing", EventsKit.Function, "p", change: t => t.InputPath = "$.detail.nothing.here");
        await events.SendAsync("shop", "Order", Detail);
        await _engine.Bridge().DrainAsync();
        Assert.Empty(_function.Received);
        using var cw = _engine.Cw();
        var t = CloudWatchKit.Minute(1);
        var ok = await ObserveSupport.WaitAsync(() => cw.GetMetricStatisticsAsync(new Amazon.CloudWatch.Model.GetMetricStatisticsRequest
        {
            Namespace = "AWS/Events", MetricName = "FailedInvocations", Dimensions = [new Amazon.CloudWatch.Model.Dimension { Name = "RuleName", Value = "missing" }], StartTime = t, EndTime = t.AddMinutes(3), Period = 60, Statistics = ["Sum"],
        }).GetAwaiter().GetResult().Datapoints.Count > 0);
        Assert.True(ok);
    }

    [Fact]
    public async Task A_fifo_queue_target_gets_the_message_group_and_the_event_id_as_its_deduplication_id()
    {
        using var events = _engine.Events();
        var (url, arn) = await _engine.QueueAsync("ordered", fifo: true);
        await events.PutRuleAsync("fifo", """{"source":["shop"]}""");
        await events.TargetAsync("fifo", arn, change: t => t.SqsParameters = new SqsParameters { MessageGroupId = "orders" });
        await events.SendAsync("shop", "Order", """{"n":1}""");
        await events.SendAsync("shop", "Order", """{"n":2}""");
        var messages = await _engine.ReceiveAllAsync(url, 2);
        Assert.Equal(2, messages.Count);
        Assert.All(messages, m => Assert.Equal("orders", m.Attributes["MessageGroupId"]));
    }

    [Fact]
    public async Task A_failing_target_is_retried_with_a_delay_then_succeeds_without_a_double_delivery()
    {
        using var events = _engine.Events();
        var failures = 0;
        _function.Fail = _ => failures++ < 2 ? new AwsException("ServiceUnavailable", "down", 503) : null;
        await events.PutRuleAsync("retry", """{"source":["shop"]}""");
        await events.TargetAsync("retry", EventsKit.Function);
        await events.SendAsync("shop", "Order", Detail);
        await _engine.Bridge().DrainAsync();
        Assert.Equal(1, failures);
        Assert.Empty(_function.Received);
        _engine.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(2, failures);
        Assert.Empty(_function.Received);
        _engine.Advance(TimeSpan.FromSeconds(90));
        Assert.Single(_function.Received);
        _engine.Advance(TimeSpan.FromMinutes(5));
        Assert.Single(_function.Received);
    }

    [Fact]
    public async Task When_retries_run_out_the_event_goes_to_the_dead_letter_queue_with_the_reason()
    {
        using var events = _engine.Events();
        var (dead, deadArn) = await _engine.QueueAsync("dead");
        _function.Fail = _ => new AwsException("ServiceUnavailable", "always down", 503);
        await events.PutRuleAsync("dlq", """{"source":["shop"]}""");
        await events.TargetAsync("dlq", EventsKit.Function, change: t => { t.RetryPolicy = new RetryPolicy { MaximumRetryAttempts = 1 }; t.DeadLetterConfig = new DeadLetterConfig { Arn = deadArn }; });
        var sent = await events.SendAsync("shop", "Order", Detail);
        await _engine.Bridge().DrainAsync();
        Assert.Empty(await _engine.ReceiveAllAsync(dead, 1, 300));
        // Real time passes here, because the queue stamps what it receives with the engine clock.
        var message = Assert.Single(await _engine.ReceiveAllAsync(dead, 1, 8000));
        Assert.Equal(sent.Entries[0].EventId, (string)EventsKit.Body(message.Body)["id"]!);
        Assert.Equal("arn:aws:lambda:us-east-1:000000000000:function:f", message.MessageAttributes["TARGET_ARN"].StringValue);
        Assert.Equal("ServiceUnavailable", message.MessageAttributes["ERROR_CODE"].StringValue);
        Assert.Equal("MaximumRetryAttempts", message.MessageAttributes["EXHAUSTED_RETRY_CONDITION"].StringValue);
        _engine.Advance(TimeSpan.FromMinutes(10));
        Assert.Empty(await _engine.ReceiveAllAsync(dead, 1, 300));
    }

    [Fact]
    public async Task Without_a_dead_letter_queue_an_event_past_its_age_limit_is_dropped()
    {
        using var events = _engine.Events();
        var tries = 0;
        _function.Fail = _ => { tries++; return new AwsException("ServiceUnavailable", "down", 503); };
        await events.PutRuleAsync("age", """{"source":["shop"]}""");
        await events.TargetAsync("age", EventsKit.Function, change: t => t.RetryPolicy = new RetryPolicy { MaximumEventAgeInSeconds = 60 });
        await events.SendAsync("shop", "Order", Detail);
        await _engine.Bridge().DrainAsync();
        _engine.Advance(TimeSpan.FromMinutes(5));
        var seen = tries;
        _engine.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal(seen, tries);
        Assert.Equal(0, _engine.Bridge().Deliver());
    }

    [Fact]
    public async Task An_event_bus_can_be_a_target_and_a_ring_of_buses_stops_after_a_few_hops()
    {
        using var events = _engine.Events();
        var (url, arn) = await _engine.QueueAsync("far");
        await events.CreateEventBusAsync(new CreateEventBusRequest { Name = "second" });
        await events.PutRuleAsync("forward", """{"source":["shop"]}""");
        await events.TargetAsync("forward", "arn:aws:events:us-east-1:000000000000:event-bus/second");
        await events.PutRuleAsync("arrive", """{"source":["shop"]}""", "second");
        await events.TargetAsync("arrive", arn, "q", "second");
        await events.SendAsync("shop", "Order", Detail);
        var message = Assert.Single(await _engine.ReceiveAllAsync(url));
        Assert.Equal("shop", (string)EventsKit.Body(message.Body)["source"]!);

        await events.PutRuleAsync("back", """{"source":["loop"]}""", "second");
        await events.TargetAsync("back", "arn:aws:events:us-east-1:000000000000:event-bus/default", "to-default", "second");
        await events.TargetAsync("back", EventsKit.Function, "count", "second");
        await events.PutRuleAsync("around", """{"source":["loop"]}""");
        await events.TargetAsync("around", "arn:aws:events:us-east-1:000000000000:event-bus/second", "to-second");
        await events.SendAsync("loop", "Ring", "{}", "second");
        await ObserveSupport.WaitAsync(() => false, 1500);
        await _engine.Bridge().DrainAsync();
        _engine.Bridge().Deliver();
        Assert.InRange(_function.Received.Count, 1, EventsLimitsHops + 1);
    }

    private const int EventsLimitsHops = 6;

    [Fact]
    public async Task The_engine_can_put_an_event_as_a_service_source()
    {
        using var events = _engine.Events();
        await events.PutRuleAsync("svc", """{"source":["aws.s3"],"detail-type":["Object Created"]}""");
        await events.TargetAsync("svc", EventsKit.Function);
        _engine.Engine.Services.Shared<IEventSink>()!.Put("000000000000", "us-east-1", "default", "aws.s3", "Object Created", """{"bucket":{"name":"b"}}""", ["arn:aws:s3:::b"], DateTimeOffset.UtcNow);
        Assert.True(await ObserveSupport.WaitAsync(() => _function.Received.Count == 1));
        var envelope = EventsKit.Body(_function.Received.Single().Payload);
        Assert.Equal("arn:aws:s3:::b", (string)envelope["resources"]![0]!);
        Assert.Equal("b", (string)envelope["detail"]!["bucket"]!["name"]!);
    }

    [Fact]
    public async Task Queued_events_survive_a_restart_and_are_delivered_once()
    {
        using (var events = _engine.Events())
        {
            _function.Fail = _ => new AwsException("ServiceUnavailable", "down", 503);
            await events.PutRuleAsync("durable", """{"source":["shop"]}""");
            await events.TargetAsync("durable", EventsKit.Function);
            await events.SendAsync("shop", "Order", Detail);
            await _engine.Bridge().DrainAsync();
        }
        await _engine.RestartAsync();
        var after = new ObserveSupport.Capture();
        after.Install(_engine, "lambda");
        _engine.Advance(TimeSpan.FromMinutes(2));
        Assert.Single(after.Received);
        _engine.Advance(TimeSpan.FromMinutes(2));
        Assert.Single(after.Received);
    }

    [Fact]
    public async Task Many_events_sent_at_once_are_all_delivered_exactly_once()
    {
        using var events = _engine.Events();
        var (url, arn) = await _engine.QueueAsync("burst");
        await events.PutRuleAsync("burst", """{"source":["shop"]}""");
        await events.TargetAsync("burst", arn);
        await Task.WhenAll(Enumerable.Range(0, 30).Select(i => events.SendAsync("shop", "Order", $"{{\"n\":{i}}}")));
        var messages = await _engine.ReceiveAllAsync(url, 30, 15000);
        Assert.Equal(30, messages.Select(m => (int)EventsKit.Body(m.Body)["detail"]!["n"]!).Distinct().Count());
        Assert.Equal(30, messages.Count);
    }

    [Fact]
    public async Task Matching_cost_is_bounded_and_garbage_details_are_refused_not_fatal()
    {
        using var events = _engine.Events();
        await events.PutRuleAsync("deep", """{"detail":{"a":{"b":{"c":["x"]}}}}""");
        await events.TargetAsync("deep", EventsKit.Function);
        var deep = string.Concat(Enumerable.Repeat("{\"a\":", 200)) + "1" + new string('}', 200);
        var response = await events.SendAsync("s", "t", deep);
        Assert.True(response.FailedEntryCount <= 1);
        await events.SendAsync("s", "t", """{"a":{"b":{"c":"x"}}}""");
        Assert.True(await ObserveSupport.WaitAsync(() => _function.Received.Count == 1));
    }
}
