using System.Text.Json.Nodes;
using Amazon.EventBridge;
using Amazon.EventBridge.Model;
using LocalCloud.Core;
using Xunit;

namespace LocalCloud.Tests;

public sealed class EventsRuleTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    public async Task InitializeAsync() => _engine = await EngineFixture.StartAsync();
    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private const string Any = """{"source":["app"]}""";

    [Fact]
    public async Task A_bus_is_created_described_listed_and_deleted_and_the_default_bus_stays()
    {
        using var events = _engine.Events();
        var created = await events.CreateEventBusAsync(new CreateEventBusRequest { Name = "orders", Description = "Order events", Tags = [new Tag { Key = "team", Value = "blue" }] });
        Assert.Equal("arn:aws:events:us-east-1:000000000000:event-bus/orders", created.EventBusArn);
        var described = await events.DescribeEventBusAsync(new DescribeEventBusRequest { Name = "orders" });
        Assert.Equal("Order events", described.Description);
        Assert.Equal(created.EventBusArn, described.Arn);
        Assert.Equal(["default", "orders"], (await events.ListEventBusesAsync(new ListEventBusesRequest())).EventBuses.Select(b => b.Name));
        Assert.Equal(["orders"], (await events.ListEventBusesAsync(new ListEventBusesRequest { NamePrefix = "or" })).EventBuses.Select(b => b.Name));
        Assert.Equal("default", (await events.DescribeEventBusAsync(new DescribeEventBusRequest())).Name);
        Assert.Equal("blue", (await events.ListTagsForResourceAsync(new ListTagsForResourceRequest { ResourceARN = created.EventBusArn })).Tags.Single().Value);
        Assert.Equal("ResourceAlreadyExistsException", await EventsKit.CodeAsync(() => events.CreateEventBusAsync(new CreateEventBusRequest { Name = "orders" })));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.DeleteEventBusAsync(new DeleteEventBusRequest { Name = "default" })));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.CreateEventBusAsync(new CreateEventBusRequest { Name = "default" })));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.CreateEventBusAsync(new CreateEventBusRequest { Name = "aws.partner" })));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.CreateEventBusAsync(new CreateEventBusRequest { Name = "bad name!" })));
        await events.DeleteEventBusAsync(new DeleteEventBusRequest { Name = "orders" });
        Assert.Equal("ResourceNotFoundException", await EventsKit.CodeAsync(() => events.DescribeEventBusAsync(new DescribeEventBusRequest { Name = "orders" })));
    }

    [Fact]
    public async Task A_rule_is_put_described_listed_toggled_and_deleted()
    {
        using var events = _engine.Events();
        var put = await events.PutRuleAsync(new PutRuleRequest { Name = "r1", EventPattern = Any, Description = "first", State = RuleState.ENABLED });
        Assert.Equal("arn:aws:events:us-east-1:000000000000:rule/r1", put.RuleArn);
        var rule = await events.DescribeRuleAsync(new DescribeRuleRequest { Name = "r1" });
        Assert.Equal(Any, rule.EventPattern);
        Assert.Equal(RuleState.ENABLED, rule.State);
        Assert.Equal("first", rule.Description);
        await events.PutRuleAsync("r2", Any, disabled: true);
        Assert.Equal(["r1", "r2"], (await events.ListRulesAsync(new ListRulesRequest())).Rules.Select(r => r.Name));
        Assert.Equal(["r2"], (await events.ListRulesAsync(new ListRulesRequest { NamePrefix = "r2" })).Rules.Select(r => r.Name));
        await events.DisableRuleAsync(new DisableRuleRequest { Name = "r1" });
        Assert.Equal(RuleState.DISABLED, (await events.DescribeRuleAsync(new DescribeRuleRequest { Name = "r1" })).State);
        await events.EnableRuleAsync(new EnableRuleRequest { Name = "r1" });
        Assert.Equal(RuleState.ENABLED, (await events.DescribeRuleAsync(new DescribeRuleRequest { Name = "r1" })).State);
        await events.PutRuleAsync(new PutRuleRequest { Name = "r1", EventPattern = """{"source":["changed"]}""" });
        Assert.Equal("""{"source":["changed"]}""", (await events.DescribeRuleAsync(new DescribeRuleRequest { Name = "r1" })).EventPattern);
        await events.DeleteRuleAsync(new DeleteRuleRequest { Name = "r1" });
        Assert.Equal("ResourceNotFoundException", await EventsKit.CodeAsync(() => events.DescribeRuleAsync(new DescribeRuleRequest { Name = "r1" })));
        Assert.Equal("ResourceNotFoundException", await EventsKit.CodeAsync(() => events.EnableRuleAsync(new EnableRuleRequest { Name = "r1" })));
        Assert.Equal("ResourceNotFoundException", await EventsKit.CodeAsync(() => events.PutRuleAsync("r3", Any, "nobus")));
    }

    [Fact]
    public async Task A_rule_needs_exactly_one_of_a_pattern_and_a_schedule_and_both_must_be_valid()
    {
        using var events = _engine.Events();
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.PutRuleAsync(new PutRuleRequest { Name = "none" })));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.PutRuleAsync(new PutRuleRequest { Name = "both", EventPattern = Any, ScheduleExpression = "rate(1 minute)" })));
        Assert.Equal("InvalidEventPatternException", await EventsKit.CodeAsync(() => events.PutRuleAsync("bad", """{"source":"x"}""")));
        await events.CreateEventBusAsync(new CreateEventBusRequest { Name = "custom" });
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.PutRuleAsync(new PutRuleRequest { Name = "s", ScheduleExpression = "rate(1 minute)", EventBusName = "custom" })));
        foreach (var expression in new[] { "rate(1 minutes)", "rate(2 minute)", "rate(0 minutes)", "rate(5 seconds)", "rate(x minutes)", "cron(0 12 * * *)", "cron(0 12 * * ? ? ?)", "cron(0 12 1 * 2 *)", "cron(61 12 * * ? *)", "cron(0 25 * * ? *)", "cron(0 12 * 13 ? *)", "every minute", "rate(1 hour" })
            Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.PutRuleAsync(new PutRuleRequest { Name = "s", ScheduleExpression = expression })));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.PutRuleAsync(new PutRuleRequest { Name = "x", EventPattern = Any, State = new RuleState("MAYBE") })));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.PutRuleAsync("bad name", Any)));
        await events.PutRuleAsync(new PutRuleRequest { Name = "ok", ScheduleExpression = "cron(0/15 8-17 ? * MON-FRI *)" });
    }

    [Fact]
    public async Task Rules_are_paged()
    {
        using var events = _engine.Events();
        for (var i = 0; i < 5; i++) await events.PutRuleAsync($"rule-{i}", Any);
        var seen = new List<string>();
        string? token = null;
        do
        {
            var page = await events.ListRulesAsync(new ListRulesRequest { Limit = 2, NextToken = token });
            seen.AddRange(page.Rules.Select(r => r.Name));
            token = page.NextToken;
        } while (token is not null);
        Assert.Equal(Enumerable.Range(0, 5).Select(i => $"rule-{i}"), seen);
    }

    [Fact]
    public async Task Targets_are_put_listed_found_by_arn_and_removed_with_the_limit_of_five()
    {
        using var events = _engine.Events();
        await events.PutRuleAsync("r", Any);
        await events.TargetAsync("r", EventsKit.Function, "a", change: t => { t.Input = """{"x":1}"""; t.RetryPolicy = new RetryPolicy { MaximumRetryAttempts = 3, MaximumEventAgeInSeconds = 300 }; });
        await events.TargetAsync("r", "arn:aws:sqs:us-east-1:000000000000:q", "b", change: t => t.SqsParameters = new SqsParameters { MessageGroupId = "g" });
        await events.TargetAsync("r", "arn:aws:sqs:us-east-1:000000000000:q2", "c", change: t => t.InputTransformer = new InputTransformer { InputPathsMap = new() { ["who"] = "$.detail.who" }, InputTemplate = "hi <who>" });
        var list = (await events.ListTargetsByRuleAsync(new ListTargetsByRuleRequest { Rule = "r" })).Targets;
        Assert.Equal(["a", "b", "c"], list.Select(t => t.Id));
        Assert.Equal(3, list[0].RetryPolicy.MaximumRetryAttempts);
        Assert.Equal("g", list[1].SqsParameters.MessageGroupId);
        Assert.Equal("hi <who>", list[2].InputTransformer.InputTemplate);
        Assert.Equal(["r"], (await events.ListRuleNamesByTargetAsync(new ListRuleNamesByTargetRequest { TargetArn = EventsKit.Function })).RuleNames);
        Assert.Empty((await events.ListRuleNamesByTargetAsync(new ListRuleNamesByTargetRequest { TargetArn = "arn:aws:sqs:us-east-1:000000000000:none" })).RuleNames);
        await events.TargetAsync("r", EventsKit.Function, "d");
        await events.TargetAsync("r", EventsKit.Function, "e");
        Assert.Equal("LimitExceededException", await EventsKit.CodeAsync(() => events.TargetAsync("r", EventsKit.Function, "f")));
        await events.TargetAsync("r", "arn:aws:lambda:us-east-1:000000000000:function:other", "a");
        Assert.Equal(5, (await events.ListTargetsByRuleAsync(new ListTargetsByRuleRequest { Rule = "r" })).Targets.Count);
        var removed = await events.RemoveTargetsAsync(new RemoveTargetsRequest { Rule = "r", Ids = ["a", "b"] });
        Assert.Equal(0, removed.FailedEntryCount);
        Assert.Equal(3, (await events.ListTargetsByRuleAsync(new ListTargetsByRuleRequest { Rule = "r" })).Targets.Count);
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.DeleteRuleAsync(new DeleteRuleRequest { Name = "r" })));
        await events.DeleteRuleAsync(new DeleteRuleRequest { Name = "r", Force = true });
        Assert.Equal("ResourceNotFoundException", await EventsKit.CodeAsync(() => events.ListTargetsByRuleAsync(new ListTargetsByRuleRequest { Rule = "r" })));
    }

    [Fact]
    public async Task Bad_targets_are_refused()
    {
        using var events = _engine.Events();
        await events.PutRuleAsync("r", Any);
        var cases = new Dictionary<string, Action<Target>>
        {
            ["arn"] = t => t.Arn = "not-an-arn",
            ["two inputs"] = t => { t.Input = "{}"; t.InputPath = "$.detail"; },
            ["bad json"] = t => t.Input = "{nope",
            ["bad path"] = t => t.InputPath = "detail.x",
            ["placeholder"] = t => t.InputTransformer = new InputTransformer { InputPathsMap = new(), InputTemplate = "hi <who>" },
            ["path map"] = t => t.InputTransformer = new InputTransformer { InputPathsMap = new() { ["who"] = "detail" }, InputTemplate = "<who>" },
            ["retry"] = t => t.RetryPolicy = new RetryPolicy { MaximumRetryAttempts = 500 },
            ["age"] = t => t.RetryPolicy = new RetryPolicy { MaximumEventAgeInSeconds = 5 },
            ["dlq"] = t => t.DeadLetterConfig = new DeadLetterConfig { Arn = "arn:aws:sns:us-east-1:000000000000:t" },
        };
        foreach (var (label, change) in cases)
            Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.TargetAsync("r", EventsKit.Function, "t", change: change)));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.TargetAsync("r", EventsKit.Function, "bad id!")));
        Assert.Equal("NotImplemented", await EventsKit.CodeAsync(() => events.TargetAsync("r", EventsKit.Function, "t", change: t => t.EcsParameters = new EcsParameters { TaskDefinitionArn = "x" })));
        Assert.Equal("ResourceNotFoundException", await EventsKit.CodeAsync(() => events.TargetAsync("ghost", EventsKit.Function)));
        Assert.Empty((await events.ListTargetsByRuleAsync(new ListTargetsByRuleRequest { Rule = "r" })).Targets);
    }

    [Fact]
    public async Task Tags_on_buses_and_rules_are_added_listed_and_removed()
    {
        using var events = _engine.Events();
        await events.PutRuleAsync(new PutRuleRequest { Name = "tagged", EventPattern = Any, Tags = [new Tag { Key = "a", Value = "1" }] });
        const string arn = "arn:aws:events:us-east-1:000000000000:rule/tagged";
        await events.TagResourceAsync(new TagResourceRequest { ResourceARN = arn, Tags = [new Tag { Key = "b", Value = "2" }] });
        Assert.Equal(["a", "b"], (await events.ListTagsForResourceAsync(new ListTagsForResourceRequest { ResourceARN = arn })).Tags.Select(t => t.Key));
        await events.UntagResourceAsync(new UntagResourceRequest { ResourceARN = arn, TagKeys = ["a"] });
        Assert.Equal(["b"], (await events.ListTagsForResourceAsync(new ListTagsForResourceRequest { ResourceARN = arn })).Tags.Select(t => t.Key));
        Assert.Equal("ResourceNotFoundException", await EventsKit.CodeAsync(() => events.ListTagsForResourceAsync(new ListTagsForResourceRequest { ResourceARN = "arn:aws:events:us-east-1:000000000000:rule/none" })));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.TagResourceAsync(new TagResourceRequest { ResourceARN = arn, Tags = [new Tag { Key = "aws:x", Value = "" }] })));
    }

    [Fact]
    public async Task A_bus_policy_is_added_listed_and_removed_by_statement()
    {
        using var events = _engine.Events();
        await events.CreateEventBusAsync(new CreateEventBusRequest { Name = "shared" });
        await events.PutPermissionAsync(new PutPermissionRequest { EventBusName = "shared", StatementId = "one", Principal = "111122223333", Action = "events:PutEvents" });
        await events.PutPermissionAsync(new PutPermissionRequest { EventBusName = "shared", StatementId = "two", Principal = "*", Action = "events:PutEvents", Condition = new Condition { Type = "StringEquals", Key = "aws:PrincipalOrgID", Value = "o-1" } });
        var policy = JsonNode.Parse((await events.DescribeEventBusAsync(new DescribeEventBusRequest { Name = "shared" })).Policy)!;
        Assert.Equal(["one", "two"], policy["Statement"]!.AsArray().Select(s => (string)s!["Sid"]!));
        Assert.Equal("arn:aws:iam::111122223333:root", (string)policy["Statement"]![0]!["Principal"]!["AWS"]!);
        Assert.Equal("o-1", (string)policy["Statement"]![1]!["Condition"]!["StringEquals"]!["aws:PrincipalOrgID"]!);
        Assert.Equal("ResourceAlreadyExistsException", await EventsKit.CodeAsync(() => events.PutPermissionAsync(new PutPermissionRequest { EventBusName = "shared", StatementId = "one", Principal = "*" })));
        await events.RemovePermissionAsync(new RemovePermissionRequest { EventBusName = "shared", StatementId = "one" });
        Assert.Equal("ResourceNotFoundException", await EventsKit.CodeAsync(() => events.RemovePermissionAsync(new RemovePermissionRequest { EventBusName = "shared", StatementId = "one" })));
        await events.RemovePermissionAsync(new RemovePermissionRequest { EventBusName = "shared", RemoveAllPermissions = true });
        Assert.Null((await events.DescribeEventBusAsync(new DescribeEventBusRequest { Name = "shared" })).Policy);
        Assert.Equal("MalformedPolicyDocument", await EventsKit.CodeAsync(() => events.PutPermissionAsync(new PutPermissionRequest { EventBusName = "shared", Policy = "{nope" })));
    }

    [Fact]
    public async Task Rules_targets_and_schedules_survive_a_restart()
    {
        using (var events = _engine.Events())
        {
            await events.PutRuleAsync("durable", Any);
            await events.TargetAsync("durable", EventsKit.Function, "keep");
            await events.PutRuleAsync(new PutRuleRequest { Name = "tick", ScheduleExpression = "rate(5 minutes)" });
        }
        await _engine.RestartAsync();
        using var after = _engine.Events();
        Assert.Equal("keep", (await after.ListTargetsByRuleAsync(new ListTargetsByRuleRequest { Rule = "durable" })).Targets.Single().Id);
        Assert.Equal("rate(5 minutes)", (await after.DescribeRuleAsync(new DescribeRuleRequest { Name = "tick" })).ScheduleExpression);
    }

    [Fact]
    public async Task Access_is_checked_against_the_rule_arn()
    {
        var (user, _) = await _engine.UserAsync("ruler", SecurityKit.Allow("events:PutRule", "arn:aws:events:us-east-1:000000000000:rule/team-*"));
        using var events = _engine.Events(user);
        await events.PutRuleAsync("team-one", Any);
        Assert.Equal("AccessDeniedException", await EventsKit.CodeAsync(() => events.PutRuleAsync("other", Any)));
        Assert.Equal("AccessDeniedException", await EventsKit.CodeAsync(() => events.DeleteRuleAsync(new DeleteRuleRequest { Name = "team-one" })));
        Assert.Equal("AccessDeniedException", await EventsKit.CodeAsync(() => events.ListRulesAsync(new ListRulesRequest())));
    }
}
