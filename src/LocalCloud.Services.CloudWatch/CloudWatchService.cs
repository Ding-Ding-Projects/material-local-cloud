using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.CloudWatch;

/// <summary>CloudWatch metrics, alarms and dashboards. Json, rpc-v2-cbor and Query share one set of handlers.</summary>
public sealed partial class CloudWatchService : IAwsService, IBackgroundWork, IMetricSink
{
    private readonly EngineServices _engine;
    private readonly Dictionary<string, Func<AwsContext, JsonObject, JsonObject>> _ops;
    private readonly SemaphoreSlim _pulse = new(0, 1);

    public CloudWatchService(EngineServices engine)
    {
        _engine = engine;
        engine.Share<IMetricSink>(this);
        engine.Clock.Moved += () => { try { _pulse.Release(); } catch (SemaphoreFullException) { } };
        _ops = new(StringComparer.Ordinal)
        {
            ["PutMetricData"] = PutMetricData,
            ["GetMetricStatistics"] = GetMetricStatistics,
            ["GetMetricData"] = GetMetricData,
            ["ListMetrics"] = ListMetrics,
            ["PutMetricAlarm"] = PutMetricAlarm,
            ["PutCompositeAlarm"] = PutCompositeAlarm,
            ["DescribeAlarms"] = DescribeAlarms,
            ["DescribeAlarmsForMetric"] = DescribeAlarmsForMetric,
            ["DescribeAlarmHistory"] = DescribeAlarmHistory,
            ["DeleteAlarms"] = DeleteAlarms,
            ["SetAlarmState"] = SetAlarmState,
            ["EnableAlarmActions"] = EnableAlarmActions,
            ["DisableAlarmActions"] = DisableAlarmActions,
            ["PutDashboard"] = PutDashboard,
            ["GetDashboard"] = GetDashboard,
            ["ListDashboards"] = ListDashboards,
            ["DeleteDashboards"] = DeleteDashboards,
            ["TagResource"] = TagResource,
            ["UntagResource"] = UntagResource,
            ["ListTagsForResource"] = ListTagsForResource,
        };
    }

    public string Name => "monitoring";
    public IReadOnlyList<WireProtocol> Protocols { get; } = [WireProtocol.Cbor, WireProtocol.Json, WireProtocol.Query];
    public IReadOnlyList<string> Targets { get; } = ["GraniteServiceVersion20100801"];
    public string XmlNamespace => "http://monitoring.amazonaws.com/doc/2010-08-01/";
    public IReadOnlyCollection<string> Operations => _ops.Keys;

    private static readonly Dictionary<string, string> Shapes = new(StringComparer.Ordinal)
    {
        ["InvalidParameterValue"] = "InvalidParameterValueException",
        ["MissingParameter"] = "MissingRequiredParameterException",
        ["InvalidParameterCombination"] = "InvalidParameterCombinationException",
        ["LimitExceeded"] = "LimitExceededFault",
        ["InvalidFormat"] = "InvalidFormatFault",
    };

    public async Task HandleAsync(AwsContext c)
    {
        if (!_ops.TryGetValue(c.Operation, out var handler)) throw AwsException.NotBuilt("monitoring", c.Operation);
        var query = c.Protocol == WireProtocol.Query;
        var body = query ? CloudWatchWire.FromQuery(c.Query.All) : c.Json;
        JsonObject result;
        try { result = handler(c, body); }
        catch (AwsException e) when (!query && Shapes.TryGetValue(e.Code, out var shape))
        {
            var mapped = new AwsException(shape, e.Message, e.Status) { TypePrefix = "com.amazonaws.cloudwatch#" };
            mapped.Details["x-amzn-query-error"] = e.Code + ";Sender";
            throw mapped;
        }
        switch (c.Protocol)
        {
            case WireProtocol.Query: await c.WriteQueryAsync(c.Operation, CloudWatchWire.ToXml(result)); break;
            case WireProtocol.Cbor: await c.WriteCborAsync(result); break;
            default: await c.WriteJsonAsync(result); break;
        }
    }

    // ---- shared helpers ----------------------------------------------------------------------------------------------

    private static ServiceStore Db(AwsContext c) => c.Store(CwLimits.Schema);
    private ServiceStore Db(string account, string region) => _engine.Stores.Get(account, region, "monitoring", CwLimits.Schema);
    private static string AlarmArn(string account, string region, string name) => $"arn:aws:cloudwatch:{region}:{account}:alarm:{name}";
    private static string DashboardArn(string account, string name) => $"arn:aws:cloudwatch::{account}:dashboard/{name}";

    private static string CheckNamespace(string ns)
    {
        if (ns.StartsWith(':') || !ns.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_' or '/' or '#' or ':'))
            throw Cw.Invalid($"The value {ns} for parameter Namespace is invalid.");
        return ns;
    }

    /// <summary>Runs on the engine clock: alarm evaluation and storage expiry.</summary>
    public async Task RunAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                try { Sweep(); }
                catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException) { }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Evaluates every alarm that is due and removes expired data. Tests call it after moving the engine clock.</summary>
    public void Sweep()
    {
        Evaluate(force: false);
        Expire();
    }

    public int Expire()
    {
        var removed = 0;
        var now = _engine.Clock.Now.ToUnixTimeMilliseconds();
        foreach (var (account, region) in _engine.Stores.Locations("monitoring"))
        {
            Db(account, region).Write(s =>
            {
                removed += s.Run("DELETE FROM datums WHERE ts<$t", ("$t", now - CwLimits.RetentionMs));
                s.Run("DELETE FROM metrics WHERE updated<$t", ("$t", now - CwLimits.RetentionMs));
                s.Run("DELETE FROM history WHERE ts<$t", ("$t", now - CwLimits.HistoryMs));
            });
        }
        return removed;
    }
}
