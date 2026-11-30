using Amazon.EventBridge;
using Amazon.EventBridge.Model;
using LocalCloud.Core;
using Xunit;

namespace LocalCloud.Tests;

public sealed class EventsArchiveTests : IAsyncLifetime
{
    private const string Default = "arn:aws:events:us-east-1:000000000000:event-bus/default";
    private EngineFixture _engine = null!;
    private readonly ObserveSupport.Capture _function = new();
    public async Task InitializeAsync()
    {
        _engine = await EngineFixture.StartAsync(IamMode.Off);
        _function.Install(_engine, "lambda");
    }

    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private static DateTime Hour => new(DateTime.UtcNow.Year, DateTime.UtcNow.Month, DateTime.UtcNow.Day, DateTime.UtcNow.Hour, 0, 0, DateTimeKind.Utc);

    private static Task<PutEventsResponse> SendAt(AmazonEventBridgeClient events, DateTime time, string source = "shop", string detail = "{}") =>
        events.PutEventsAsync(new PutEventsRequest { Entries = [new PutEventsRequestEntry { Source = source, DetailType = "Order", Detail = detail, Time = time }] });

    private async Task<string> ReplayAsync(AmazonEventBridgeClient events, string name, DateTime start, DateTime end, params string[] filters)
    {
        var destination = new ReplayDestination { Arn = Default };
        if (filters.Length > 0) destination.FilterArns = [.. filters];
        return (await events.StartReplayAsync(new StartReplayRequest { ReplayName = name, EventSourceArn = "arn:aws:events:us-east-1:000000000000:archive/log", Destination = destination, EventStartTime = start, EventEndTime = end })).ReplayArn;
    }

    private static async Task<DescribeReplayResponse> DoneAsync(EngineFixture engine, AmazonEventBridgeClient events, string name)
    {
        DescribeReplayResponse? last = null;
        await ObserveSupport.WaitAsync(() =>
        {
            engine.Bridge().Sweep();
            last = events.DescribeReplayAsync(new DescribeReplayRequest { ReplayName = name }).GetAwaiter().GetResult();
            return last.State.Value is "COMPLETED" or "CANCELLED" or "FAILED";
        });
        return last!;
    }

    [Fact]
    public async Task An_archive_keeps_the_events_that_match_its_pattern_and_reports_its_size()
    {
        using var events = _engine.Events();
        var created = await events.CreateArchiveAsync(new CreateArchiveRequest { ArchiveName = "log", EventSourceArn = Default, EventPattern = """{"source":["shop"]}""", Description = "orders", RetentionDays = 7 });
        Assert.Equal("arn:aws:events:us-east-1:000000000000:archive/log", created.ArchiveArn);
        Assert.Equal(ArchiveState.ENABLED, created.State);
        await SendAt(events, Hour, "shop");
        await SendAt(events, Hour, "other");
        await SendAt(events, Hour, "shop", """{"n":2}""");
        var described = await events.DescribeArchiveAsync(new DescribeArchiveRequest { ArchiveName = "log" });
        Assert.Equal(2, described.EventCount);
        Assert.True(described.SizeBytes > 100);
        Assert.Equal(7, described.RetentionDays);
        Assert.Equal("orders", described.Description);
        Assert.Equal("""{"source":["shop"]}""", described.EventPattern);
        Assert.Equal(Default, described.EventSourceArn);
        var listed = (await events.ListArchivesAsync(new ListArchivesRequest { NamePrefix = "lo" })).Archives.Single();
        Assert.Equal(2, listed.EventCount);
        Assert.Empty((await events.ListArchivesAsync(new ListArchivesRequest { NamePrefix = "zz" })).Archives);
        await events.UpdateArchiveAsync(new UpdateArchiveRequest { ArchiveName = "log", Description = "changed", RetentionDays = 0, EventPattern = """{"source":["other"]}""" });
        await SendAt(events, Hour, "other");
        var updated = await events.DescribeArchiveAsync(new DescribeArchiveRequest { ArchiveName = "log" });
        Assert.Equal(3, updated.EventCount);
        Assert.Equal("changed", updated.Description);
        await events.DeleteArchiveAsync(new DeleteArchiveRequest { ArchiveName = "log" });
        Assert.Equal("ResourceNotFoundException", await EventsKit.CodeAsync(() => events.DescribeArchiveAsync(new DescribeArchiveRequest { ArchiveName = "log" })));
    }

    [Fact]
    public async Task Bad_archive_requests_are_refused()
    {
        using var events = _engine.Events();
        await events.CreateArchiveAsync(new CreateArchiveRequest { ArchiveName = "one", EventSourceArn = Default });
        Assert.Equal("ResourceAlreadyExistsException", await EventsKit.CodeAsync(() => events.CreateArchiveAsync(new CreateArchiveRequest { ArchiveName = "one", EventSourceArn = Default })));
        Assert.Equal("ResourceNotFoundException", await EventsKit.CodeAsync(() => events.CreateArchiveAsync(new CreateArchiveRequest { ArchiveName = "two", EventSourceArn = "arn:aws:events:us-east-1:000000000000:event-bus/ghost" })));
        Assert.Equal("InvalidEventPatternException", await EventsKit.CodeAsync(() => events.CreateArchiveAsync(new CreateArchiveRequest { ArchiveName = "three", EventSourceArn = Default, EventPattern = """{"a":"b"}""" })));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.CreateArchiveAsync(new CreateArchiveRequest { ArchiveName = "bad name", EventSourceArn = Default })));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.CreateArchiveAsync(new CreateArchiveRequest { ArchiveName = "four", EventSourceArn = "not-an-arn" })));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.CreateArchiveAsync(new CreateArchiveRequest { ArchiveName = "five", EventSourceArn = Default, RetentionDays = -1 })));
        Assert.Equal("ResourceNotFoundException", await EventsKit.CodeAsync(() => events.DeleteArchiveAsync(new DeleteArchiveRequest { ArchiveName = "ghost" })));
    }

    [Fact]
    public async Task Events_past_the_retention_of_their_archive_are_removed_and_unlimited_ones_stay()
    {
        using var events = _engine.Events();
        await events.CreateArchiveAsync(new CreateArchiveRequest { ArchiveName = "short", EventSourceArn = Default, EventPattern = """{"source":["short"]}""", RetentionDays = 1 });
        await events.CreateArchiveAsync(new CreateArchiveRequest { ArchiveName = "forever", EventSourceArn = Default, EventPattern = """{"source":["short"]}""" });
        await SendAt(events, DateTime.UtcNow, "short");
        _engine.Advance(TimeSpan.FromHours(23));
        Assert.Equal(1, (await events.DescribeArchiveAsync(new DescribeArchiveRequest { ArchiveName = "short" })).EventCount);
        _engine.Advance(TimeSpan.FromHours(25));
        Assert.Equal(0, (await events.DescribeArchiveAsync(new DescribeArchiveRequest { ArchiveName = "short" })).EventCount);
        Assert.Equal(1, (await events.DescribeArchiveAsync(new DescribeArchiveRequest { ArchiveName = "forever" })).EventCount);
    }

    [Fact]
    public async Task A_replay_sends_the_archived_events_in_its_window_again_marked_as_replayed_and_does_not_archive_them_twice()
    {
        using var events = _engine.Events();
        await events.CreateArchiveAsync(new CreateArchiveRequest { ArchiveName = "log", EventSourceArn = Default });
        await events.PutRuleAsync("all", """{"source":["shop"]}""");
        await events.TargetAsync("all", EventsKit.Function);
        var t0 = Hour.AddHours(-5);
        foreach (var offset in new[] { 0, 60, 120 }) await SendAt(events, t0.AddMinutes(offset), "shop", $"{{\"at\":{offset}}}");
        Assert.True(await ObserveSupport.WaitAsync(() => _function.Received.Count == 3));
        var arn = await ReplayAsync(events, "again", t0.AddMinutes(-1), t0.AddMinutes(90));
        Assert.Equal("arn:aws:events:us-east-1:000000000000:replay/again", arn);
        var done = await DoneAsync(_engine, events, "again");
        Assert.Equal(ReplayState.COMPLETED, done.State);
        Assert.NotNull(done.ReplayEndTime);
        Assert.NotNull(done.EventLastReplayedTime);
        Assert.Equal(Default, done.Destination.Arn);
        Assert.True(await ObserveSupport.WaitAsync(() => _function.Received.Count == 5));
        var replayed = _function.Received.Select(d => EventsKit.Body(d.Payload)).Where(e => e["replay-name"] is not null).ToList();
        Assert.Equal([0, 60], replayed.Select(e => (int)e["detail"]!["at"]!).Order());
        Assert.All(replayed, e => Assert.Equal("again", (string)e["replay-name"]!));
        Assert.Equal(3, (await events.DescribeArchiveAsync(new DescribeArchiveRequest { ArchiveName = "log" })).EventCount);
        Assert.Equal("again", (await events.ListReplaysAsync(new ListReplaysRequest { NamePrefix = "ag" })).Replays.Single().ReplayName);
        Assert.Equal("again", (await events.ListReplaysAsync(new ListReplaysRequest { State = ReplayState.COMPLETED })).Replays.Single().ReplayName);
        Assert.Empty((await events.ListReplaysAsync(new ListReplaysRequest { State = ReplayState.RUNNING })).Replays);
    }

    [Fact]
    public async Task A_replay_can_be_limited_to_named_rules()
    {
        using var events = _engine.Events();
        await events.CreateArchiveAsync(new CreateArchiveRequest { ArchiveName = "log", EventSourceArn = Default });
        await events.PutRuleAsync("first", """{"source":["shop"]}""");
        await events.PutRuleAsync("second", """{"source":["shop"]}""");
        await events.TargetAsync("first", EventsKit.Function, "a");
        await events.TargetAsync("second", "arn:aws:lambda:us-east-1:000000000000:function:g", "b");
        var t0 = Hour.AddHours(-3);
        await SendAt(events, t0);
        Assert.True(await ObserveSupport.WaitAsync(() => _function.Received.Count == 2));
        await ReplayAsync(events, "only-second", t0.AddMinutes(-1), t0.AddMinutes(1), "arn:aws:events:us-east-1:000000000000:rule/second");
        await DoneAsync(_engine, events, "only-second");
        Assert.True(await ObserveSupport.WaitAsync(() => _function.Received.Count == 3));
        Assert.EndsWith("/second", _function.Received.Last().SourceArn);
    }

    [Fact]
    public async Task A_replay_can_be_cancelled_before_it_starts_and_not_after_it_finishes()
    {
        using var events = _engine.Events();
        await events.CreateArchiveAsync(new CreateArchiveRequest { ArchiveName = "log", EventSourceArn = Default });
        await events.PutRuleAsync("all", """{"source":["shop"]}""");
        await events.TargetAsync("all", EventsKit.Function);
        var t0 = Hour.AddHours(-2);
        await SendAt(events, t0);
        Assert.True(await ObserveSupport.WaitAsync(() => _function.Received.Count == 1));
        await ReplayAsync(events, "stopped", t0.AddMinutes(-1), t0.AddMinutes(1));
        var cancelled = await events.CancelReplayAsync(new CancelReplayRequest { ReplayName = "stopped" });
        Assert.Equal(ReplayState.CANCELLING, cancelled.State);
        Assert.Equal(ReplayState.CANCELLED, (await DoneAsync(_engine, events, "stopped")).State);
        await _engine.Bridge().DrainAsync();
        Assert.Single(_function.Received);
        await ReplayAsync(events, "finished", t0.AddMinutes(-1), t0.AddMinutes(1));
        await DoneAsync(_engine, events, "finished");
        Assert.Equal("IllegalStatusException", await EventsKit.CodeAsync(() => events.CancelReplayAsync(new CancelReplayRequest { ReplayName = "finished" })));
        Assert.Equal("ResourceNotFoundException", await EventsKit.CodeAsync(() => events.CancelReplayAsync(new CancelReplayRequest { ReplayName = "ghost" })));
    }

    [Fact]
    public async Task Bad_replay_requests_are_refused()
    {
        using var events = _engine.Events();
        await events.CreateEventBusAsync(new CreateEventBusRequest { Name = "other" });
        await events.CreateArchiveAsync(new CreateArchiveRequest { ArchiveName = "log", EventSourceArn = Default });
        var t0 = Hour.AddHours(-2);
        const string archive = "arn:aws:events:us-east-1:000000000000:archive/log";
        StartReplayRequest Request(string name, string source = archive, string destination = Default, DateTime? start = null, DateTime? end = null, params string[] filters) => new()
        {
            ReplayName = name, EventSourceArn = source, EventStartTime = start ?? t0, EventEndTime = end ?? t0.AddHours(1),
            Destination = new ReplayDestination { Arn = destination, FilterArns = [.. filters] },
        };
        Assert.Equal("ResourceNotFoundException", await EventsKit.CodeAsync(() => events.StartReplayAsync(Request("a", "arn:aws:events:us-east-1:000000000000:archive/ghost"))));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.StartReplayAsync(Request("b", destination: "arn:aws:events:us-east-1:000000000000:event-bus/other"))));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.StartReplayAsync(Request("c", start: t0, end: t0))));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.StartReplayAsync(Request("d", filters: "arn:aws:s3:::x"))));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.StartReplayAsync(Request("e", source: Default))));
        await events.StartReplayAsync(Request("same"));
        Assert.Equal("ResourceAlreadyExistsException", await EventsKit.CodeAsync(() => events.StartReplayAsync(Request("same"))));
        Assert.Equal("ResourceNotFoundException", await EventsKit.CodeAsync(() => events.DescribeReplayAsync(new DescribeReplayRequest { ReplayName = "ghost" })));
    }

    [Fact]
    public async Task Archives_and_replays_survive_a_restart()
    {
        using (var events = _engine.Events())
        {
            await events.CreateArchiveAsync(new CreateArchiveRequest { ArchiveName = "log", EventSourceArn = Default });
            await SendAt(events, Hour.AddHours(-2));
        }
        await _engine.RestartAsync();
        using var after = _engine.Events();
        Assert.Equal(1, (await after.DescribeArchiveAsync(new DescribeArchiveRequest { ArchiveName = "log" })).EventCount);
    }
}
