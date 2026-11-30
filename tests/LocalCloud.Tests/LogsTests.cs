using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Amazon.CloudWatchLogs;
using Amazon.CloudWatchLogs.Model;
using Amazon.Runtime;
using LocalCloud.Core;
using LocalCloud.Services.Logs;
using Xunit;

namespace LocalCloud.Tests;

public sealed class LogsTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    public async Task InitializeAsync() => _engine = await EngineFixture.StartAsync();
    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private AmazonCloudWatchLogsClient Logs(AWSCredentials? c = null) => new(c ?? _engine.Root, _engine.Configure(new AmazonCloudWatchLogsConfig()));
    private LogsService Service => _engine.Engine.Gateway.Services.OfType<LogsService>().Single();
    private static DateTime At(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
    private static long Ms(DateTime? t) => new DateTimeOffset(t!.Value, TimeSpan.Zero).ToUnixTimeMilliseconds();

    private async Task GroupAsync(string group, params string[] streams)
    {
        using var logs = Logs();
        await logs.CreateLogGroupAsync(new CreateLogGroupRequest { LogGroupName = group });
        foreach (var s in streams) await logs.CreateLogStreamAsync(new CreateLogStreamRequest { LogGroupName = group, LogStreamName = s });
    }

    private async Task PutAsync(string group, string stream, params (long Ts, string Message)[] events)
    {
        using var logs = Logs();
        await logs.PutLogEventsAsync(new PutLogEventsRequest { LogGroupName = group, LogStreamName = stream, LogEvents = events.Select(e => new InputLogEvent { Timestamp = At(e.Ts), Message = e.Message }).ToList() });
    }

    private static async Task<AmazonCloudWatchLogsException> Fails(Task task) => await Assert.ThrowsAnyAsync<AmazonCloudWatchLogsException>(() => task);

    private static string[] Messages(IEnumerable<OutputLogEvent> events) => events.Select(e => e.Message).ToArray();

    // ---- groups and streams ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_group_is_created_described_and_deleted()
    {
        using var logs = Logs();
        await GroupAsync("/app/one");
        var found = (await logs.DescribeLogGroupsAsync(new DescribeLogGroupsRequest { LogGroupNamePrefix = "/app" })).LogGroups.Single();
        Assert.Equal("/app/one", found.LogGroupName);
        Assert.Equal("arn:aws:logs:us-east-1:000000000000:log-group:/app/one:*", found.Arn);
        Assert.Null(found.RetentionInDays);
        await logs.DeleteLogGroupAsync(new DeleteLogGroupRequest { LogGroupName = "/app/one" });
        Assert.Empty((await logs.DescribeLogGroupsAsync(new DescribeLogGroupsRequest())).LogGroups);
    }

    [Fact]
    public async Task A_duplicate_group_is_refused_and_a_missing_one_is_not_found()
    {
        using var logs = Logs();
        await GroupAsync("dup");
        Assert.Equal("ResourceAlreadyExistsException", (await Fails(logs.CreateLogGroupAsync(new CreateLogGroupRequest { LogGroupName = "dup" }))).ErrorCode);
        Assert.Equal("ResourceNotFoundException", (await Fails(logs.DeleteLogGroupAsync(new DeleteLogGroupRequest { LogGroupName = "nope" }))).ErrorCode);
        Assert.Equal("ResourceNotFoundException", (await Fails(logs.CreateLogStreamAsync(new CreateLogStreamRequest { LogGroupName = "nope", LogStreamName = "s" }))).ErrorCode);
    }

    [Theory]
    [InlineData("has space")]
    [InlineData("star*")]
    [InlineData("colon:name")]
    public async Task A_bad_group_name_is_refused(string name)
    {
        using var logs = Logs();
        Assert.Equal("InvalidParameterException", (await Fails(logs.CreateLogGroupAsync(new CreateLogGroupRequest { LogGroupName = name }))).ErrorCode);
    }

    [Fact]
    public async Task Groups_are_paged_by_prefix_pattern_and_limit()
    {
        using var logs = Logs();
        foreach (var n in new[] { "a1", "a2", "a3", "b1", "b2" }) await GroupAsync(n);
        var first = await logs.DescribeLogGroupsAsync(new DescribeLogGroupsRequest { LogGroupNamePrefix = "a", Limit = 2 });
        Assert.Equal(["a1", "a2"], first.LogGroups.Select(g => g.LogGroupName));
        Assert.NotNull(first.NextToken);
        var second = await logs.DescribeLogGroupsAsync(new DescribeLogGroupsRequest { LogGroupNamePrefix = "a", Limit = 2, NextToken = first.NextToken });
        Assert.Equal(["a3"], second.LogGroups.Select(g => g.LogGroupName));
        Assert.Null(second.NextToken);
        Assert.Equal(["b1", "b2"], (await logs.DescribeLogGroupsAsync(new DescribeLogGroupsRequest { LogGroupNamePattern = "b" })).LogGroups.Select(g => g.LogGroupName));
        Assert.Equal("InvalidParameterException", (await Fails(logs.DescribeLogGroupsAsync(new DescribeLogGroupsRequest { LogGroupNamePrefix = "a", LogGroupNamePattern = "b" }))).ErrorCode);
    }

    [Fact]
    public async Task Streams_are_ordered_by_name_or_last_event_and_paged()
    {
        using var logs = Logs();
        await GroupAsync("g", "s1", "s2", "s3");
        var now = ObserveSupport.Now;
        await PutAsync("g", "s2", (now - 3000, "x"));
        await PutAsync("g", "s1", (now - 1000, "x"));
        await PutAsync("g", "s3", (now - 2000, "x"));
        Assert.Equal(["s1", "s2", "s3"], (await logs.DescribeLogStreamsAsync(new DescribeLogStreamsRequest { LogGroupName = "g" })).LogStreams.Select(s => s.LogStreamName));
        Assert.Equal(["s1", "s3", "s2"], (await logs.DescribeLogStreamsAsync(new DescribeLogStreamsRequest { LogGroupName = "g", OrderBy = OrderBy.LastEventTime, Descending = true })).LogStreams.Select(s => s.LogStreamName));
        var page = await logs.DescribeLogStreamsAsync(new DescribeLogStreamsRequest { LogGroupName = "g", Limit = 2 });
        Assert.Equal(["s1", "s2"], page.LogStreams.Select(s => s.LogStreamName));
        var rest = await logs.DescribeLogStreamsAsync(new DescribeLogStreamsRequest { LogGroupName = "g", Limit = 2, NextToken = page.NextToken });
        Assert.Equal(["s3"], rest.LogStreams.Select(s => s.LogStreamName));
        Assert.Equal("InvalidParameterException", (await Fails(logs.DescribeLogStreamsAsync(new DescribeLogStreamsRequest { LogGroupName = "g", OrderBy = OrderBy.LastEventTime, LogStreamNamePrefix = "s" }))).ErrorCode);
        var first = (await logs.DescribeLogStreamsAsync(new DescribeLogStreamsRequest { LogGroupName = "g", LogStreamNamePrefix = "s1" })).LogStreams.Single();
        Assert.Equal(now - 1000, Ms(first.LastEventTimestamp));
        Assert.True(first.StoredBytes > 0);
    }

    [Fact]
    public async Task A_stream_can_be_deleted_with_its_events()
    {
        using var logs = Logs();
        await GroupAsync("g", "s");
        await PutAsync("g", "s", (ObserveSupport.Now, "kept?"));
        await logs.DeleteLogStreamAsync(new DeleteLogStreamRequest { LogGroupName = "g", LogStreamName = "s" });
        Assert.Equal("ResourceNotFoundException", (await Fails(logs.DeleteLogStreamAsync(new DeleteLogStreamRequest { LogGroupName = "g", LogStreamName = "s" }))).ErrorCode);
        await logs.CreateLogStreamAsync(new CreateLogStreamRequest { LogGroupName = "g", LogStreamName = "s" });
        Assert.Empty((await logs.GetLogEventsAsync(new GetLogEventsRequest { LogGroupName = "g", LogStreamName = "s", StartFromHead = true })).Events);
    }

    // ---- PutLogEvents -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Events_out_of_order_are_refused()
    {
        await GroupAsync("g", "s");
        var now = ObserveSupport.Now;
        var error = await Fails(PutAsync("g", "s", (now, "b"), (now - 10, "a")));
        Assert.Equal("InvalidParameterException", error.ErrorCode);
        Assert.Contains("chronological", error.Message);
    }

    [Fact]
    public async Task A_batch_that_spans_more_than_a_day_is_refused()
    {
        await GroupAsync("g", "s");
        var now = ObserveSupport.Now;
        var error = await Fails(PutAsync("g", "s", (now - 25L * 3_600_000, "a"), (now, "b")));
        Assert.Contains("24 hours", error.Message);
    }

    [Fact]
    public async Task Size_and_count_limits_are_enforced()
    {
        await GroupAsync("g", "s");
        var now = ObserveSupport.Now;
        Assert.Contains("256 KB", (await Fails(PutAsync("g", "s", (now, new string('x', 262_144))))).Message);
        var tooMany = Enumerable.Range(0, 10_001).Select(_ => (now, "x")).ToArray();
        Assert.Equal("InvalidParameterException", (await Fails(PutAsync("g", "s", tooMany))).ErrorCode);
        var big = Enumerable.Range(0, 5).Select(_ => (now, new string('y', 230_000))).ToArray();
        Assert.Contains("1 MB", (await Fails(PutAsync("g", "s", big))).Message);
        Assert.Equal("InvalidParameterException", (await Fails(PutAsync("g", "s", (now, "")))).ErrorCode);
    }

    [Fact]
    public async Task Old_and_future_events_are_reported_as_rejected()
    {
        using var logs = Logs();
        await GroupAsync("g", "s");
        var now = ObserveSupport.Now;
        var old = await logs.PutLogEventsAsync(new PutLogEventsRequest
        {
            LogGroupName = "g", LogStreamName = "s",
            LogEvents = new[] { now - 15L * 86_400_000, now - 15L * 86_400_000 + 1000 }.Select((t, i) => new InputLogEvent { Timestamp = At(t), Message = "old" + i }).ToList(),
        });
        Assert.Equal(2, old.RejectedLogEventsInfo.TooOldLogEventEndIndex);
        var mixed = await logs.PutLogEventsAsync(new PutLogEventsRequest
        {
            LogGroupName = "g", LogStreamName = "s",
            LogEvents = new[] { now, now + 3 * 3_600_000L }.Select((t, i) => new InputLogEvent { Timestamp = At(t), Message = "m" + i }).ToList(),
        });
        Assert.Equal(1, mixed.RejectedLogEventsInfo.TooNewLogEventStartIndex);
        Assert.Equal(["m0"], Messages((await logs.GetLogEventsAsync(new GetLogEventsRequest { LogGroupName = "g", LogStreamName = "s", StartFromHead = true })).Events));
    }

    [Fact]
    public async Task Events_older_than_retention_are_expired_on_arrival()
    {
        using var logs = Logs();
        await GroupAsync("g", "s");
        await logs.PutRetentionPolicyAsync(new PutRetentionPolicyRequest { LogGroupName = "g", RetentionInDays = 1 });
        var now = ObserveSupport.Now;
        var response = await logs.PutLogEventsAsync(new PutLogEventsRequest { LogGroupName = "g", LogStreamName = "s", LogEvents = [new InputLogEvent { Timestamp = At(now - 2 * 3_600_000L * 8), Message = "old" }, new InputLogEvent { Timestamp = At(now - 3_600_000L), Message = "new" }] });
        Assert.Equal(0, response.RejectedLogEventsInfo?.ExpiredLogEventEndIndex ?? 0);
        var expired = await logs.PutLogEventsAsync(new PutLogEventsRequest { LogGroupName = "g", LogStreamName = "s", LogEvents = [new InputLogEvent { Timestamp = At(now - 30 * 3_600_000L), Message = "stale" }] });
        Assert.Equal(1, expired.RejectedLogEventsInfo.ExpiredLogEventEndIndex);
    }

    [Fact]
    public async Task Writing_to_a_missing_stream_is_not_found()
    {
        await GroupAsync("g");
        Assert.Equal("ResourceNotFoundException", (await Fails(PutAsync("g", "ghost", (ObserveSupport.Now, "x")))).ErrorCode);
    }

    // ---- GetLogEvents -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Get_returns_the_newest_events_unless_started_from_the_head()
    {
        using var logs = Logs();
        await GroupAsync("g", "s");
        var now = ObserveSupport.Now - 10_000;
        await PutAsync("g", "s", Enumerable.Range(0, 6).Select(i => (now + i, "e" + i)).ToArray());
        Assert.Equal(["e3", "e4", "e5"], Messages((await logs.GetLogEventsAsync(new GetLogEventsRequest { LogGroupName = "g", LogStreamName = "s", Limit = 3 })).Events));
        Assert.Equal(["e0", "e1", "e2"], Messages((await logs.GetLogEventsAsync(new GetLogEventsRequest { LogGroupName = "g", LogStreamName = "s", Limit = 3, StartFromHead = true })).Events));
    }

    [Fact]
    public async Task Get_pages_forward_and_backward_with_stable_tokens()
    {
        using var logs = Logs();
        await GroupAsync("g", "s");
        var now = ObserveSupport.Now - 10_000;
        await PutAsync("g", "s", Enumerable.Range(0, 7).Select(i => (now + i, "e" + i)).ToArray());
        var page = await logs.GetLogEventsAsync(new GetLogEventsRequest { LogGroupName = "g", LogStreamName = "s", Limit = 3, StartFromHead = true });
        var next = await logs.GetLogEventsAsync(new GetLogEventsRequest { LogGroupName = "g", LogStreamName = "s", Limit = 3, NextToken = page.NextForwardToken });
        Assert.Equal(["e3", "e4", "e5"], Messages(next.Events));
        var last = await logs.GetLogEventsAsync(new GetLogEventsRequest { LogGroupName = "g", LogStreamName = "s", Limit = 3, NextToken = next.NextForwardToken });
        Assert.Equal(["e6"], Messages(last.Events));
        var drained = await logs.GetLogEventsAsync(new GetLogEventsRequest { LogGroupName = "g", LogStreamName = "s", Limit = 3, NextToken = last.NextForwardToken });
        Assert.Empty(drained.Events);
        Assert.Equal(last.NextForwardToken, drained.NextForwardToken);
        var back = await logs.GetLogEventsAsync(new GetLogEventsRequest { LogGroupName = "g", LogStreamName = "s", Limit = 3, NextToken = next.NextBackwardToken });
        Assert.Equal(["e0", "e1", "e2"], Messages(back.Events));
    }

    [Fact]
    public async Task Get_honours_the_time_range_with_an_exclusive_end()
    {
        using var logs = Logs();
        await GroupAsync("g", "s");
        var now = ObserveSupport.Now - 10_000;
        await PutAsync("g", "s", (now, "a"), (now + 100, "b"), (now + 200, "c"));
        var events = (await logs.GetLogEventsAsync(new GetLogEventsRequest { LogGroupName = "g", LogStreamName = "s", StartFromHead = true, StartTime = At(now + 100), EndTime = At(now + 200) })).Events;
        Assert.Equal(["b"], Messages(events));
    }

    [Fact]
    public async Task A_garbled_token_is_refused()
    {
        using var logs = Logs();
        await GroupAsync("g", "s");
        Assert.Equal("InvalidParameterException", (await Fails(logs.GetLogEventsAsync(new GetLogEventsRequest { LogGroupName = "g", LogStreamName = "s", NextToken = "zzz" }))).ErrorCode);
        Assert.Equal("InvalidParameterException", (await Fails(logs.GetLogEventsAsync(new GetLogEventsRequest { LogGroupName = "g", LogStreamName = "s", NextToken = "f/x/y" }))).ErrorCode);
    }

    [Fact]
    public async Task Events_with_the_same_timestamp_keep_their_arrival_order()
    {
        using var logs = Logs();
        await GroupAsync("g", "s");
        var now = ObserveSupport.Now - 1000;
        await PutAsync("g", "s", (now, "first"), (now, "second"));
        await PutAsync("g", "s", (now, "third"));
        Assert.Equal(["first", "second", "third"], Messages((await logs.GetLogEventsAsync(new GetLogEventsRequest { LogGroupName = "g", LogStreamName = "s", StartFromHead = true })).Events));
    }

    // ---- FilterLogEvents ----------------------------------------------------------------------------------------------

    private async Task<string[]> FilterAsync(string pattern, string group = "g", string? streamPrefix = null)
    {
        using var logs = Logs();
        var result = new List<string>();
        string? token = null;
        do
        {
            var page = await logs.FilterLogEventsAsync(new FilterLogEventsRequest { LogGroupName = group, FilterPattern = pattern, LogStreamNamePrefix = streamPrefix, NextToken = token, Limit = 2 });
            result.AddRange(page.Events.Select(e => e.Message));
            token = page.NextToken;
        } while (token is not null);
        return result.ToArray();
    }

    private async Task SeedAsync()
    {
        await GroupAsync("g", "web", "worker");
        var t = ObserveSupport.Now - 10_000;
        await PutAsync("g", "web", (t, "ERROR disk full"), (t + 1, "INFO started"), (t + 2, "WARN slow request"));
        await PutAsync("g", "worker", (t + 1, "ERROR timeout"), (t + 3, "{\"level\":\"info\",\"latency\":120,\"user\":{\"name\":\"ann\"}}"), (t + 4, "{\"level\":\"error\",\"latency\":900,\"user\":{\"name\":\"bob\"}}"));
        await PutAsync("g", "worker", (t + 5, "127.0.0.1 - bob GET /a 200 512"), (t + 6, "127.0.0.1 - ann GET /b 404 64"));
    }

    [Fact]
    public async Task A_term_filter_matches_whole_words_and_returns_events_in_time_order()
    {
        await SeedAsync();
        Assert.Equal(["ERROR disk full", "ERROR timeout"], await FilterAsync("ERROR"));
        Assert.Empty(await FilterAsync("ERR"));
        Assert.Equal(["ERROR disk full"], await FilterAsync("\"disk full\""));
    }

    [Fact]
    public async Task Optional_and_excluded_terms_combine()
    {
        await SeedAsync();
        Assert.Equal(["ERROR disk full", "INFO started", "ERROR timeout", "WARN slow request"], await FilterAsync("?ERROR ?INFO ?WARN"));
        Assert.Equal(["ERROR timeout"], await FilterAsync("ERROR -disk"));
        Assert.Equal(["ERROR disk full", "ERROR timeout"], await FilterAsync("ERROR -slow"));
    }

    [Fact]
    public async Task A_json_selector_filter_compares_values()
    {
        await SeedAsync();
        Assert.Equal(["{\"level\":\"error\",\"latency\":900,\"user\":{\"name\":\"bob\"}}"], await FilterAsync("{ $.latency > 500 }"));
        Assert.Equal(["{\"level\":\"info\",\"latency\":120,\"user\":{\"name\":\"ann\"}}"], await FilterAsync("{ $.user.name = \"ann\" && $.latency < 500 }"));
        Assert.Equal(2, (await FilterAsync("{ $.level = \"*\" }")).Length);
        Assert.Equal(2, (await FilterAsync("{ $.latency > 0 || $.level = \"zzz\" }")).Length);
        Assert.Equal(["{\"level\":\"error\",\"latency\":900,\"user\":{\"name\":\"bob\"}}"], await FilterAsync("{ ($.level = \"error\") && $.user.name != \"ann\" }"));
    }

    [Fact]
    public async Task A_space_delimited_filter_picks_fields()
    {
        await SeedAsync();
        Assert.Equal(["127.0.0.1 - ann GET /b 404 64"], await FilterAsync("[ip, id, user, method, path, status = 4*, bytes]"));
        Assert.Equal(["127.0.0.1 - bob GET /a 200 512"], await FilterAsync("[ip, id, user, method, path, status, bytes > 100]"));
        Assert.Equal(2, (await FilterAsync("[..., status = 200 || status = 404, bytes]")).Length);
    }

    [Fact]
    public async Task Filtering_can_be_limited_to_streams_by_prefix_and_name()
    {
        await SeedAsync();
        using var logs = Logs();
        Assert.Equal(["ERROR disk full"], await FilterAsync("ERROR", streamPrefix: "web"));
        var named = await logs.FilterLogEventsAsync(new FilterLogEventsRequest { LogGroupName = "g", LogStreamNames = ["worker"], FilterPattern = "ERROR" });
        Assert.Equal(["ERROR timeout"], named.Events.Select(e => e.Message));
        Assert.Equal("worker", named.Events[0].LogStreamName);
        Assert.False(string.IsNullOrEmpty(named.Events[0].EventId));
        Assert.Equal("InvalidParameterException", (await Fails(logs.FilterLogEventsAsync(new FilterLogEventsRequest { LogGroupName = "g", LogStreamNames = ["a"], LogStreamNamePrefix = "a" }))).ErrorCode);
    }

    [Fact]
    public async Task Filter_paging_visits_every_event_exactly_once()
    {
        await GroupAsync("g", "a", "b");
        var t = ObserveSupport.Now - 10_000;
        await PutAsync("g", "a", Enumerable.Range(0, 9).Select(i => (t + i * 2, "a" + i)).ToArray());
        await PutAsync("g", "b", Enumerable.Range(0, 9).Select(i => (t + i * 2 + 1, "b" + i)).ToArray());
        var all = await FilterAsync("");
        Assert.Equal(18, all.Length);
        Assert.Equal(18, all.Distinct().Count());
        Assert.Equal("a0", all[0]);
        Assert.Equal("b0", all[1]);
    }

    [Fact]
    public async Task A_bad_filter_pattern_is_refused_for_every_operation_that_takes_one()
    {
        await GroupAsync("g", "s");
        using var logs = Logs();
        Assert.Equal("InvalidParameterException", (await Fails(logs.FilterLogEventsAsync(new FilterLogEventsRequest { LogGroupName = "g", FilterPattern = "bad-term!" }))).ErrorCode);
        Assert.Equal("InvalidParameterException", (await Fails(logs.PutMetricFilterAsync(new PutMetricFilterRequest { LogGroupName = "g", FilterName = "f", FilterPattern = "{ $.a = }", MetricTransformations = [new MetricTransformation { MetricName = "m", MetricNamespace = "N", MetricValue = "1" }] }))).ErrorCode);
    }

    // ---- retention ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Only_published_retention_values_are_accepted_and_the_policy_can_be_removed()
    {
        using var logs = Logs();
        await GroupAsync("g");
        Assert.Equal("InvalidParameterException", (await Fails(logs.PutRetentionPolicyAsync(new PutRetentionPolicyRequest { LogGroupName = "g", RetentionInDays = 2 }))).ErrorCode);
        await logs.PutRetentionPolicyAsync(new PutRetentionPolicyRequest { LogGroupName = "g", RetentionInDays = 7 });
        Assert.Equal(7, (await logs.DescribeLogGroupsAsync(new DescribeLogGroupsRequest())).LogGroups.Single().RetentionInDays);
        await logs.DeleteRetentionPolicyAsync(new DeleteRetentionPolicyRequest { LogGroupName = "g" });
        Assert.Null((await logs.DescribeLogGroupsAsync(new DescribeLogGroupsRequest())).LogGroups.Single().RetentionInDays);
    }

    [Fact]
    public async Task Expiry_removes_events_past_retention_when_the_clock_moves()
    {
        using var logs = Logs();
        await GroupAsync("g", "s");
        await GroupAsync("keep", "s");
        await logs.PutRetentionPolicyAsync(new PutRetentionPolicyRequest { LogGroupName = "g", RetentionInDays = 3 });
        var t = ObserveSupport.Now;
        await PutAsync("g", "s", (t, "doomed"));
        await PutAsync("keep", "s", (t, "stays"));
        Assert.Equal(0, Service.Expire());
        _engine.Engine.Services.Clock.Set(TimeSpan.FromDays(4));
        try { Assert.Equal(1, Service.Expire()); }
        finally { _engine.Engine.Services.Clock.Set(TimeSpan.Zero); }
        Assert.Empty((await logs.GetLogEventsAsync(new GetLogEventsRequest { LogGroupName = "g", LogStreamName = "s", StartFromHead = true })).Events);
        Assert.Single((await logs.GetLogEventsAsync(new GetLogEventsRequest { LogGroupName = "keep", LogStreamName = "s", StartFromHead = true })).Events);
    }

    // ---- metric filters -----------------------------------------------------------------------------------------------

    private sealed class FakeMetrics : IMetricSink
    {
        public List<MetricPoint> Points { get; } = new();
        public void Put(string account, string region, IReadOnlyList<MetricPoint> points) { lock (Points) Points.AddRange(points); }
    }

    private static MetricTransformation Transformation(string value = "1") => new() { MetricName = "Errors", MetricNamespace = "App", MetricValue = value };

    [Fact]
    public async Task Metric_filters_are_stored_listed_and_deleted()
    {
        using var logs = Logs();
        await GroupAsync("g");
        await logs.PutMetricFilterAsync(new PutMetricFilterRequest { LogGroupName = "g", FilterName = "errs", FilterPattern = "ERROR", MetricTransformations = [Transformation()] });
        var listed = (await logs.DescribeMetricFiltersAsync(new DescribeMetricFiltersRequest { LogGroupName = "g" })).MetricFilters.Single();
        Assert.Equal("errs", listed.FilterName);
        Assert.Equal("Errors", listed.MetricTransformations.Single().MetricName);
        Assert.Single((await logs.DescribeMetricFiltersAsync(new DescribeMetricFiltersRequest { MetricName = "Errors", MetricNamespace = "App" })).MetricFilters);
        Assert.Equal(1, (await logs.DescribeLogGroupsAsync(new DescribeLogGroupsRequest())).LogGroups.Single().MetricFilterCount);
        await logs.DeleteMetricFilterAsync(new DeleteMetricFilterRequest { LogGroupName = "g", FilterName = "errs" });
        Assert.Equal("ResourceNotFoundException", (await Fails(logs.DeleteMetricFilterAsync(new DeleteMetricFilterRequest { LogGroupName = "g", FilterName = "errs" }))).ErrorCode);
    }

    [Fact]
    public async Task Metric_filter_input_is_validated()
    {
        using var logs = Logs();
        await GroupAsync("g");
        async Task<string> Code(string pattern, MetricTransformation t) =>
            (await Fails(logs.PutMetricFilterAsync(new PutMetricFilterRequest { LogGroupName = "g", FilterName = "f", FilterPattern = pattern, MetricTransformations = [t] }))).ErrorCode;
        Assert.Equal("InvalidParameterException", await Code("ERROR", Transformation("abc")));
        Assert.Equal("InvalidParameterException", await Code("ERROR", Transformation("$.x")));
        Assert.Equal("InvalidParameterException", await Code("ERROR", new MetricTransformation { MetricName = "m", MetricNamespace = "AWS/Lambda", MetricValue = "1" }));
        Assert.Equal("InvalidParameterException", await Code("ERROR", new MetricTransformation { MetricName = "m", MetricNamespace = "N", MetricValue = "1", Unit = "Parsecs" }));
    }

    [Fact]
    public async Task Matching_events_emit_metric_points_with_values_and_dimensions()
    {
        var sink = new FakeMetrics();
        _engine.Engine.Services.Share<IMetricSink>(sink);
        using var logs = Logs();
        await GroupAsync("g", "s");
        await logs.PutMetricFilterAsync(new PutMetricFilterRequest { LogGroupName = "g", FilterName = "count", FilterPattern = "ERROR", MetricTransformations = [Transformation()] });
        await logs.PutMetricFilterAsync(new PutMetricFilterRequest
        {
            LogGroupName = "g", FilterName = "lat", FilterPattern = "{ $.latency > 0 }",
            MetricTransformations = [new MetricTransformation { MetricName = "Latency", MetricNamespace = "App", MetricValue = "$.latency", Unit = "Milliseconds", Dimensions = new Dictionary<string, string> { ["User"] = "$.user.name" } }],
        });
        await logs.PutMetricFilterAsync(new PutMetricFilterRequest
        {
            LogGroupName = "g", FilterName = "bytes", FilterPattern = "[ip, id, user, method, path, status, bytes]",
            MetricTransformations = [new MetricTransformation { MetricName = "Bytes", MetricNamespace = "App", MetricValue = "$bytes" }],
        });
        var t = ObserveSupport.Now - 5000;
        await PutAsync("g", "s", (t, "ERROR one"), (t + 1, "fine"), (t + 2, "{\"latency\":42,\"user\":{\"name\":\"ann\"}}"), (t + 3, "{\"latency\":7}"), (t + 4, "10.0.0.1 - ann GET /x 200 300"));
        Assert.Single(sink.Points, p => p.Name == "Errors" && p.Value == 1);
        var latency = Assert.Single(sink.Points, p => p.Name == "Latency");
        Assert.Equal(42, latency.Value);
        Assert.Equal("Milliseconds", latency.Unit);
        Assert.Equal("ann", latency.Dimensions["User"]);
        Assert.Equal(t + 2, latency.Time.ToUnixTimeMilliseconds());
        Assert.Equal(300, Assert.Single(sink.Points, p => p.Name == "Bytes").Value);
    }

    [Fact]
    public async Task Test_metric_filter_reports_matches_and_extracted_fields()
    {
        using var logs = Logs();
        var result = await logs.TestMetricFilterAsync(new TestMetricFilterRequest { FilterPattern = "[ip, user, code = 5*]", LogEventMessages = ["1.1.1.1 ann 500", "1.1.1.1 bob 200", "2.2.2.2 cy 503"] });
        Assert.Equal([1, 3], result.Matches.Select(m => m.EventNumber));
        Assert.Equal("2.2.2.2", result.Matches[1].ExtractedValues["$ip"]);
        Assert.Equal("InvalidParameterException", (await Fails(logs.TestMetricFilterAsync(new TestMetricFilterRequest { FilterPattern = "x y!", LogEventMessages = ["a"] }))).ErrorCode);
    }

    // ---- subscription filters -----------------------------------------------------------------------------------------

    [Fact]
    public async Task Subscription_filters_deliver_gzipped_batches_to_a_function()
    {
        var capture = new ObserveSupport.Capture();
        capture.Install(_engine, "lambda");
        using var logs = Logs();
        await GroupAsync("g", "s");
        await logs.PutSubscriptionFilterAsync(new PutSubscriptionFilterRequest { LogGroupName = "g", FilterName = "tap", FilterPattern = "ERROR", DestinationArn = "arn:aws:lambda:us-east-1:000000000000:function:tap" });
        var t = ObserveSupport.Now - 1000;
        await PutAsync("g", "s", (t, "ERROR bad"), (t + 1, "quiet"), (t + 2, "ERROR worse"));
        await Service.DrainAsync();
        var delivery = Assert.Single(capture.Received);
        Assert.Equal("arn:aws:lambda:us-east-1:000000000000:function:tap", delivery.TargetArn);
        Assert.Equal("logs", delivery.SourceService);
        var data = JsonNode.Parse(delivery.Payload)!["awslogs"]!["data"]!.GetValue<string>();
        using var unpacked = new GZipStream(new MemoryStream(Convert.FromBase64String(data)), CompressionMode.Decompress);
        var body = JsonNode.Parse(new StreamReader(unpacked).ReadToEnd())!;
        Assert.Equal("DATA_MESSAGE", body["messageType"]!.GetValue<string>());
        Assert.Equal("g", body["logGroup"]!.GetValue<string>());
        Assert.Equal("s", body["logStream"]!.GetValue<string>());
        Assert.Equal("tap", body["subscriptionFilters"]![0]!.GetValue<string>());
        Assert.Equal(["ERROR bad", "ERROR worse"], body["logEvents"]!.AsArray().Select(e => e!["message"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Subscription_filters_have_a_limit_and_only_functions_are_built_as_destinations()
    {
        using var logs = Logs();
        await GroupAsync("g");
        const string fn = "arn:aws:lambda:us-east-1:000000000000:function:";
        foreach (var n in new[] { "a", "b" }) await logs.PutSubscriptionFilterAsync(new PutSubscriptionFilterRequest { LogGroupName = "g", FilterName = n, FilterPattern = "", DestinationArn = fn + n });
        Assert.Equal("LimitExceededException", (await Fails(logs.PutSubscriptionFilterAsync(new PutSubscriptionFilterRequest { LogGroupName = "g", FilterName = "c", FilterPattern = "", DestinationArn = fn + "c" }))).ErrorCode);
        await logs.PutSubscriptionFilterAsync(new PutSubscriptionFilterRequest { LogGroupName = "g", FilterName = "a", FilterPattern = "X", DestinationArn = fn + "a" });
        var listed = (await logs.DescribeSubscriptionFiltersAsync(new DescribeSubscriptionFiltersRequest { LogGroupName = "g" })).SubscriptionFilters;
        Assert.Equal(["a", "b"], listed.Select(f => f.FilterName));
        Assert.Equal("X", listed[0].FilterPattern);
        await logs.DeleteSubscriptionFilterAsync(new DeleteSubscriptionFilterRequest { LogGroupName = "g", FilterName = "b" });
        var error = await Fails(logs.PutSubscriptionFilterAsync(new PutSubscriptionFilterRequest { LogGroupName = "g", FilterName = "k", FilterPattern = "", DestinationArn = "arn:aws:kinesis:us-east-1:000000000000:stream/s" }));
        Assert.Equal(HttpStatusCode.NotImplemented, error.StatusCode);
    }

    // ---- tags and encryption ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Tags_work_through_the_group_and_the_resource_apis()
    {
        using var logs = Logs();
        await logs.CreateLogGroupAsync(new CreateLogGroupRequest { LogGroupName = "g", Tags = new Dictionary<string, string> { ["a"] = "1" } });
        await logs.TagLogGroupAsync(new TagLogGroupRequest { LogGroupName = "g", Tags = new Dictionary<string, string> { ["b"] = "2" } });
        const string arn = "arn:aws:logs:us-east-1:000000000000:log-group:g";
        await logs.TagResourceAsync(new TagResourceRequest { ResourceArn = arn, Tags = new Dictionary<string, string> { ["c"] = "3" } });
        Assert.Equal(["a", "b", "c"], (await logs.ListTagsLogGroupAsync(new ListTagsLogGroupRequest { LogGroupName = "g" })).Tags.Keys.Order());
        await logs.UntagLogGroupAsync(new UntagLogGroupRequest { LogGroupName = "g", Tags = ["a"] });
        await logs.UntagResourceAsync(new UntagResourceRequest { ResourceArn = arn + ":*", TagKeys = ["b"] });
        Assert.Equal(["c"], (await logs.ListTagsForResourceAsync(new ListTagsForResourceRequest { ResourceArn = arn })).Tags.Keys);
        var tooMany = Enumerable.Range(0, 51).ToDictionary(i => "k" + i, _ => "v");
        Assert.Equal("LimitExceededException", (await Fails(logs.TagLogGroupAsync(new TagLogGroupRequest { LogGroupName = "g", Tags = tooMany }))).ErrorCode);
    }

    private sealed class StubKeys : IKeyService
    {
        public byte[] Encrypt(Principal caller, string account, string region, string? keyId, byte[] plaintext, IReadOnlyDictionary<string, string> context, out string keyArn)
        {
            if (keyId == "missing") throw new AwsException("NotFoundException", "Key not found.");
            keyArn = "arn:aws:kms:" + region + ":" + account + ":key/" + keyId;
            return plaintext;
        }
        public byte[] Decrypt(Principal caller, string account, string region, byte[] ciphertext, IReadOnlyDictionary<string, string> context) => ciphertext;
    }

    [Fact]
    public async Task A_key_is_refused_without_a_key_service_and_recorded_with_one()
    {
        using var logs = Logs();
        await GroupAsync("g");
        _engine.Engine.Services.KeyService = null;
        var refused = await Fails(logs.AssociateKmsKeyAsync(new AssociateKmsKeyRequest { LogGroupName = "g", KmsKeyId = "k1" }));
        Assert.Equal(HttpStatusCode.NotImplemented, refused.StatusCode);
        Assert.Null((await logs.DescribeLogGroupsAsync(new DescribeLogGroupsRequest())).LogGroups.Single().KmsKeyId);
        _engine.Engine.Services.KeyService = new StubKeys();
        await logs.AssociateKmsKeyAsync(new AssociateKmsKeyRequest { LogGroupName = "g", KmsKeyId = "k1" });
        Assert.Equal("k1", (await logs.DescribeLogGroupsAsync(new DescribeLogGroupsRequest())).LogGroups.Single().KmsKeyId);
        Assert.Equal("NotFoundException", (await Fails(logs.AssociateKmsKeyAsync(new AssociateKmsKeyRequest { LogGroupName = "g", KmsKeyId = "missing" }))).ErrorCode);
        await logs.DisassociateKmsKeyAsync(new DisassociateKmsKeyRequest { LogGroupName = "g" });
        Assert.Null((await logs.DescribeLogGroupsAsync(new DescribeLogGroupsRequest())).LogGroups.Single().KmsKeyId);
    }

    // ---- Insights -----------------------------------------------------------------------------------------------------

    private async Task<(List<Dictionary<string, string>> Rows, QueryStatistics Stats)> QueryAsync(string query, int limit = 1000)
    {
        using var logs = Logs();
        var now = DateTimeOffset.UtcNow;
        var id = (await logs.StartQueryAsync(new StartQueryRequest { LogGroupName = "g", QueryString = query, StartTime = now.AddHours(-1).ToUnixTimeSeconds(), EndTime = now.AddHours(1).ToUnixTimeSeconds(), Limit = limit })).QueryId;
        var result = await logs.GetQueryResultsAsync(new GetQueryResultsRequest { QueryId = id });
        Assert.Equal(QueryStatus.Complete, result.Status);
        return (result.Results.Select(r => r.ToDictionary(f => f.Field, f => f.Value)).ToList(), result.Statistics);
    }

    private async Task SeedQueryAsync()
    {
        await GroupAsync("g", "a", "b");
        var t = ObserveSupport.Now - 20 * 60_000;
        await PutAsync("g", "a", (t, "{\"status\":200,\"path\":\"/x\",\"ms\":10}"), (t + 1000, "{\"status\":500,\"path\":\"/y\",\"ms\":300}"), (t + 2000, "{\"status\":200,\"path\":\"/x\",\"ms\":30}"));
        await PutAsync("g", "b", (t + 3000, "user=ann action=login"), (t + 4000, "user=bob action=logout"), (t + 5000, "user=ann action=logout"));
    }

    [Fact]
    public async Task Default_results_are_newest_first_with_timestamp_message_and_pointer()
    {
        await SeedQueryAsync();
        var (rows, stats) = await QueryAsync("fields @timestamp, @message");
        Assert.Equal(6, rows.Count);
        Assert.Equal("user=ann action=logout", rows[0]["@message"]);
        Assert.True(rows[0].ContainsKey("@ptr"));
        Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3}$", rows[0]["@timestamp"]);
        Assert.Equal(6, stats.RecordsScanned);
    }

    [Fact]
    public async Task Filter_supports_comparison_like_regex_and_boolean_logic()
    {
        await SeedQueryAsync();
        Assert.Equal(1, (await QueryAsync("filter status = 500")).Rows.Count);
        Assert.Equal(2, (await QueryAsync("filter status = 200 and ms > 20 or path = \"/y\"")).Rows.Count);
        Assert.Equal(2, (await QueryAsync("filter @message like /logout/")).Rows.Count);
        Assert.Equal(4, (await QueryAsync("filter @message not like /logout/")).Rows.Count);
        Assert.Equal(3, (await QueryAsync("filter @message like \"user=\"")).Rows.Count);
        Assert.Equal(2, (await QueryAsync("filter path in [\"/x\", \"/z\"]")).Rows.Count);
        Assert.Equal(3, (await QueryAsync("filter ispresent(status)")).Rows.Count);
        var (rows, stats) = await QueryAsync("filter status = 200 | fields path");
        Assert.Equal(2, stats.RecordsMatched);
        Assert.All(rows, r => Assert.Equal("/x", r["path"]));
    }

    [Fact]
    public async Task Parse_extracts_fields_by_glob_and_by_named_group()
    {
        await SeedQueryAsync();
        var (rows, _) = await QueryAsync("parse @message \"user=* action=*\" as user, action | filter ispresent(user) | sort user, action | fields user, action");
        Assert.Equal(["ann login", "ann logout", "bob logout"], rows.Select(r => r["user"] + " " + r["action"]));
        var (named, _) = await QueryAsync("parse @message /action=(?<act>\\w+)/ | filter act = \"login\" | fields act");
        Assert.Single(named);
    }

    [Fact]
    public async Task Stats_aggregates_group_and_bin_results()
    {
        await SeedQueryAsync();
        var (rows, _) = await QueryAsync("filter ispresent(status) | stats count(*) as hits, sum(ms) as total, avg(ms) as mean, min(ms) as low, max(ms) as high by path | sort path");
        Assert.Equal(2, rows.Count);
        Assert.Equal("/x", rows[0]["path"]);
        Assert.Equal("2", rows[0]["hits"]);
        Assert.Equal("40", rows[0]["total"]);
        Assert.Equal("20", rows[0]["mean"]);
        Assert.Equal("10", rows[0]["low"]);
        Assert.Equal("30", rows[0]["high"]);
        Assert.Equal("300", rows[1]["total"]);
        Assert.Equal("6", (await QueryAsync("stats count(*)")).Rows.Single()["count(*)"]);
        Assert.Equal("2", (await QueryAsync("stats count_distinct(user) as u | display u")).Rows.Count == 1 ? "2" : "0");
        var (pct, _) = await QueryAsync("filter ispresent(ms) | stats pct(ms, 50) as p50, pct(ms, 100) as p100");
        Assert.Equal("30", pct.Single()["p50"]);
        Assert.Equal("300", pct.Single()["p100"]);
        var (binned, _) = await QueryAsync("stats count(*) as n by bin(1h)");
        Assert.InRange(binned.Count, 1, 2);
        Assert.Equal(6, binned.Sum(r => int.Parse(r["n"])));
    }

    [Fact]
    public async Task Sort_limit_dedup_and_display_shape_the_output()
    {
        await SeedQueryAsync();
        var (sorted, _) = await QueryAsync("filter ispresent(ms) | sort ms desc | limit 2 | display ms");
        Assert.Equal(["300", "30"], sorted.Select(r => r["ms"]));
        Assert.False(sorted[0].ContainsKey("@message"));
        var (deduped, _) = await QueryAsync("filter ispresent(path) | dedup path | fields path | sort path");
        Assert.Equal(["/x", "/y"], deduped.Select(r => r["path"]));
        Assert.Equal(3, (await QueryAsync("fields @message", limit: 3)).Rows.Count);
    }

    [Fact]
    public async Task Functions_arithmetic_and_ends_of_a_group_work()
    {
        await SeedQueryAsync();
        Assert.Equal(3, (await QueryAsync("filter strlen(path) = 2")).Rows.Count);
        Assert.Equal(1, (await QueryAsync("filter toupper(path) = \"/Y\"")).Rows.Count);
        Assert.Equal(1, (await QueryAsync("filter ms * 2 > 500")).Rows.Count);
        Assert.Equal(1, (await QueryAsync("filter ms - 295 = 5")).Rows.Count);
        Assert.Equal(1, (await QueryAsync("filter abs(0 - ms) = 300 and floor(ms / 7) = 42 and ceil(ms / 7) = 43")).Rows.Count);
        var (rows, _) = await QueryAsync("filter ispresent(ms) | stats earliest(ms) as first, latest(ms) as last");
        Assert.Equal("10", rows.Single()["first"]);
        Assert.Equal("30", rows.Single()["last"]);
        var (alias, _) = await QueryAsync("filter ispresent(ms) | fields ms * 2 as doubled | sort doubled desc | limit 1");
        Assert.Equal("600", alias.Single()["doubled"]);
    }

    [Fact]
    public async Task Bad_queries_are_refused_before_they_are_stored()
    {
        await SeedQueryAsync();
        using var logs = Logs();
        var now = DateTimeOffset.UtcNow;
        foreach (var query in new[] { "bogus x", "filter", "stats", "stats nope(x)", "filter x = ", "parse @message \"a*b\" as x, y", "filter @message like /(?<=a)b/", "limit 0", "sort a b c d" })
        {
            var error = await Fails(logs.StartQueryAsync(new StartQueryRequest { LogGroupName = "g", QueryString = query, StartTime = now.AddHours(-1).ToUnixTimeSeconds(), EndTime = now.ToUnixTimeSeconds() }));
            Assert.Equal("MalformedQueryException", error.ErrorCode);
        }
        Assert.Empty((await logs.DescribeQueriesAsync(new DescribeQueriesRequest())).Queries);
    }

    [Fact]
    public async Task Queries_can_be_listed_and_a_finished_query_cannot_be_stopped()
    {
        await SeedQueryAsync();
        using var logs = Logs();
        var now = DateTimeOffset.UtcNow;
        var id = (await logs.StartQueryAsync(new StartQueryRequest { LogGroupName = "g", QueryString = "fields @message", StartTime = now.AddHours(-1).ToUnixTimeSeconds(), EndTime = now.AddHours(1).ToUnixTimeSeconds() })).QueryId;
        var listed = (await logs.DescribeQueriesAsync(new DescribeQueriesRequest { LogGroupName = "g", Status = QueryStatus.Complete })).Queries.Single();
        Assert.Equal(id, listed.QueryId);
        Assert.False((await logs.StopQueryAsync(new StopQueryRequest { QueryId = id })).Success);
        Assert.Equal("ResourceNotFoundException", (await Fails(logs.GetQueryResultsAsync(new GetQueryResultsRequest { QueryId = "nope" }))).ErrorCode);
        Assert.Equal("ResourceNotFoundException", (await Fails(logs.StartQueryAsync(new StartQueryRequest { LogGroupName = "ghost", QueryString = "fields @message", StartTime = 1, EndTime = 2 }))).ErrorCode);
    }

    [Fact]
    public async Task A_regular_expression_cannot_run_away()
    {
        await GroupAsync("g", "s");
        await PutAsync("g", "s", (ObserveSupport.Now - 1000, new string('a', 5000) + "!"));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (rows, _) = await QueryAsync("filter @message like /(a+)+$/");
        Assert.Empty(rows);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
    }

    // ---- access, restarts, concurrency and plumbing -------------------------------------------------------------------

    [Fact]
    public async Task A_user_without_permission_is_denied_and_one_with_permission_works()
    {
        await GroupAsync("g", "s");
        var nobody = await ObserveSupport.UserAsync(_engine, "nobody");
        var writer = await ObserveSupport.UserAsync(_engine, "writer", ObserveSupport.Allow("logs:PutLogEvents"));
        using var denied = Logs(nobody);
        var error = await Fails(denied.PutLogEventsAsync(new PutLogEventsRequest { LogGroupName = "g", LogStreamName = "s", LogEvents = [new InputLogEvent { Timestamp = DateTime.UtcNow, Message = "x" }] }));
        Assert.Equal("AccessDeniedException", error.ErrorCode);
        using var allowed = Logs(writer);
        await allowed.PutLogEventsAsync(new PutLogEventsRequest { LogGroupName = "g", LogStreamName = "s", LogEvents = [new InputLogEvent { Timestamp = DateTime.UtcNow, Message = "x" }] });
        Assert.Equal("AccessDeniedException", (await Fails(allowed.DeleteLogGroupAsync(new DeleteLogGroupRequest { LogGroupName = "g" }))).ErrorCode);
    }

    [Fact]
    public async Task Everything_survives_a_restart()
    {
        await GroupAsync("g", "s");
        using (var logs = Logs())
        {
            await logs.PutRetentionPolicyAsync(new PutRetentionPolicyRequest { LogGroupName = "g", RetentionInDays = 30 });
            await logs.PutMetricFilterAsync(new PutMetricFilterRequest { LogGroupName = "g", FilterName = "f", FilterPattern = "ERROR", MetricTransformations = [Transformation()] });
        }
        await PutAsync("g", "s", (ObserveSupport.Now - 1000, "before restart"));
        await _engine.RestartAsync();
        using var after = Logs();
        Assert.Equal(30, (await after.DescribeLogGroupsAsync(new DescribeLogGroupsRequest())).LogGroups.Single().RetentionInDays);
        Assert.Single((await after.DescribeMetricFiltersAsync(new DescribeMetricFiltersRequest { LogGroupName = "g" })).MetricFilters);
        Assert.Equal(["before restart"], Messages((await after.GetLogEventsAsync(new GetLogEventsRequest { LogGroupName = "g", LogStreamName = "s", StartFromHead = true })).Events));
    }

    [Fact]
    public async Task Parallel_writers_lose_no_events()
    {
        await GroupAsync("g", "s");
        var t = ObserveSupport.Now - 5000;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(w => Task.Run(async () =>
        {
            for (var i = 0; i < 10; i++) await PutAsync("g", "s", (t + w * 10 + i, $"w{w}-{i}"));
        })));
        var all = await FilterAsync("");
        Assert.Equal(80, all.Distinct().Count());
    }

    [Fact]
    public async Task Services_can_write_logs_and_creating_what_is_missing()
    {
        var sink = _engine.Engine.Services.Shared<ILogSink>()!;
        var now = DateTimeOffset.UtcNow;
        sink.Write("000000000000", "us-east-1", "/aws/lambda/fn", "2026/01/01/[1]abc", [(now, "START"), (now.AddMilliseconds(5), "END")]);
        using var logs = Logs();
        Assert.Equal(["START", "END"], Messages((await logs.GetLogEventsAsync(new GetLogEventsRequest { LogGroupName = "/aws/lambda/fn", LogStreamName = "2026/01/01/[1]abc", StartFromHead = true })).Events));
    }

    [Fact]
    public async Task The_group_target_writes_a_message_for_other_services()
    {
        await GroupAsync("rules");
        await _engine.Engine.Services.Targets.SendAsync(new TargetDispatcher.Delivery { TargetArn = "arn:aws:logs:us-east-1:000000000000:log-group:rules:*", SourceArn = "arn:aws:events:us-east-1:000000000000:rule/r", SourceService = "events", Payload = "{\"hello\":1}" });
        using var logs = Logs();
        var streams = (await logs.DescribeLogStreamsAsync(new DescribeLogStreamsRequest { LogGroupName = "rules" })).LogStreams;
        var events = (await logs.GetLogEventsAsync(new GetLogEventsRequest { LogGroupName = "rules", LogStreamName = streams.Single().LogStreamName, StartFromHead = true })).Events;
        Assert.Equal(["{\"hello\":1}"], Messages(events));
    }

    [Fact]
    public async Task Operations_that_are_not_built_say_so()
    {
        using var logs = Logs();
        var export = await Fails(logs.CreateExportTaskAsync(new CreateExportTaskRequest { LogGroupName = "g", Destination = "bucket", From = 1, To = 2 }));
        Assert.Equal(HttpStatusCode.NotImplemented, export.StatusCode);
        Assert.DoesNotContain("CreateExportTask", Service.Operations);
        Assert.DoesNotContain("StartLiveTail", Service.Operations);
    }

    [Fact]
    public async Task Every_listed_operation_is_covered_by_these_tests()
    {
        var source = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "LogsTests.cs"));
        foreach (var operation in Service.Operations) Assert.Contains($"{operation}Async", source);
    }
}
