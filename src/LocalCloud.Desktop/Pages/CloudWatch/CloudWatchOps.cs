using System.Globalization;
using System.Text.Json.Nodes;
using LocalCloud.Client;

namespace LocalCloud.Desktop.Pages.CloudWatch;

public sealed record MetricRef(string Namespace, string Name, IReadOnlyList<(string Name, string Value)> Dimensions)
{
    public string Id => Namespace + "|" + Name + "|" + string.Join(",", Dimensions.Select(d => d.Name + "=" + d.Value));
    public string DimensionText => Dimensions.Count == 0 ? "-" : string.Join(", ", Dimensions.Select(d => d.Name + "=" + d.Value));
    public override string ToString() => Id;
}

public sealed record Datapoint(DateTimeOffset Time, double Value);

public sealed record AlarmInfo(string Name, bool Composite, string State, string Reason, string Description, bool ActionsEnabled, string Arn, string Namespace, string MetricName,
    IReadOnlyList<(string Name, string Value)> Dimensions, string Statistic, int Period, int EvaluationPeriods, int DatapointsToAlarm, double Threshold, string Comparison, string TreatMissing,
    string Rule, IReadOnlyList<string> AlarmActions, IReadOnlyList<string> OkActions, IReadOnlyList<string> InsufficientActions, DateTimeOffset Updated, bool Math)
{
    public override string ToString() => $"{Name}|{State}|{Updated}|{ActionsEnabled}";
    public MetricRef? Metric => Composite || Math || Namespace.Length == 0 ? null : new MetricRef(Namespace, MetricName, Dimensions);

    public string Condition => Composite ? Rule : Math ? "metric math" : $"{Statistic} {MetricName} {Comparison switch { "GreaterThanThreshold" => ">", "GreaterThanOrEqualToThreshold" => ">=", "LessThanThreshold" => "<", _ => "<=" }} {Threshold.ToString("0.###", CultureInfo.InvariantCulture)} for {DatapointsToAlarm} of {EvaluationPeriods} x {Period}s";
}

public sealed record HistoryItem(DateTimeOffset Time, string Type, string Summary, string Data);
public sealed record DashboardInfo(string Name, long Size, DateTimeOffset Modified, string Arn)
{
    public override string ToString() => $"{Name}|{Size}|{Modified}";
}

/// <summary>What a person fills in to create or replace a metric alarm.</summary>
public sealed record AlarmDraft(string Name, string Description, string Namespace, string MetricName, IReadOnlyList<(string Name, string Value)> Dimensions, string Statistic, int Period, int EvaluationPeriods,
    int DatapointsToAlarm, double Threshold, string Comparison, string TreatMissing, IReadOnlyList<string> AlarmActions, IReadOnlyList<string> OkActions, bool ActionsEnabled, string? Expression = null, string? ExpressionId = null);

/// <summary>Metric, alarm and dashboard calls against the engine. No drawing in here.</summary>
public sealed class CloudWatchOps(EngineClient client)
{
    public static readonly string[] Statistics = ["Average", "Sum", "Minimum", "Maximum", "SampleCount", "p50", "p90", "p99"];
    public static readonly int[] Periods = [60, 300, 900, 3600];
    public static readonly string[] Comparisons = ["GreaterThanThreshold", "GreaterThanOrEqualToThreshold", "LessThanThreshold", "LessThanOrEqualToThreshold"];
    public static readonly string[] Missing = ["missing", "notBreaching", "breaching", "ignore"];

    private Task<JsonObject> Call(string action, JsonObject body) => client.JsonAsync("monitoring", "GraniteServiceVersion20100801." + action, body, "1.0");

    private static DateTimeOffset Seconds(JsonNode? n) => n is not null && double.TryParse(n.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(s * 1000)) : default;
    private static double Epoch(DateTimeOffset t) => t.ToUnixTimeMilliseconds() / 1000d;
    private static double Num(JsonNode? n) => n is not null && double.TryParse(n.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    private static List<string> Texts(JsonNode? n) => (n as JsonArray ?? []).Select(x => x?.ToString() ?? "").ToList();
    private static List<(string, string)> Dims(JsonNode? n) => (n as JsonArray ?? []).OfType<JsonObject>().Select(d => (d["Name"]?.ToString() ?? "", d["Value"]?.ToString() ?? "")).ToList();

    private static JsonArray DimArray(IEnumerable<(string Name, string Value)> dims) =>
        new(dims.Where(d => d.Name.Trim().Length > 0).Select(d => (JsonNode)new JsonObject { ["Name"] = d.Name.Trim(), ["Value"] = d.Value }).ToArray());

    // ---- metrics --------------------------------------------------------------------------------------------

    public async Task<List<MetricRef>> MetricsAsync(string? ns = null, string? name = null)
    {
        var all = new List<MetricRef>();
        string? token = null;
        do
        {
            var request = new JsonObject();
            if (!string.IsNullOrEmpty(ns)) request["Namespace"] = ns;
            if (!string.IsNullOrEmpty(name)) request["MetricName"] = name;
            if (token is not null) request["NextToken"] = token;
            var response = await Call("ListMetrics", request);
            all.AddRange((response["Metrics"] as JsonArray ?? []).OfType<JsonObject>().Select(m => new MetricRef(m["Namespace"]?.ToString() ?? "", m["MetricName"]?.ToString() ?? "", Dims(m["Dimensions"]))));
            token = response["NextToken"]?.ToString();
        } while (!string.IsNullOrEmpty(token) && all.Count < 5000);
        return all.OrderBy(m => m.Namespace, StringComparer.Ordinal).ThenBy(m => m.Name, StringComparer.Ordinal).ThenBy(m => m.DimensionText, StringComparer.Ordinal).ToList();
    }

    private static JsonObject StatQuery(string id, MetricRef metric, string stat, int period, bool returned) => new()
    {
        ["Id"] = id, ["ReturnData"] = returned,
        ["MetricStat"] = new JsonObject
        {
            ["Metric"] = new JsonObject { ["Namespace"] = metric.Namespace, ["MetricName"] = metric.Name, ["Dimensions"] = DimArray(metric.Dimensions) },
            ["Period"] = period, ["Stat"] = stat,
        },
    };

    private async Task<List<Datapoint>> RunAsync(JsonArray queries, string resultId, DateTimeOffset from, DateTimeOffset to)
    {
        var response = await Call("GetMetricData", new JsonObject { ["MetricDataQueries"] = queries, ["StartTime"] = Epoch(from), ["EndTime"] = Epoch(to), ["ScanBy"] = "TimestampAscending" });
        var result = (response["MetricDataResults"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(r => r["Id"]?.ToString() == resultId);
        if (result is null) return [];
        var times = result["Timestamps"] as JsonArray ?? [];
        var values = result["Values"] as JsonArray ?? [];
        return times.Select((t, i) => new Datapoint(Seconds(t), Num(values[i]))).ToList();
    }

    public Task<List<Datapoint>> SeriesAsync(MetricRef metric, string stat, int period, DateTimeOffset from, DateTimeOffset to) =>
        RunAsync([StatQuery("m1", metric, stat, period, true)], "m1", from, to);

    /// <summary>The series of an expression over this metric, where <c>m1</c> names the metric.</summary>
    public Task<List<Datapoint>> ExpressionAsync(MetricRef metric, string stat, int period, string expression, DateTimeOffset from, DateTimeOffset to) =>
        RunAsync([StatQuery("m1", metric, stat, period, false), new JsonObject { ["Id"] = "e1", ["Expression"] = expression, ["ReturnData"] = true, ["Period"] = period }], "e1", from, to);

    public Task PutDataAsync(string ns, string name, double value, IEnumerable<(string Name, string Value)> dimensions, string unit, DateTimeOffset? at = null)
    {
        var datum = new JsonObject { ["MetricName"] = name, ["Value"] = value, ["Unit"] = unit, ["Dimensions"] = DimArray(dimensions) };
        if (at is { } time) datum["Timestamp"] = Epoch(time);
        return Call("PutMetricData", new JsonObject { ["Namespace"] = ns, ["MetricData"] = new JsonArray(datum) });
    }

    // ---- alarms ---------------------------------------------------------------------------------------------

    private static AlarmInfo ReadAlarm(JsonObject a, bool composite) => new(a["AlarmName"]?.ToString() ?? "", composite, a["StateValue"]?.ToString() ?? "", a["StateReason"]?.ToString() ?? "", a["AlarmDescription"]?.ToString() ?? "",
        a["ActionsEnabled"]?.ToString() != "false", a["AlarmArn"]?.ToString() ?? "", a["Namespace"]?.ToString() ?? "", a["MetricName"]?.ToString() ?? "", Dims(a["Dimensions"]),
        a["Statistic"]?.ToString() ?? a["ExtendedStatistic"]?.ToString() ?? "", (int)Num(a["Period"]), (int)Num(a["EvaluationPeriods"]), (int)Num(a["DatapointsToAlarm"]), Num(a["Threshold"]),
        a["ComparisonOperator"]?.ToString() ?? "", a["TreatMissingData"]?.ToString() ?? "", a["AlarmRule"]?.ToString() ?? "", Texts(a["AlarmActions"]), Texts(a["OKActions"]), Texts(a["InsufficientDataActions"]),
        Seconds(a["StateUpdatedTimestamp"]), a["Metrics"] is JsonArray);

    public async Task<List<AlarmInfo>> AlarmsAsync()
    {
        var all = new List<AlarmInfo>();
        string? token = null;
        do
        {
            var request = new JsonObject { ["MaxRecords"] = 100 };
            if (token is not null) request["NextToken"] = token;
            var response = await Call("DescribeAlarms", request);
            all.AddRange((response["MetricAlarms"] as JsonArray ?? []).OfType<JsonObject>().Select(a => ReadAlarm(a, false)));
            all.AddRange((response["CompositeAlarms"] as JsonArray ?? []).OfType<JsonObject>().Select(a => ReadAlarm(a, true)));
            token = response["NextToken"]?.ToString();
        } while (!string.IsNullOrEmpty(token));
        return all.OrderBy(a => a.Name, StringComparer.Ordinal).ToList();
    }

    public async Task<List<HistoryItem>> HistoryAsync(string alarm, int count = 50)
    {
        var response = await Call("DescribeAlarmHistory", new JsonObject { ["AlarmName"] = alarm, ["MaxRecords"] = Math.Clamp(count, 1, 100) });
        return (response["AlarmHistoryItems"] as JsonArray ?? []).OfType<JsonObject>().Select(h => new HistoryItem(Seconds(h["Timestamp"]), h["HistoryItemType"]?.ToString() ?? "", h["HistorySummary"]?.ToString() ?? "", h["HistoryData"]?.ToString() ?? "")).ToList();
    }

    public Task PutAlarmAsync(AlarmDraft d)
    {
        var request = new JsonObject
        {
            ["AlarmName"] = d.Name, ["AlarmDescription"] = d.Description, ["EvaluationPeriods"] = d.EvaluationPeriods, ["DatapointsToAlarm"] = d.DatapointsToAlarm, ["Threshold"] = d.Threshold,
            ["ComparisonOperator"] = d.Comparison, ["TreatMissingData"] = d.TreatMissing, ["ActionsEnabled"] = d.ActionsEnabled,
            ["AlarmActions"] = new JsonArray(d.AlarmActions.Select(a => (JsonNode)a).ToArray()), ["OKActions"] = new JsonArray(d.OkActions.Select(a => (JsonNode)a).ToArray()),
        };
        if (d.Expression is not null)
        {
            var source = new MetricRef(d.Namespace, d.MetricName, d.Dimensions);
            request["Metrics"] = new JsonArray(StatQuery("m1", source, d.Statistic, d.Period, false), new JsonObject { ["Id"] = d.ExpressionId ?? "e1", ["Expression"] = d.Expression, ["ReturnData"] = true });
        }
        else
        {
            request["Namespace"] = d.Namespace; request["MetricName"] = d.MetricName; request["Period"] = d.Period; request["Dimensions"] = DimArray(d.Dimensions);
            if (d.Statistic.StartsWith('p')) request["ExtendedStatistic"] = d.Statistic; else request["Statistic"] = d.Statistic;
        }
        return Call("PutMetricAlarm", request);
    }

    public Task PutCompositeAsync(string name, string rule, string description, IEnumerable<string> alarmActions) =>
        Call("PutCompositeAlarm", new JsonObject { ["AlarmName"] = name, ["AlarmRule"] = rule, ["AlarmDescription"] = description, ["AlarmActions"] = new JsonArray(alarmActions.Select(a => (JsonNode)a).ToArray()) });

    public Task SetStateAsync(string name, string state, string reason) => Call("SetAlarmState", new JsonObject { ["AlarmName"] = name, ["StateValue"] = state, ["StateReason"] = reason });
    public Task DeleteAlarmsAsync(IEnumerable<string> names) => Call("DeleteAlarms", new JsonObject { ["AlarmNames"] = new JsonArray(names.Select(n => (JsonNode)n).ToArray()) });
    public Task ActionsAsync(IEnumerable<string> names, bool enabled) => Call(enabled ? "EnableAlarmActions" : "DisableAlarmActions", new JsonObject { ["AlarmNames"] = new JsonArray(names.Select(n => (JsonNode)n).ToArray()) });

    // ---- dashboards -----------------------------------------------------------------------------------------

    public async Task<List<DashboardInfo>> DashboardsAsync()
    {
        var all = new List<DashboardInfo>();
        string? token = null;
        do
        {
            var request = new JsonObject();
            if (token is not null) request["NextToken"] = token;
            var response = await Call("ListDashboards", request);
            all.AddRange((response["DashboardEntries"] as JsonArray ?? []).OfType<JsonObject>().Select(d => new DashboardInfo(d["DashboardName"]?.ToString() ?? "", (long)Num(d["Size"]), Seconds(d["LastModified"]), d["DashboardArn"]?.ToString() ?? "")));
            token = response["NextToken"]?.ToString();
        } while (!string.IsNullOrEmpty(token));
        return all.OrderBy(d => d.Name, StringComparer.Ordinal).ToList();
    }

    public async Task<string> DashboardBodyAsync(string name) => (await Call("GetDashboard", new JsonObject { ["DashboardName"] = name }))["DashboardBody"]?.ToString() ?? "{}";

    /// <summary>Saves a dashboard. The engine refuses a body that is not valid and says where; that message is returned as an exception text by <see cref="EngineException"/>.</summary>
    public Task PutDashboardAsync(string name, string body) => Call("PutDashboard", new JsonObject { ["DashboardName"] = name, ["DashboardBody"] = body });

    public Task DeleteDashboardsAsync(IEnumerable<string> names) => Call("DeleteDashboards", new JsonObject { ["DashboardNames"] = new JsonArray(names.Select(n => (JsonNode)n).ToArray()) });
}
