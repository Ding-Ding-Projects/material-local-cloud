using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalCloud.Core;

namespace LocalCloud.Services.CloudWatch;

public sealed partial class CloudWatchService
{
    private sealed record Datum(string Name, Dictionary<string, string> Dimensions, long Ts, string Unit, double Count, double Sum, double Min, double Max, List<(double Value, double Count)>? Samples, int Resolution);

    // ---- PutMetricData -----------------------------------------------------------------------------------------------

    private JsonObject PutMetricData(AwsContext c, JsonObject j)
    {
        var ns = CheckNamespace(Cw.Text(j, "Namespace"));
        if (ns.StartsWith("AWS/", StringComparison.Ordinal)) throw Cw.Invalid($"The value {ns} for parameter Namespace is invalid. Reserved names cannot be used.");
        c.Authorize("cloudwatch:PutMetricData", "*", conditions: [("cloudwatch:namespace", ns)]);
        if (j.Object("EntityMetricData") is not null || j.Array("EntityMetricData") is not null) throw AwsException.NotBuilt("monitoring", "PutMetricData with EntityMetricData");
        var list = j.Array("MetricData") ?? throw Cw.Missing("MetricData");
        if (list.Count == 0) throw Cw.Missing("MetricData");
        if (list.Count > CwLimits.MaxMetricData) throw Cw.Invalid($"The collection MetricData must not have a size greater than {CwLimits.MaxMetricData}.");
        var now = c.Now.ToUnixTimeMilliseconds();
        var data = new List<Datum>();
        for (var i = 0; i < list.Count; i++) data.Add(ReadDatum(list[i] as JsonObject ?? throw Cw.Invalid("Each metric datum must be an object."), i + 1, now));
        Db(c).Write(s => { foreach (var d in data) Store(s, ns, d, now); });
        return new JsonObject();
    }

    private static Datum ReadDatum(JsonObject d, int index, long now)
    {
        var where = $"MetricData.member.{index}";
        var name = Cw.Text(d, "MetricName");
        var dims = Cw.Dimensions(d);
        var ts = Cw.Time(d, "Timestamp") ?? now;
        if (ts < now - CwLimits.PastLimitMs || ts > now + CwLimits.FutureLimitMs)
            throw Cw.Invalid($"The parameter {where}.Timestamp must specify a time within the past two weeks and no more than two hours into the future.");
        var unit = Cw.Str(d, "Unit") ?? "None";
        if (!CwLimits.Units.Contains(unit)) throw Cw.Invalid($"The parameter {where}.Unit must be a valid unit, not {unit}.");
        var resolution = Cw.Int(d, "StorageResolution", 1, 60) ?? 60;
        if (resolution is not (1 or 60)) throw Cw.Invalid($"The parameter {where}.StorageResolution must be 1 or 60.");
        var hasValue = d.ContainsKey("Value") && d["Value"] is not null;
        var hasValues = d.Array("Values") is not null;
        var hasStats = d.Object("StatisticValues") is not null;
        if (hasValue && (hasValues || hasStats) || hasValues && hasStats) throw Cw.Combination($"The parameters {where}.Value, Values and StatisticValues cannot be combined.");
        if (!hasValue && !hasValues && !hasStats) throw Cw.Combination($"At least one of the parameters {where}.Value, Values or StatisticValues must be specified.");
        if (hasValue)
        {
            var v = CheckValue(Cw.Num(d, "Value")!.Value, where + ".Value");
            return new Datum(name, dims, ts, unit, 1, v, v, v, [(v, 1)], resolution);
        }
        if (hasStats)
        {
            var s = d.Object("StatisticValues")!;
            var count = Cw.Num(s, "SampleCount") ?? throw Cw.Missing(where + ".StatisticValues.SampleCount");
            var sum = CheckValue(Cw.Num(s, "Sum") ?? throw Cw.Missing(where + ".StatisticValues.Sum"), where + ".StatisticValues.Sum");
            var min = CheckValue(Cw.Num(s, "Minimum") ?? throw Cw.Missing(where + ".StatisticValues.Minimum"), where + ".StatisticValues.Minimum");
            var max = CheckValue(Cw.Num(s, "Maximum") ?? throw Cw.Missing(where + ".StatisticValues.Maximum"), where + ".StatisticValues.Maximum");
            if (count <= 0 || !double.IsFinite(count)) throw Cw.Invalid($"The parameter {where}.StatisticValues.SampleCount must be greater than 0.");
            if (min > max) throw Cw.Invalid($"The parameter {where}.StatisticValues.Minimum must be less than or equal to Maximum.");
            if (sum < min * count - 1e-9 * Math.Abs(min * count) || sum > max * count + 1e-9 * Math.Abs(max * count))
                throw Cw.Invalid($"The parameter {where}.StatisticValues.Sum must lie between Minimum and Maximum times SampleCount.");
            return new Datum(name, dims, ts, unit, count, sum, min, max, null, resolution);
        }
        var values = d.Array("Values")!;
        var counts = d.Array("Counts");
        if (values.Count == 0 || values.Count > CwLimits.MaxValues) throw Cw.Invalid($"The collection {where}.Values must have between 1 and {CwLimits.MaxValues} members.");
        if (counts is not null && counts.Count != values.Count) throw Cw.Invalid($"The collections {where}.Values and Counts must have the same size.");
        var samples = new List<(double, double)>();
        for (var i = 0; i < values.Count; i++)
        {
            var v = CheckValue(values[i].AsDouble() ?? throw Cw.Invalid($"{where}.Values must hold numbers."), where + ".Values");
            var n = counts is null ? 1 : counts[i].AsDouble() ?? throw Cw.Invalid($"{where}.Counts must hold numbers.");
            if (n < 0 || !double.IsFinite(n)) throw Cw.Invalid($"The parameter {where}.Counts must not be negative.");
            if (n > 0) samples.Add((v, n));
        }
        if (samples.Count == 0) throw Cw.Invalid($"The parameter {where}.Counts must hold at least one count above zero.");
        var total = samples.Sum(p => p.Item2);
        return new Datum(name, dims, ts, unit, total, samples.Sum(p => p.Item1 * p.Item2), samples.Min(p => p.Item1), samples.Max(p => p.Item1), samples, resolution);
    }

    private static double CheckValue(double v, string where)
    {
        if (!double.IsFinite(v) || Math.Abs(v) > CwLimits.MaxValue || v != 0 && Math.Abs(v) < CwLimits.MinValue)
            throw Cw.Invalid($"The parameter {where} must be in the range {CwLimits.MinValue:e6} to {CwLimits.MaxValue:e6}.");
        return v;
    }

    private static void Store(ServiceStore.Session s, string ns, Datum d, long now)
    {
        var dim = Cw.Canonical(d.Dimensions);
        s.Run("INSERT INTO datums(ns,name,dim,ts,cnt,sum,min,max,unit,samples,res) VALUES($n,$m,$d,$t,$c,$s,$lo,$hi,$u,$smp,$r)",
            ("$n", ns), ("$m", d.Name), ("$d", dim), ("$t", d.Ts), ("$c", d.Count), ("$s", d.Sum), ("$lo", d.Min), ("$hi", d.Max), ("$u", d.Unit),
            ("$smp", d.Samples is null ? null : MetricQuery.WriteSamples(d.Samples)), ("$r", d.Resolution));
        s.Run("INSERT INTO metrics VALUES($n,$m,$d,$j,$u) ON CONFLICT(ns,name,dim) DO UPDATE SET updated=MAX(updated, excluded.updated)",
            ("$n", ns), ("$m", d.Name), ("$d", dim), ("$j", System.Text.Json.JsonSerializer.Serialize(d.Dimensions)), ("$u", d.Ts));
    }

    /// <summary>Puts samples as the engine. Reserved namespaces such as AWS/Lambda are allowed here.</summary>
    public void Put(string account, string region, IReadOnlyList<MetricPoint> points)
    {
        var now = _engine.Clock.Now.ToUnixTimeMilliseconds();
        Db(account, region).Write(s =>
        {
            foreach (var p in points)
            {
                if (!double.IsFinite(p.Value)) continue;
                var unit = CwLimits.Units.Contains(p.Unit) ? p.Unit : "None";
                var dims = p.Dimensions.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
                Store(s, p.Namespace, new Datum(p.Name, dims, p.Time.ToUnixTimeMilliseconds(), unit, 1, p.Value, p.Value, p.Value, [(p.Value, 1)], 60), now);
            }
        });
    }

    // ---- GetMetricStatistics -----------------------------------------------------------------------------------------

    private JsonObject GetMetricStatistics(AwsContext c, JsonObject j)
    {
        c.Authorize("cloudwatch:GetMetricStatistics", "*");
        var ns = Cw.Text(j, "Namespace");
        var name = Cw.Text(j, "MetricName");
        var dims = Cw.Dimensions(j);
        var start = Cw.Time(j, "StartTime") ?? throw Cw.Missing("StartTime");
        var end = Cw.Time(j, "EndTime") ?? throw Cw.Missing("EndTime");
        var period = Cw.Int(j, "Period", 1, int.MaxValue) ?? throw Cw.Missing("Period");
        MetricQuery.CheckPeriod(period);
        if (end <= start) throw Cw.Invalid("The parameter StartTime must be less than the parameter EndTime.");
        var unit = Cw.Str(j, "Unit");
        if (unit is not null && !CwLimits.Units.Contains(unit)) throw Cw.Invalid($"The parameter Unit must be a valid unit, not {unit}.");
        var basic = Cw.Strings(j, "Statistics");
        var extended = Cw.Strings(j, "ExtendedStatistics");
        if (basic.Count == 0 && extended.Count == 0) throw Cw.Combination("The parameter Statistics or ExtendedStatistics must be specified.");
        if (basic.Count > 0 && extended.Count > 0) throw Cw.Combination("The parameters Statistics and ExtendedStatistics cannot be combined.");
        if (basic.Count > 5 || extended.Count > 10) throw Cw.Invalid("Too many statistics were requested.");
        var stats = basic.Concat(extended).Distinct(StringComparer.Ordinal).Select(Statistic.Parse).ToList();
        if (basic.Any(b => !CwLimits.Statistics.Contains(b))) throw Cw.Invalid("Statistics holds only SampleCount, Average, Sum, Minimum and Maximum.");
        if (extended.Any(e => CwLimits.Statistics.Contains(e))) throw Cw.Invalid("ExtendedStatistics holds percentiles and trimmed means.");
        var step = MetricQuery.PeriodMs(period);
        var alignedStart = period >= 60 ? start / 60_000 * 60_000 : start / 1000 * 1000;
        var slots = (end - alignedStart + step - 1) / step;
        if (slots > CwLimits.MaxDatapoints)
            throw Cw.Combination($"You have requested up to {slots} datapoints, which exceeds the limit of {CwLimits.MaxDatapoints}. You may reduce the datapoints requested by increasing Period, or decreasing the time range.");
        var now = c.Now.ToUnixTimeMilliseconds();
        var rows = Db(c).Read(s => MetricQuery.Fetch(s, ns, name, Cw.Canonical(dims), alignedStart, end, unit));
        var points = new List<(long Slot, string Unit, JsonObject Item)>();
        foreach (var byUnit in rows.GroupBy(r => r.Unit))
        {
            var unitRows = byUnit.ToList();
            var perStat = stats.ToDictionary(s => s.Name, s => MetricQuery.Series(unitRows, alignedStart, end, period, s, now));
            foreach (var slot in perStat.Values.SelectMany(p => p.Keys).Distinct().Order())
            {
                var item = new JsonObject { ["Timestamp"] = Cw.Seconds(slot) };
                var extra = new JsonObject();
                foreach (var s in stats)
                {
                    if (!perStat[s.Name].TryGetValue(slot, out var value)) continue;
                    if (s.IsBasic) item[s.Name] = value; else extra[s.Name] = value;
                }
                if (extra.Count > 0) item["ExtendedStatistics"] = extra;
                item["Unit"] = byUnit.Key;
                points.Add((slot, byUnit.Key, item));
            }
        }
        return new JsonObject
        {
            ["Label"] = name,
            ["Datapoints"] = new JsonArray(points.OrderBy(p => p.Slot).ThenBy(p => p.Unit, StringComparer.Ordinal).Select(p => (JsonNode)p.Item).ToArray()),
        };
    }

    // ---- GetMetricData -----------------------------------------------------------------------------------------------

    private sealed class DataQuery
    {
        public string Id = "";
        public string? Label;
        public bool ReturnData = true;
        public string? Namespace, MetricName, Stat, Unit, Expression;
        public Dictionary<string, string> Dimensions = new();
        public int? Period;
        public bool IsStat => Expression is null;
    }

    private static readonly Regex QueryId = new("^[a-z][a-zA-Z0-9_]*$", RegexOptions.Compiled);

    private static List<DataQuery> ReadQueries(JsonObject j, string member)
    {
        var list = j.Array(member) ?? throw Cw.Missing(member);
        if (list.Count == 0 || list.Count > CwLimits.MaxQueries) throw Cw.Invalid($"The collection {member} must have between 1 and {CwLimits.MaxQueries} members.");
        var queries = new List<DataQuery>();
        foreach (var node in list)
        {
            var q = node as JsonObject ?? throw Cw.Invalid("A metric data query must be an object.");
            var item = new DataQuery { Id = Cw.Text(q, "Id"), Label = Cw.Str(q, "Label"), ReturnData = Cw.Flag(q, "ReturnData") ?? true, Period = Cw.Int(q, "Period", 1, int.MaxValue) };
            if (!QueryId.IsMatch(item.Id)) throw Cw.Invalid($"The query id {item.Id} must start with a lower case letter and hold letters, digits and underscores.");
            if (queries.Any(x => x.Id == item.Id)) throw Cw.Invalid($"The query id {item.Id} is used twice.");
            var stat = q.Object("MetricStat");
            var expression = Cw.Str(q, "Expression");
            if (stat is not null && expression is not null || stat is null && expression is null) throw Cw.Combination($"The query {item.Id} must hold exactly one of MetricStat and Expression.");
            if (stat is not null)
            {
                var metric = stat.Object("Metric") ?? throw Cw.Missing("MetricStat.Metric");
                item.Namespace = Cw.Text(metric, "Namespace");
                item.MetricName = Cw.Text(metric, "MetricName");
                item.Dimensions = Cw.Dimensions(metric);
                item.Period = Cw.Int(stat, "Period", 1, int.MaxValue) ?? throw Cw.Missing("MetricStat.Period");
                MetricQuery.CheckPeriod(item.Period.Value);
                item.Stat = Cw.Text(stat, "Stat");
                Statistic.Parse(item.Stat);
                item.Unit = Cw.Str(stat, "Unit");
                if (item.Unit is not null && !CwLimits.Units.Contains(item.Unit)) throw Cw.Invalid($"The unit {item.Unit} is not valid.");
            }
            else
            {
                item.Expression = expression;
                if (item.Period is { } p) MetricQuery.CheckPeriod(p);
                if (expression!.TrimStart().StartsWith("SEARCH", StringComparison.OrdinalIgnoreCase)) throw AwsException.NotBuilt("monitoring", "SEARCH expressions");
            }
            queries.Add(item);
        }
        return queries;
    }

    /// <summary>Evaluates the queries over a window and returns the series of every query, by id.</summary>
    private Dictionary<string, Series> RunQueries(ServiceStore store, List<DataQuery> queries, long start, long end, long now)
    {
        var results = new Dictionary<string, Series>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var byId = queries.ToDictionary(q => q.Id, StringComparer.Ordinal);
        int PeriodOf(DataQuery q, int depth = 0)
        {
            if (q.Period is { } p) return p;
            if (depth > 40 || q.Expression is null) return 60;
            var first = MetricExpression.Parse(q.Expression).References.Select(r => byId.GetValueOrDefault(r)).FirstOrDefault(x => x is not null);
            return first is null ? 60 : PeriodOf(first, depth + 1);
        }
        Series Compute(DataQuery q)
        {
            if (results.TryGetValue(q.Id, out var done)) return done;
            if (!visiting.Add(q.Id)) throw Cw.Invalid($"The query {q.Id} refers to itself.");
            var period = PeriodOf(q);
            var step = MetricQuery.PeriodMs(period);
            var alignedStart = start / step * step;
            Series series;
            if (q.IsStat)
            {
                var rows = store.Read(s => MetricQuery.Fetch(s, q.Namespace!, q.MetricName!, Cw.Canonical(q.Dimensions), alignedStart, end, q.Unit));
                series = new Series(q.Id, q.Label ?? q.MetricName!, MetricQuery.Series(rows, alignedStart, end, period, Statistic.Parse(q.Stat!), now));
            }
            else
            {
                var context = new MathContext
                {
                    PeriodSeconds = period, SlotStartMs = alignedStart, EndMs = end,
                    Resolve = id => byId.TryGetValue(id, out var other) ? new SeriesSet([Compute(other)], false) : throw Cw.Invalid($"The expression refers to {id}, which is not a query id."),
                    Metrics = filter => queries.Where(x => x.IsStat && (filter is null || x.Id.Contains(filter, StringComparison.Ordinal))).Select(Compute).ToList(),
                };
                var value = MetricExpression.Parse(q.Expression!).Evaluate(context);
                if (value is not SeriesSet { IsArray: false } one) throw Cw.Invalid($"The expression of {q.Id} must produce a single time series.");
                series = new Series(q.Id, q.Label ?? (one.Items[0].Label.Length == 0 ? q.Id : one.Items[0].Label), one.Items[0].Points);
            }
            visiting.Remove(q.Id);
            return results[q.Id] = series;
        }
        foreach (var q in queries) Compute(q);
        return results;
    }

    private JsonObject GetMetricData(AwsContext c, JsonObject j)
    {
        c.Authorize("cloudwatch:GetMetricData", "*");
        var queries = ReadQueries(j, "MetricDataQueries");
        var start = Cw.Time(j, "StartTime") ?? throw Cw.Missing("StartTime");
        var end = Cw.Time(j, "EndTime") ?? throw Cw.Missing("EndTime");
        if (end <= start) throw Cw.Invalid("The parameter StartTime must be less than the parameter EndTime.");
        var max = Cw.Int(j, "MaxDatapoints", 1, 100_800) ?? 100_800;
        var scan = Cw.Str(j, "ScanBy") ?? "TimestampDescending";
        if (scan is not ("TimestampDescending" or "TimestampAscending")) throw Cw.Invalid("ScanBy must be TimestampDescending or TimestampAscending.");
        var tokenText = Cw.Untoken(Cw.Str(j, "NextToken"));
        var skip = 0;
        if (tokenText.Length > 0 && (!int.TryParse(tokenText, out skip) || skip < 0)) throw Cw.BadToken();
        var now = c.Now.ToUnixTimeMilliseconds();
        var results = RunQueries(Db(c), queries, start, end, now);
        var output = new JsonArray();
        var budget = max;
        var seen = 0;
        var partial = false;
        foreach (var q in queries.Where(q => q.ReturnData))
        {
            var series = results[q.Id];
            var points = scan == "TimestampAscending" ? series.Points.ToList() : series.Points.Reverse().ToList();
            var take = new List<KeyValuePair<long, double>>();
            foreach (var p in points)
            {
                if (seen++ < skip) continue;
                if (budget == 0) { partial = true; break; }
                take.Add(p);
                budget--;
            }
            output.Add(new JsonObject
            {
                ["Id"] = q.Id, ["Label"] = series.Label,
                ["Timestamps"] = new JsonArray(take.Select(p => (JsonNode)JsonValue.Create(Cw.Seconds(p.Key))).ToArray()),
                ["Values"] = new JsonArray(take.Select(p => (JsonNode)JsonValue.Create(p.Value)).ToArray()),
                ["StatusCode"] = partial ? "PartialData" : "Complete",
                ["Messages"] = new JsonArray(),
            });
            if (partial) break;
        }
        var result = new JsonObject { ["MetricDataResults"] = output, ["Messages"] = new JsonArray() };
        if (partial) result["NextToken"] = Cw.Token((skip + max).ToString());
        return result;
    }

    // ---- ListMetrics -------------------------------------------------------------------------------------------------

    private JsonObject ListMetrics(AwsContext c, JsonObject j)
    {
        c.Authorize("cloudwatch:ListMetrics", "*");
        var ns = Cw.Str(j, "Namespace");
        var name = Cw.Str(j, "MetricName");
        var filters = new List<(string Name, string? Value)>();
        if (j.Array("Dimensions") is { } list)
        {
            if (list.Count > 10) throw Cw.Invalid("The collection Dimensions must not have a size greater than 10.");
            foreach (var node in list)
            {
                var f = node as JsonObject ?? throw Cw.Invalid("A dimension filter must be an object.");
                filters.Add((Cw.Text(f, "Name"), Cw.Str(f, "Value")));
            }
        }
        if (Cw.Flag(j, "IncludeLinkedAccounts") == true || Cw.Str(j, "OwningAccount") is not null) throw AwsException.NotBuilt("monitoring", "ListMetrics across accounts");
        var recent = Cw.Str(j, "RecentlyActive");
        if (recent is not null and not "PT3H") throw Cw.Invalid("RecentlyActive must be PT3H.");
        var token = Cw.Untoken(Cw.Str(j, "NextToken"));
        var now = c.Now.ToUnixTimeMilliseconds();
        var window = recent is null ? CwLimits.ListWindowMs : 3L * 3_600_000;
        var found = Db(c).Read(s => s.Query("SELECT ns, name, dim, dims FROM metrics WHERE updated>=$u AND ($n IS NULL OR ns=$n) AND ($m IS NULL OR name=$m) ORDER BY ns, name, dim",
            r => (Ns: r.GetString(0), Name: r.GetString(1), Dim: r.GetString(2), Dims: Cw.Parse(r.GetString(2))), ("$u", now - window), ("$n", ns), ("$m", name)));
        var matching = found.Where(m => filters.All(f => m.Dims.TryGetValue(f.Name, out var v) && (f.Value is null || v == f.Value)));
        var page = Cw.Page(matching, m => m.Ns + '\0' + m.Name + '\0' + m.Dim, token.Length == 0 ? null : token, 500, out var next);
        var result = new JsonObject
        {
            ["Metrics"] = new JsonArray(page.Select(m => (JsonNode)new JsonObject { ["Namespace"] = m.Ns, ["MetricName"] = m.Name, ["Dimensions"] = Cw.DimensionArray(m.Dims) }).ToArray()),
        };
        if (next is not null) result["NextToken"] = Cw.Token(next);
        return result;
    }
}
