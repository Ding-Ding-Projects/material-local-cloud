using System.Text.Json.Nodes;
using Amazon.EventBridge;
using Amazon.EventBridge.Model;
using LocalCloud.Core;
using LocalCloud.Services.Events;
using Xunit;

namespace LocalCloud.Tests;

public sealed class EventsScheduleTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    private readonly ObserveSupport.Capture _function = new();
    public async Task InitializeAsync()
    {
        _engine = await EngineFixture.StartAsync(IamMode.Off);
        _function.Install(_engine, "lambda");
    }

    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private static DateTimeOffset At(string text) => DateTimeOffset.Parse(text, null, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal);

    [Theory]
    [InlineData("cron(0 12 * * ? *)", "2026-11-30T10:00:00Z", "2026-11-30T12:00:00Z")]
    [InlineData("cron(0 12 * * ? *)", "2026-11-30T12:00:00Z", "2026-12-01T12:00:00Z")]
    [InlineData("cron(0/15 * * * ? *)", "2026-11-30T10:07:30Z", "2026-11-30T10:15:00Z")]
    [InlineData("cron(0/15 * * * ? *)", "2026-11-30T10:45:00Z", "2026-11-30T11:00:00Z")]
    [InlineData("cron(0 8 ? * MON-FRI *)", "2026-12-04T09:00:00Z", "2026-12-07T08:00:00Z")]
    [InlineData("cron(0 8 ? * 2 *)", "2026-11-30T09:00:00Z", "2026-12-07T08:00:00Z")]
    [InlineData("cron(15 10 L * ? *)", "2026-11-01T00:00:00Z", "2026-11-30T10:15:00Z")]
    [InlineData("cron(0 0 1 JAN ? 2030)", "2026-11-30T00:00:00Z", "2030-01-01T00:00:00Z")]
    [InlineData("cron(0 12 29 2 ? *)", "2026-11-30T00:00:00Z", "2028-02-29T12:00:00Z")]
    [InlineData("cron(5,35 9-10 * * ? *)", "2026-11-30T09:36:00Z", "2026-11-30T10:05:00Z")]
    [InlineData("rate(5 minutes)", "2026-11-30T10:00:00Z", "2026-11-30T10:05:00Z")]
    [InlineData("rate(1 day)", "2026-11-30T10:00:00Z", "2026-12-01T10:00:00Z")]
    public void The_next_time_follows_the_expression(string expression, string after, string expected) => Assert.Equal(At(expected), Schedule.Parse(expression).Next(At(after)));

    [Fact]
    public void A_cron_expression_that_can_never_fire_again_has_no_next_time()
    {
        Assert.Null(Schedule.Parse("cron(0 0 1 1 ? 2020)").Next(At("2026-11-30T00:00:00Z")));
        Assert.Null(Schedule.Parse("cron(0 0 31 2 ? *)").Next(At("2026-11-30T00:00:00Z")));
    }

    [Fact]
    public void Random_text_never_causes_anything_but_a_schedule_error()
    {
        var random = new Random(5);
        const string alphabet = "rate()cron 0123456789*?,-/LWMONFRIJAN#minutehourday";
        for (var i = 0; i < 800; i++)
        {
            var text = new string(Enumerable.Range(0, random.Next(1, 30)).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
            try { Schedule.Parse(text).Next(At("2026-11-30T00:00:00Z")); }
            catch (AwsException e) { Assert.Equal("ValidationException", e.Code); }
        }
    }

    private async Task RuleAsync(AmazonEventBridgeClient events, string name, string expression, bool disabled = false)
    {
        await events.PutRuleAsync(new PutRuleRequest { Name = name, ScheduleExpression = expression, State = disabled ? RuleState.DISABLED : RuleState.ENABLED });
        await events.TargetAsync(name, EventsKit.Function);
    }

    private static string[] Times(ObserveSupport.Capture capture) => capture.Received.Select(d => (string)EventsKit.Body(d.Payload)["time"]!).Order().ToArray();

    [Fact]
    public async Task A_rate_rule_fires_once_per_slot_as_the_engine_clock_moves()
    {
        using var events = _engine.Events();
        await RuleAsync(events, "tick", "rate(1 minute)");
        _engine.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(10));
        Assert.Equal(5, _function.Received.Count);
        var times = Times(_function);
        Assert.Equal(5, times.Distinct().Count());
        var first = EventsKit.Body(_function.Received.First().Payload);
        Assert.Equal("aws.events", (string)first["source"]!);
        Assert.Equal("Scheduled Event", (string)first["detail-type"]!);
        Assert.Equal("arn:aws:events:us-east-1:000000000000:rule/tick", (string)first["resources"]![0]!);
        Assert.Equal(60, (At(times[1]) - At(times[0])).TotalSeconds);
        _engine.Bridge().Sweep();
        Assert.Equal(5, _function.Received.Count);
    }

    [Fact]
    public async Task A_disabled_rule_does_not_fire_and_a_re_enabled_one_starts_from_now()
    {
        using var events = _engine.Events();
        await RuleAsync(events, "paused", "rate(1 minute)", disabled: true);
        _engine.Advance(TimeSpan.FromMinutes(5));
        Assert.Empty(_function.Received);
        await events.EnableRuleAsync(new EnableRuleRequest { Name = "paused" });
        _engine.Advance(TimeSpan.FromSeconds(30));
        Assert.Empty(_function.Received);
        _engine.Advance(TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(30));
        Assert.Equal(2, _function.Received.Count);
        await events.DisableRuleAsync(new DisableRuleRequest { Name = "paused" });
        _engine.Advance(TimeSpan.FromMinutes(20));
        Assert.Equal(2, _function.Received.Count);
    }

    [Fact]
    public async Task A_schedule_neither_loses_nor_repeats_a_slot_across_a_restart()
    {
        using (var events = _engine.Events()) await RuleAsync(events, "durable", "rate(1 minute)");
        _engine.Advance(TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(5));
        Assert.Equal(3, _function.Received.Count);
        await _engine.RestartAsync();
        var after = new ObserveSupport.Capture();
        after.Install(_engine, "lambda");
        _engine.Advance(TimeSpan.FromMinutes(6) + TimeSpan.FromSeconds(5));
        Assert.Equal(3, after.Received.Count);
        var all = Times(_function).Concat(Times(after)).ToList();
        Assert.Equal(6, all.Distinct().Count());
        var ordered = all.Order().Select(At).ToList();
        for (var i = 1; i < ordered.Count; i++) Assert.Equal(60, (ordered[i] - ordered[i - 1]).TotalSeconds);
    }

    [Fact]
    public async Task Sweeping_from_many_threads_fires_each_slot_once()
    {
        using var events = _engine.Events();
        await RuleAsync(events, "race", "rate(1 minute)");
        var clock = _engine.Engine.Services.Clock;
        clock.Set(TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(5));
        try { await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => _engine.Bridge().Sweep()))); }
        finally { clock.Set(TimeSpan.Zero); }
        Assert.Equal(4, _function.Received.Count);
        Assert.Equal(4, Times(_function).Distinct().Count());
    }

    [Fact]
    public async Task After_a_long_stop_only_the_recent_slots_are_fired()
    {
        using var events = _engine.Events();
        await RuleAsync(events, "gap", "rate(1 minute)");
        _engine.Advance(TimeSpan.FromHours(3));
        Assert.InRange(_function.Received.Count, 59, 62);
        var newest = Times(_function).Select(At).Max();
        Assert.True(newest > DateTimeOffset.UtcNow.AddHours(2).AddMinutes(58));
    }

    [Fact]
    public async Task A_cron_rule_fires_at_its_time_and_not_before()
    {
        using var events = _engine.Events();
        await RuleAsync(events, "daily", "cron(0 3 * * ? *)");
        var next = Schedule.Parse("cron(0 3 * * ? *)").Next(DateTimeOffset.UtcNow)!.Value;
        _engine.Advance(next - DateTimeOffset.UtcNow - TimeSpan.FromMinutes(1));
        Assert.Empty(_function.Received);
        _engine.Advance(next - DateTimeOffset.UtcNow + TimeSpan.FromMinutes(1));
        Assert.Single(_function.Received);
        Assert.Equal(next.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), (string)EventsKit.Body(_function.Received.Single().Payload)["time"]!);
    }

    [Fact]
    public async Task A_deleted_rule_stops_firing_and_a_changed_schedule_takes_effect()
    {
        using var events = _engine.Events();
        await RuleAsync(events, "gone", "rate(1 minute)");
        await RuleAsync(events, "slow", "rate(1 minute)");
        await events.PutRuleAsync(new PutRuleRequest { Name = "slow", ScheduleExpression = "rate(1 day)" });
        await events.DeleteRuleAsync(new DeleteRuleRequest { Name = "gone", Force = true });
        _engine.Advance(TimeSpan.FromMinutes(10));
        Assert.Empty(_function.Received);
        _engine.Advance(TimeSpan.FromDays(1) + TimeSpan.FromMinutes(1));
        Assert.All(_function.Received, d => Assert.EndsWith("/slow", d.SourceArn));
        Assert.Single(_function.Received);
    }
}
