namespace LocalCloud.Core;

/// <summary>One metric sample sent by a service rather than by a client call.</summary>
public sealed record MetricPoint(string Namespace, string Name, IReadOnlyDictionary<string, string> Dimensions, double Value, string Unit, DateTimeOffset Time);

/// <summary>Writes log events as the engine itself. The group and stream are created when they do not exist.</summary>
public interface ILogSink
{
    void Write(string account, string region, string group, string stream, IReadOnlyList<(DateTimeOffset Time, string Message)> events);
}

/// <summary>Puts metric data as the engine itself. Reserved namespaces such as AWS/Lambda are allowed here.</summary>
public interface IMetricSink
{
    void Put(string account, string region, IReadOnlyList<MetricPoint> points);
}

/// <summary>Puts one event on a bus as an AWS service source. No caller authorisation is applied.</summary>
public interface IEventSink
{
    void Put(string account, string region, string bus, string source, string detailType, string detailJson, IReadOnlyList<string> resources, DateTimeOffset time);
}
