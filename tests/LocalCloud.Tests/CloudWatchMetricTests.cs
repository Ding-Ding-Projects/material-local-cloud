using System.Xml.Linq;
using Amazon.CloudWatch;
using Amazon.CloudWatch.Model;
using LocalCloud.Core;
using LocalCloud.Services.CloudWatch;
using Stat = LocalCloud.Services.CloudWatch.Statistic;
using Xunit;

namespace LocalCloud.Tests;

public sealed class CloudWatchMetricTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    public async Task InitializeAsync() => _engine = await EngineFixture.StartAsync();
    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private CloudWatchService Service => _engine.Engine.Gateway.Services.OfType<CloudWatchService>().Single();

    private Task<GetMetricStatisticsResponse> Stats(AmazonCloudWatchClient cw, string ns, string name, DateTime from, DateTime to, int period, params string[] stats) =>
        cw.GetMetricStatisticsAsync(new GetMetricStatisticsRequest { Namespace = ns, MetricName = name, StartTime = from, EndTime = to, Period = period, Statistics = [.. stats] });

    [Fact]
    public async Task Samples_are_stored_and_read_back_as_statistics_per_period()
    {
        using var cw = _engine.Cw();
        var t = CloudWatchKit.Minute(10);
        await cw.PutAsync("App", "Latency", t.AddSeconds(5), 10, unit: StandardUnit.Milliseconds);
        await cw.PutAsync("App", "Latency", t.AddSeconds(30), 30, unit: StandardUnit.Milliseconds);
        await cw.PutAsync("App", "Latency", t.AddMinutes(1).AddSeconds(5), 7, unit: StandardUnit.Milliseconds);
        var result = await Stats(cw, "App", "Latency", t, t.AddMinutes(2), 60, "Average", "Sum", "Minimum", "Maximum", "SampleCount");
        Assert.Equal("Latency", result.Label);
        var points = result.Datapoints.OrderBy(p => p.Timestamp).ToList();
        Assert.Equal(2, points.Count);
        Assert.Equal(20, points[0].Average);
        Assert.Equal(40, points[0].Sum);
        Assert.Equal(10, points[0].Minimum);
        Assert.Equal(30, points[0].Maximum);
        Assert.Equal(2, points[0].SampleCount);
        Assert.Equal(StandardUnit.Milliseconds, points[0].Unit);
        Assert.Equal(7, points[1].Sum);
        Assert.Equal(t, points[0].Timestamp!.Value.ToUniversalTime());
    }

    [Fact]
    public async Task Values_with_counts_and_statistic_sets_both_feed_the_statistics()
    {
        using var cw = _engine.Cw();
        var t = CloudWatchKit.Minute(8);
        await cw.PutMetricDataAsync(new PutMetricDataRequest
        {
            Namespace = "App",
            MetricData =
            [
                new MetricDatum { MetricName = "Size", Timestamp = t, Values = [1, 5], Counts = [3, 1] },
                new MetricDatum { MetricName = "Size", Timestamp = t.AddSeconds(10), StatisticValues = new StatisticSet { SampleCount = 2, Sum = 30, Minimum = 10, Maximum = 20 } },
            ],
        });
        var p = (await Stats(cw, "App", "Size", t, t.AddMinutes(1), 60, "SampleCount", "Sum", "Average", "Minimum", "Maximum")).Datapoints.Single();
        Assert.Equal(6, p.SampleCount);
        Assert.Equal(38, p.Sum);
        Assert.Equal(38d / 6, p.Average!.Value, 9);
        Assert.Equal(1, p.Minimum);
        Assert.Equal(20, p.Maximum);
    }

    [Fact]
    public async Task Percentiles_and_trimmed_means_use_the_stored_distribution()
    {
        using var cw = _engine.Cw();
        var t = CloudWatchKit.Minute(8);
        await cw.PutMetricDataAsync(new PutMetricDataRequest
        {
            Namespace = "App",
            MetricData = [new MetricDatum { MetricName = "Time", Timestamp = t, Values = [.. Enumerable.Range(1, 100).Select(i => (double)i)] }],
        });
        var result = await cw.GetMetricStatisticsAsync(new GetMetricStatisticsRequest
        {
            Namespace = "App", MetricName = "Time", StartTime = t, EndTime = t.AddMinutes(1), Period = 60, ExtendedStatistics = ["p50", "p99", "p99.9", "tm90"],
        });
        var ext = result.Datapoints.Single().ExtendedStatistics;
        Assert.Equal(50, ext["p50"]);
        Assert.Equal(99, ext["p99"]);
        Assert.Equal(100, ext["p99.9"]);
        Assert.Equal(45.5, ext["tm90"], 6);
    }

    [Fact]
    public async Task A_statistic_set_gives_no_percentile_because_it_has_no_distribution()
    {
        using var cw = _engine.Cw();
        var t = CloudWatchKit.Minute(8);
        await cw.PutMetricDataAsync(new PutMetricDataRequest
        {
            Namespace = "App", MetricData = [new MetricDatum { MetricName = "Set", Timestamp = t, StatisticValues = new StatisticSet { SampleCount = 2, Sum = 3, Minimum = 1, Maximum = 2 } }],
        });
        var result = await cw.GetMetricStatisticsAsync(new GetMetricStatisticsRequest { Namespace = "App", MetricName = "Set", StartTime = t, EndTime = t.AddMinutes(1), Period = 60, ExtendedStatistics = ["p99"] });
        Assert.Empty(result.Datapoints);
    }

    [Fact]
    public async Task Dimensions_must_match_exactly_and_units_are_kept_apart()
    {
        using var cw = _engine.Cw();
        var t = CloudWatchKit.Minute(6);
        await cw.PutAsync("App", "Load", t, 1, "a", StandardUnit.Count);
        await cw.PutAsync("App", "Load", t, 2, "b", StandardUnit.Count);
        await cw.PutAsync("App", "Load", t, 9, null, StandardUnit.Bytes);
        var onlyA = await cw.GetMetricStatisticsAsync(new GetMetricStatisticsRequest
        {
            Namespace = "App", MetricName = "Load", Dimensions = [new Dimension { Name = "Host", Value = "a" }], StartTime = t, EndTime = t.AddMinutes(1), Period = 60, Statistics = ["Sum"],
        });
        Assert.Equal(1, onlyA.Datapoints.Single().Sum);
        var none = await Stats(cw, "App", "Load", t, t.AddMinutes(1), 60, "Sum");
        Assert.Equal(9, none.Datapoints.Single().Sum);
        Assert.Equal(StandardUnit.Bytes, none.Datapoints.Single().Unit);
        var unit = await cw.GetMetricStatisticsAsync(new GetMetricStatisticsRequest { Namespace = "App", MetricName = "Load", StartTime = t, EndTime = t.AddMinutes(1), Period = 60, Statistics = ["Sum"], Unit = StandardUnit.Count });
        Assert.Empty(unit.Datapoints);
    }

    [Fact]
    public async Task Bad_input_is_refused_with_the_documented_codes()
    {
        using var cw = _engine.Cw();
        var t = CloudWatchKit.Minute(3);
        Assert.Equal("InvalidParameterValue", await CloudWatchKit.CodeAsync(() => cw.PutAsync("AWS/Custom", "x", t, 1)));
        Assert.Equal("InvalidParameterValue", await CloudWatchKit.CodeAsync(() => cw.PutAsync("App", "x", t.AddDays(-15), 1)));
        Assert.Equal("InvalidParameterValue", await CloudWatchKit.CodeAsync(() => cw.PutAsync("App", "x", DateTime.UtcNow.AddHours(3), 1)));
        Assert.Equal("InvalidParameterCombination", await CloudWatchKit.CodeAsync(() => cw.PutMetricDataAsync(new PutMetricDataRequest
        {
            Namespace = "App", MetricData = [new MetricDatum { MetricName = "x", Value = 1, Values = [2] }],
        })));
        Assert.Equal("InvalidParameterValue", await CloudWatchKit.CodeAsync(() => cw.PutAsync("App", "x", t, 1e200)));
        Assert.Equal("InvalidParameterValue", await CloudWatchKit.CodeAsync(() => cw.PutMetricDataAsync(new PutMetricDataRequest
        {
            Namespace = "App", MetricData = [new MetricDatum { MetricName = "x", Values = [1, 2], Counts = [1] }],
        })));
        Assert.Equal("InvalidParameterValue", await CloudWatchKit.CodeAsync(() => Stats(cw, "App", "x", t, t.AddMinutes(1), 45, "Sum")));
        Assert.Equal("InvalidParameterCombination", await CloudWatchKit.CodeAsync(() => Stats(cw, "App", "x", t.AddDays(-3), t, 60, "Sum")));
        Assert.Equal("InvalidParameterValue", await CloudWatchKit.CodeAsync(() => Stats(cw, "App", "x", t, t.AddMinutes(1), 60, "Median")));
    }

    [Fact]
    public async Task A_caller_without_permission_is_denied()
    {
        var (nobody, _) = await _engine.UserAsync("nobody");
        var (writer, _) = await _engine.UserAsync("writer", SecurityKit.Allow("cloudwatch:PutMetricData"));
        using var denied = _engine.Cw(nobody);
        Assert.Equal("AccessDeniedException", await CloudWatchKit.CodeAsync(() => denied.PutAsync("App", "x", CloudWatchKit.Minute(1), 1)));
        using var cw = _engine.Cw(writer);
        await cw.PutAsync("App", "x", CloudWatchKit.Minute(1), 1);
        Assert.Equal("AccessDeniedException", await CloudWatchKit.CodeAsync(() => cw.ListMetricsAsync(new ListMetricsRequest())));
    }

    [Fact]
    public async Task Metric_math_combines_series_and_fills_gaps()
    {
        using var cw = _engine.Cw();
        var t = CloudWatchKit.Minute(10);
        await cw.PutAsync("App", "In", t, 4);
        await cw.PutAsync("App", "In", t.AddMinutes(1), 6);
        await cw.PutAsync("App", "In", t.AddMinutes(2), 8);
        await cw.PutAsync("App", "Out", t, 1);
        await cw.PutAsync("App", "Out", t.AddMinutes(2), 3);
        MetricDataQuery Stat(string id, string name, bool returned = false) => new()
        {
            Id = id, ReturnData = returned, MetricStat = new MetricStat { Metric = new Metric { Namespace = "App", MetricName = name }, Period = 60, Stat = "Sum" },
        };
        var result = await cw.GetMetricDataAsync(new GetMetricDataRequest
        {
            StartTime = t, EndTime = t.AddMinutes(3), ScanBy = ScanBy.TimestampAscending,
            MetricDataQueries =
            [
                Stat("a", "In"), Stat("b", "Out"),
                new MetricDataQuery { Id = "diff", Expression = "a - FILL(b, 0)", Label = "Net", ReturnData = true },
                new MetricDataQuery { Id = "total", Expression = "SUM(METRICS())", ReturnData = true },
                new MetricDataQuery { Id = "high", Expression = "IF(a > 5, a, 0)", ReturnData = true },
            ],
        });
        var diff = result.MetricDataResults.Single(r => r.Id == "diff");
        Assert.Equal("Net", diff.Label);
        Assert.Equal([3d, 6d, 5d], diff.Values);
        Assert.Equal(3, diff.Timestamps.Count);
        Assert.Equal(StatusCode.Complete, diff.StatusCode);
        Assert.Equal([0d, 6d, 8d], result.MetricDataResults.Single(r => r.Id == "high").Values);
        Assert.Equal([5d, 6d, 11d], result.MetricDataResults.Single(r => r.Id == "total").Values);
        Assert.DoesNotContain(result.MetricDataResults, r => r.Id is "a" or "b");
    }

    [Fact]
    public async Task Results_are_newest_first_by_default_and_paged_by_datapoint_count()
    {
        using var cw = _engine.Cw();
        var t = CloudWatchKit.Minute(10);
        for (var i = 0; i < 5; i++) await cw.PutAsync("App", "Seq", t.AddMinutes(i), i);
        GetMetricDataRequest Request(string? token = null) => new()
        {
            StartTime = t, EndTime = t.AddMinutes(5), MaxDatapoints = 2, NextToken = token,
            MetricDataQueries = [new MetricDataQuery { Id = "s", MetricStat = new MetricStat { Metric = new Metric { Namespace = "App", MetricName = "Seq" }, Period = 60, Stat = "Maximum" } }],
        };
        var first = await cw.GetMetricDataAsync(Request());
        Assert.Equal([4d, 3d], first.MetricDataResults[0].Values);
        Assert.Equal(StatusCode.PartialData, first.MetricDataResults[0].StatusCode);
        var second = await cw.GetMetricDataAsync(Request(first.NextToken));
        Assert.Equal([2d, 1d], second.MetricDataResults[0].Values);
        var third = await cw.GetMetricDataAsync(Request(second.NextToken));
        Assert.Equal([0d], third.MetricDataResults[0].Values);
        Assert.Null(third.NextToken);
        Assert.Equal("InvalidNextToken", await CloudWatchKit.CodeAsync(() => cw.GetMetricDataAsync(Request("not a token"))));
    }

    [Fact]
    public async Task Bad_queries_are_refused()
    {
        using var cw = _engine.Cw();
        var t = CloudWatchKit.Minute(5);
        MetricDataQuery Expr(string id, string text) => new() { Id = id, Expression = text };
        GetMetricDataRequest Request(params MetricDataQuery[] q) => new() { StartTime = t, EndTime = t.AddMinutes(1), MetricDataQueries = [.. q] };
        Assert.Equal("InvalidParameterValue", await CloudWatchKit.CodeAsync(() => cw.GetMetricDataAsync(Request(Expr("a", "missing + 1")))));
        Assert.Equal("InvalidParameterValue", await CloudWatchKit.CodeAsync(() => cw.GetMetricDataAsync(Request(Expr("a", "b + 1"), Expr("b", "a + 1")))));
        Assert.Equal("InvalidParameterValue", await CloudWatchKit.CodeAsync(() => cw.GetMetricDataAsync(Request(Expr("A", "1")))));
        Assert.Equal("InvalidParameterValue", await CloudWatchKit.CodeAsync(() => cw.GetMetricDataAsync(Request(Expr("a", "1"), Expr("a", "2")))));
        Assert.Equal("InvalidParameterCombination", await CloudWatchKit.CodeAsync(() => cw.GetMetricDataAsync(Request(new MetricDataQuery { Id = "a" }))));
        Assert.Equal("NotImplemented", await CloudWatchKit.CodeAsync(() => cw.GetMetricDataAsync(Request(Expr("a", "SEARCH('{App}')")))));
        Assert.Equal("InvalidParameterValue", await CloudWatchKit.CodeAsync(() => cw.GetMetricDataAsync(new GetMetricDataRequest { StartTime = t, EndTime = t, MetricDataQueries = [Expr("a", "1")] })));
    }

    [Fact]
    public async Task Metrics_are_listed_filtered_and_paged()
    {
        using var cw = _engine.Cw();
        var t = CloudWatchKit.Minute(4);
        await cw.PutAsync("A", "One", t, 1, "x");
        await cw.PutAsync("A", "One", t, 1, "y");
        await cw.PutAsync("A", "Two", t, 1);
        await cw.PutAsync("B", "One", t, 1, "x");
        Assert.Equal(4, (await cw.ListMetricsAsync(new ListMetricsRequest())).Metrics.Count);
        Assert.Equal(3, (await cw.ListMetricsAsync(new ListMetricsRequest { Namespace = "A" })).Metrics.Count);
        Assert.Equal(3, (await cw.ListMetricsAsync(new ListMetricsRequest { MetricName = "One", Dimensions = [new DimensionFilter { Name = "Host" }] })).Metrics.Count);
        var withValue = (await cw.ListMetricsAsync(new ListMetricsRequest { Dimensions = [new DimensionFilter { Name = "Host", Value = "y" }] })).Metrics.Single();
        Assert.Equal("One", withValue.MetricName);
        Assert.Equal("y", withValue.Dimensions.Single().Value);
        Assert.Equal(4, (await cw.ListMetricsAsync(new ListMetricsRequest { RecentlyActive = RecentlyActive.PT3H })).Metrics.Count);
        Assert.Equal("InvalidNextToken", await CloudWatchKit.CodeAsync(() => cw.ListMetricsAsync(new ListMetricsRequest { NextToken = "%%%" })));
    }

    [Fact]
    public async Task More_than_one_page_of_metrics_is_walked_with_the_token()
    {
        using var cw = _engine.Cw();
        var t = CloudWatchKit.Minute(4);
        for (var batch = 0; batch < 6; batch++)
            await cw.PutMetricDataAsync(new PutMetricDataRequest { Namespace = "Many", MetricData = [.. Enumerable.Range(batch * 100, 100).Select(i => new MetricDatum { MetricName = $"m{i:D4}", Timestamp = t, Value = 1 })] });
        var seen = new List<string>();
        string? token = null;
        var pages = 0;
        do
        {
            var page = await cw.ListMetricsAsync(new ListMetricsRequest { Namespace = "Many", NextToken = token });
            seen.AddRange(page.Metrics.Select(m => m.MetricName));
            token = page.NextToken;
            pages++;
        } while (token is not null);
        Assert.Equal(2, pages);
        Assert.Equal(600, seen.Count);
        Assert.Equal(seen.OrderBy(x => x, StringComparer.Ordinal), seen);
    }

    [Fact]
    public async Task The_engine_can_put_samples_in_a_reserved_namespace_and_clients_can_read_them()
    {
        using var cw = _engine.Cw();
        var t = CloudWatchKit.Minute(5);
        _engine.Engine.Services.Shared<IMetricSink>()!.Put("000000000000", "us-east-1", [new MetricPoint("AWS/Lambda", "Invocations", new Dictionary<string, string> { ["FunctionName"] = "f" }, 3, "Count", t)]);
        var result = await cw.GetMetricStatisticsAsync(new GetMetricStatisticsRequest
        {
            Namespace = "AWS/Lambda", MetricName = "Invocations", Dimensions = [new Dimension { Name = "FunctionName", Value = "f" }], StartTime = t, EndTime = t.AddMinutes(1), Period = 60, Statistics = ["Sum"],
        });
        Assert.Equal(3, result.Datapoints.Single().Sum);
        Assert.Contains((await cw.ListMetricsAsync(new ListMetricsRequest { Namespace = "AWS/Lambda" })).Metrics, m => m.MetricName == "Invocations");
    }

    [Fact]
    public async Task Old_samples_roll_up_so_a_fine_period_no_longer_sees_them_and_very_old_ones_expire()
    {
        using var cw = _engine.Cw();
        var sink = _engine.Engine.Services.Shared<IMetricSink>()!;
        var old = CloudWatchKit.Minute(20 * 24 * 60);
        var ancient = CloudWatchKit.Minute(460 * 24 * 60);
        sink.Put("000000000000", "us-east-1", [new MetricPoint("Roll", "Up", new Dictionary<string, string>(), 5, "None", old), new MetricPoint("Roll", "Gone", new Dictionary<string, string>(), 1, "None", ancient)]);
        Assert.Empty((await Stats(cw, "Roll", "Up", old, old.AddMinutes(10), 60, "Sum")).Datapoints);
        var coarse = await Stats(cw, "Roll", "Up", old.AddMinutes(-old.Minute % 5), old.AddMinutes(10), 300, "Sum");
        Assert.Equal(5, coarse.Datapoints.Single().Sum);
        Assert.True(Service.Expire() >= 1);
        Assert.DoesNotContain((await cw.ListMetricsAsync(new ListMetricsRequest { Namespace = "Roll" })).Metrics, m => m.MetricName == "Gone");
    }

    [Fact]
    public async Task Samples_survive_a_restart()
    {
        var t = CloudWatchKit.Minute(5);
        using (var cw = _engine.Cw()) await cw.PutAsync("App", "Keep", t, 42);
        await _engine.RestartAsync();
        using var after = _engine.Cw();
        Assert.Equal(42, (await Stats(after, "App", "Keep", t, t.AddMinutes(1), 60, "Sum")).Datapoints.Single().Sum);
    }

    [Fact]
    public async Task Concurrent_puts_into_one_period_are_all_counted()
    {
        using var cw = _engine.Cw();
        var t = CloudWatchKit.Minute(5);
        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => cw.PutAsync("App", "Race", t.AddSeconds(i), 1)));
        Assert.Equal(40, (await Stats(cw, "App", "Race", t, t.AddMinutes(1), 60, "SampleCount")).Datapoints.Single().SampleCount);
    }

    [Fact]
    public async Task The_query_protocol_reads_lists_and_answers_in_xml()
    {
        var t = CloudWatchKit.Minute(5);
        using (var cw = _engine.Cw()) await cw.PutAsync("Legacy", "Hits", t, 8, "web");
        XNamespace ns = "http://monitoring.amazonaws.com/doc/2010-08-01/";
        var (status, put) = await CloudWatchKit.QueryAsync(_engine, ("Action", "PutMetricData"), ("Namespace", "Legacy"), ("MetricData.member.1.MetricName", "Hits"),
            ("MetricData.member.1.Value", "4"), ("MetricData.member.1.Timestamp", t.AddSeconds(20).ToString("o")), ("MetricData.member.1.Dimensions.member.1.Name", "Host"), ("MetricData.member.1.Dimensions.member.1.Value", "web"));
        Assert.Equal(System.Net.HttpStatusCode.OK, status);
        Assert.Contains("PutMetricDataResponse", put);
        var (_, stats) = await CloudWatchKit.QueryAsync(_engine, ("Action", "GetMetricStatistics"), ("Namespace", "Legacy"), ("MetricName", "Hits"), ("StartTime", t.ToString("o")), ("EndTime", t.AddMinutes(1).ToString("o")),
            ("Period", "60"), ("Statistics.member.1", "Sum"), ("Dimensions.member.1.Name", "Host"), ("Dimensions.member.1.Value", "web"));
        var point = XDocument.Parse(stats).Descendants(ns + "member").First(m => m.Element(ns + "Sum") is not null);
        Assert.Equal("12", point.Element(ns + "Sum")!.Value);
        Assert.Equal(t, DateTime.Parse(point.Element(ns + "Timestamp")!.Value, null, System.Globalization.DateTimeStyles.AdjustToUniversal));
        var (_, list) = await CloudWatchKit.QueryAsync(_engine, ("Action", "ListMetrics"), ("Namespace", "Legacy"));
        Assert.Equal("Hits", XDocument.Parse(list).Descendants(ns + "MetricName").Single().Value);
        var (bad, error) = await CloudWatchKit.QueryAsync(_engine, ("Action", "PutMetricData"), ("Namespace", "AWS/Nope"), ("MetricData.member.1.MetricName", "x"), ("MetricData.member.1.Value", "1"));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, bad);
        Assert.Contains("InvalidParameterValue", error);
        var (missing, unbuilt) = await CloudWatchKit.QueryAsync(_engine, ("Action", "GetMetricWidgetImage"));
        Assert.Equal(System.Net.HttpStatusCode.NotImplemented, missing);
        Assert.Contains("NotImplemented", unbuilt);
    }

    [Fact]
    public async Task Parsers_survive_random_input_without_an_unexpected_failure()
    {
        var random = new Random(7);
        const string alphabet = "abAB09 ()+-*/^<>=!&|,.'\"$_%";
        for (var i = 0; i < 400; i++)
        {
            var text = new string(Enumerable.Range(0, random.Next(1, 40)).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
            try { MetricExpression.Parse(text); }
            catch (AwsException) { }
            try { Stat.Parse(text); }
            catch (AwsException) { }
        }
        foreach (var text in new[] { "p99", "p99.9", "p100", "tm90", "IQM", "Average" }) Stat.Parse(text);
        foreach (var text in new[] { "p101", "tm", "p", "P99", "wm90", "TC(1:2)" }) Assert.Throws<AwsException>(() => Stat.Parse(text));
        Assert.Equal(1, MetricQuery.FinestPeriod(0));
        Assert.Equal(60, MetricQuery.FinestPeriod(4L * 3_600_000));
        Assert.Equal(300, MetricQuery.FinestPeriod(20L * 86_400_000));
        Assert.Equal(3600, MetricQuery.FinestPeriod(100L * 86_400_000));
    }
}
