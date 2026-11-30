using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LocalCloud.Core;

namespace LocalCloud.Services.CloudWatch;

/// <summary>One stored sample set: a single value, several values with counts, or a precomputed statistic set.</summary>
internal sealed record Row(long Ts, double Count, double Sum, double Min, double Max, string Unit, List<(double Value, double Count)>? Samples);

/// <summary>A statistic name and what it needs, such as p99 or tm90.</summary>
internal sealed partial record Statistic(string Name, string Kind, double Arg)
{
    [GeneratedRegex(@"^p(\d{1,2}(\.\d+)?|100)$")]
    private static partial Regex Percentile();

    [GeneratedRegex(@"^tm(\d{1,2}(\.\d+)?|100)$")]
    private static partial Regex Trimmed();

    public bool IsBasic => Kind == "basic";

    public static Statistic Parse(string name)
    {
        if (CwLimits.Statistics.Contains(name)) return new Statistic(name, "basic", 0);
        if (Percentile().Match(name) is { Success: true } p) return new Statistic(name, "p", double.Parse(p.Groups[1].Value, CultureInfo.InvariantCulture));
        if (Trimmed().Match(name) is { Success: true } t) return new Statistic(name, "tm", double.Parse(t.Groups[1].Value, CultureInfo.InvariantCulture));
        if (name == "IQM") return new Statistic(name, "iqm", 0);
        throw Cw.Invalid($"The statistic {name} is not valid or is not built in Material Local Cloud.");
    }

    /// <summary>The statistic over the rows of one period, or null when the period has nothing to say.</summary>
    public double? Compute(List<Row> rows)
    {
        if (rows.Count == 0) return null;
        switch (Name)
        {
            case "SampleCount": return rows.Sum(r => r.Count);
            case "Sum": return rows.Sum(r => r.Sum);
            case "Minimum": return rows.Min(r => r.Min);
            case "Maximum": return rows.Max(r => r.Max);
            case "Average":
                var n = rows.Sum(r => r.Count);
                return n == 0 ? null : rows.Sum(r => r.Sum) / n;
        }
        // The rest need the distribution, which a statistic set does not carry.
        var weighted = rows.Where(r => r.Samples is not null).SelectMany(r => r.Samples!).Where(s => s.Count > 0).OrderBy(s => s.Value).ToList();
        var total = weighted.Sum(s => s.Count);
        if (total <= 0) return null;
        switch (Kind)
        {
            case "p":
                var rank = Math.Max(1, Math.Ceiling(Arg / 100 * total));
                double seen = 0;
                foreach (var (value, count) in weighted)
                {
                    seen += count;
                    if (seen >= rank) return value;
                }
                return weighted[^1].Value;
            case "tm": return TrimmedMean(weighted, total, 0, Arg / 100 * total);
            default: return TrimmedMean(weighted, total, 0.25 * total, 0.75 * total);
        }
    }

    private static double? TrimmedMean(List<(double Value, double Count)> sorted, double total, double low, double high)
    {
        if (high <= low) return null;
        double cumulative = 0, sum = 0;
        foreach (var (value, count) in sorted)
        {
            var overlap = Math.Min(cumulative + count, high) - Math.Max(cumulative, low);
            if (overlap > 0) sum += value * overlap;
            cumulative += count;
        }
        return sum / (high - low);
    }
}

/// <summary>Reads stored samples and turns them into periods. Pure functions of the rows, the period and the clock.</summary>
internal static class MetricQuery
{
    public static long PeriodMs(int seconds) => seconds * 1000L;

    /// <summary>The finest period a sample of this age can still be asked for, by the storage roll-up.</summary>
    public static int FinestPeriod(long ageMs) => ageMs switch
    {
        <= 3L * 3_600_000 => 1,
        <= 15L * 86_400_000 => 60,
        <= 63L * 86_400_000 => 300,
        _ => 3600,
    };

    public static void CheckPeriod(int seconds)
    {
        if (seconds < 1) throw Cw.Invalid("The period must be at least 1 second.");
        if (seconds < 60 && seconds is not (1 or 5 or 10 or 20 or 30)) throw Cw.Invalid("A period under 60 seconds must be 1, 5, 10, 20 or 30.");
        if (seconds >= 60 && seconds % 60 != 0) throw Cw.Invalid("A period of 60 seconds or more must be a multiple of 60.");
    }

    public static List<Row> Fetch(ServiceStore.Session s, string ns, string name, string dim, long fromMs, long toMs, string? unit)
    {
        var sql = "SELECT ts, cnt, sum, min, max, unit, samples FROM datums WHERE ns=$n AND name=$m AND dim=$d AND ts>=$a AND ts<$b" + (unit is null ? "" : " AND unit=$u") + " ORDER BY ts, id";
        var args = new List<(string, object?)> { ("$n", ns), ("$m", name), ("$d", dim), ("$a", fromMs), ("$b", toMs) };
        if (unit is not null) args.Add(("$u", unit));
        return s.Query(sql, r => new Row(r.GetInt64(0), r.GetDouble(1), r.GetDouble(2), r.GetDouble(3), r.GetDouble(4), r.GetString(5), ReadSamples(r.IsDBNull(6) ? null : r.GetString(6))), [.. args]);
    }

    private static List<(double, double)>? ReadSamples(string? json)
    {
        if (json is null) return null;
        var list = new List<(double, double)>();
        using var doc = JsonDocument.Parse(json);
        foreach (var pair in doc.RootElement.EnumerateArray()) list.Add((pair[0].GetDouble(), pair[1].GetDouble()));
        return list;
    }

    public static string WriteSamples(IEnumerable<(double Value, double Count)> samples) =>
        "[" + string.Join(',', samples.Select(s => $"[{s.Value.ToString("R", CultureInfo.InvariantCulture)},{s.Count.ToString("R", CultureInfo.InvariantCulture)}]")) + "]";

    /// <summary>Groups rows into periods that start at <paramref name="start"/> and returns the statistic for each. Periods with no data are left out.</summary>
    public static SortedDictionary<long, double> Series(List<Row> rows, long start, long end, int periodSeconds, Statistic stat, long nowMs)
    {
        var step = PeriodMs(periodSeconds);
        var slots = new SortedDictionary<long, List<Row>>();
        foreach (var row in rows)
        {
            if (row.Ts < start || row.Ts >= end) continue;
            if (periodSeconds < FinestPeriod(nowMs - row.Ts)) continue;
            var slot = start + (row.Ts - start) / step * step;
            if (!slots.TryGetValue(slot, out var list)) slots[slot] = list = [];
            list.Add(row);
        }
        var result = new SortedDictionary<long, double>();
        foreach (var (slot, list) in slots)
            if (stat.Compute(list) is { } value && double.IsFinite(value)) result[slot] = value;
        return result;
    }
}
