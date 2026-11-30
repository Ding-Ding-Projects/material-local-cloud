using System.Globalization;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Logs;

public sealed partial class LogsService
{
    private JsonObject StartQuery(AwsContext c)
    {
        var j = c.Json;
        var names = new List<string>();
        if (j.Text("logGroupName") is { } single) names.Add(GroupName(j));
        foreach (var key in new[] { "logGroupNames", "logGroupIdentifiers" })
            if (j.Array(key) is { } array)
                foreach (var node in array)
                {
                    var value = node?.GetValue<string>() ?? throw Req.Invalid("A log group must be named.");
                    names.Add(CheckGroupName(value.StartsWith("arn:", StringComparison.Ordinal) ? GroupFromArn(value) : value));
                }
        names = names.Distinct(StringComparer.Ordinal).ToList();
        if (names.Count == 0) throw Req.Invalid("At least one log group is required.");
        if (names.Count > 50) throw Req.Invalid("A query can read at most 50 log groups.");
        var start = Req.Long(j, "startTime") ?? throw Req.Invalid("startTime is required.");
        var end = Req.Long(j, "endTime") ?? throw Req.Invalid("endTime is required.");
        if (end < start) throw Req.Invalid("endTime must not be before startTime.");
        var query = Req.Text(j, "queryString", 1, 10_000);
        var limit = Req.Int(j, "limit", 1, 10_000, 1000);
        Insights.Validate(query);
        foreach (var name in names) c.Authorize("logs:StartQuery", GroupArn(c.AccountId, c.Region, name) + ":*");

        var records = Db(c).Read(s =>
        {
            var list = new List<LogRecord>();
            foreach (var name in names)
            {
                LoadGroup(s, name);
                list.AddRange(s.Query("SELECT stream, ts, ingested, message FROM events WHERE grp=$g AND ts>=$a AND ts<$b LIMIT $n",
                    r => new LogRecord(name, r.GetString(0), r.GetInt64(1), r.GetString(3), r.GetInt64(2)),
                    ("$g", name), ("$a", start * 1000), ("$b", end * 1000 + 1000), ("$n", LogsLimits.MaxQueryRecords - list.Count)));
            }
            return list;
        });
        var result = Insights.Run(query, records, limit);
        var doc = new QueryDoc
        {
            Id = Guid.NewGuid().ToString(), Query = query, Groups = names, Start = start, End = end, Created = c.Now.ToUnixTimeMilliseconds(), Status = "Complete",
            Results = result.Rows.Select(r => r.Select(f => new[] { f.Field, f.Value }).ToList()).ToList(),
            Matched = result.Matched, Scanned = result.Scanned, Bytes = result.Bytes,
        };
        Db(c).Write(s => s.Put("query", doc.Id, doc));
        return new JsonObject { ["queryId"] = doc.Id };
    }

    private QueryDoc LoadQuery(AwsContext c, string action)
    {
        var id = Req.Text(c.Json, "queryId", 1, 256);
        c.Authorize(action, $"arn:aws:logs:{c.Region}:{c.AccountId}:log-group:*");
        return Db(c).Read(s => s.Get<QueryDoc>("query", id)) ?? throw Req.Missing("The specified query does not exist.");
    }

    private JsonObject GetQueryResults(AwsContext c)
    {
        var q = LoadQuery(c, "logs:GetQueryResults");
        return new JsonObject
        {
            ["results"] = Items(q.Results.Select(row => (JsonNode?)Items(row.Select(f => new JsonObject { ["field"] = f[0], ["value"] = f[1] })))),
            ["statistics"] = new JsonObject { ["recordsMatched"] = (double)q.Matched, ["recordsScanned"] = (double)q.Scanned, ["bytesScanned"] = (double)q.Bytes },
            ["status"] = q.Status,
        };
    }

    private JsonObject StopQuery(AwsContext c)
    {
        var q = LoadQuery(c, "logs:StopQuery");
        // Every query runs to completion when it starts, so there is never a running query to stop.
        return new JsonObject { ["success"] = q.Status is "Running" or "Scheduled" };
    }

    private JsonObject DescribeQueries(AwsContext c)
    {
        var j = c.Json;
        var group = j.Text("logGroupName") is null ? null : GroupName(j);
        var status = j.Text("status");
        if (status is not null && status is not ("Scheduled" or "Running" or "Complete" or "Failed" or "Cancelled" or "Timeout" or "Unknown"))
            throw Req.Invalid("status is not valid.");
        var max = Req.Int(j, "maxResults", 1, 1000, 1000);
        c.Authorize("logs:DescribeQueries", $"arn:aws:logs:{c.Region}:{c.AccountId}:log-group:*");
        var all = Db(c).Read(s => s.List<QueryDoc>("query"))
            .Where(q => (group is null || q.Groups.Contains(group)) && (status is null || q.Status == status))
            .OrderByDescending(q => q.Created).ThenBy(q => q.Id, StringComparer.Ordinal).ToList();
        var skip = j.Text("nextToken") is { } token && int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var offset) ? offset : 0;
        var page = all.Skip(skip).Take(max).ToList();
        var result = new JsonObject
        {
            ["queries"] = Items(page.Select(q => new JsonObject { ["queryId"] = q.Id, ["queryString"] = q.Query, ["status"] = q.Status, ["createTime"] = q.Created, ["logGroupName"] = q.Groups[0] })),
        };
        if (skip + max < all.Count) result["nextToken"] = (skip + max).ToString(CultureInfo.InvariantCulture);
        return result;
    }
}
