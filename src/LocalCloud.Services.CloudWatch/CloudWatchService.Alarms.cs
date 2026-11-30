using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.CloudWatch;

public sealed partial class CloudWatchService
{
    // ---- writing alarms ----------------------------------------------------------------------------------------------

    private static List<string> Actions(JsonObject j, string member)
    {
        var list = Cw.Strings(j, member);
        if (list.Count > CwLimits.MaxActions) throw Cw.Invalid($"The collection {member} must not have a size greater than {CwLimits.MaxActions}.");
        foreach (var a in list)
            if (!a.StartsWith("arn:", StringComparison.Ordinal) || a.Length > 1024) throw Cw.Invalid($"The action {a} in {member} is not a valid ARN.");
        return list;
    }

    private static Dictionary<string, string> ReadTags(JsonObject j, string member, Dictionary<string, string>? current = null)
    {
        var tags = new Dictionary<string, string>(current ?? [], StringComparer.Ordinal);
        if (j.Array(member) is not { } list) return tags;
        foreach (var node in list)
        {
            var t = node as JsonObject ?? throw Cw.Invalid("A tag must be an object.");
            var key = Cw.Text(t, "Key", 1, 128);
            var value = Cw.Str(t, "Value") ?? "";
            if (value.Length > 256) throw Cw.Invalid("A tag value is limited to 256 characters.");
            if (key.StartsWith("aws:", StringComparison.OrdinalIgnoreCase)) throw Cw.Invalid("Tag keys cannot start with aws:.");
            tags[key] = value;
        }
        if (tags.Count > CwLimits.MaxTags) throw Cw.Limit($"A resource can have at most {CwLimits.MaxTags} tags.");
        return tags;
    }

    private JsonObject PutMetricAlarm(AwsContext c, JsonObject j)
    {
        var name = Cw.Text(j, "AlarmName");
        c.Authorize("cloudwatch:PutMetricAlarm", AlarmArn(c.AccountId, c.Region, name));
        var a = new AlarmDoc
        {
            Name = name, Description = Cw.Str(j, "AlarmDescription") ?? "", ActionsEnabled = Cw.Flag(j, "ActionsEnabled") ?? true,
            OkActions = Actions(j, "OKActions"), AlarmActions = Actions(j, "AlarmActions"), InsufficientActions = Actions(j, "InsufficientDataActions"),
            Comparison = Cw.Str(j, "ComparisonOperator") ?? throw Cw.Missing("ComparisonOperator"),
            EvaluationPeriods = Cw.Int(j, "EvaluationPeriods", 1, 100_000) ?? throw Cw.Missing("EvaluationPeriods"),
            TreatMissingData = Cw.Str(j, "TreatMissingData") ?? "missing", LowSample = Cw.Str(j, "EvaluateLowSampleCountPercentile"),
        };
        if (Cw.Str(j, "AlarmDescription") is { Length: > 1024 }) throw Cw.Invalid("AlarmDescription must be at most 1024 characters.");
        if (!CwLimits.Comparisons.Contains(a.Comparison))
            throw a.Comparison is "LessThanLowerOrGreaterThanUpperThreshold" or "LessThanLowerThreshold" or "GreaterThanUpperThreshold"
                ? AwsException.NotBuilt("monitoring", "anomaly detection alarms") : Cw.Invalid($"The ComparisonOperator {a.Comparison} is not valid.");
        if (!CwLimits.Missing.Contains(a.TreatMissingData)) throw Cw.Invalid("TreatMissingData must be breaching, notBreaching, ignore or missing.");
        if (a.LowSample is not null and not ("evaluate" or "ignore")) throw Cw.Invalid("EvaluateLowSampleCountPercentile must be evaluate or ignore.");
        if (Cw.Str(j, "ThresholdMetricId") is not null) throw AwsException.NotBuilt("monitoring", "ThresholdMetricId");
        a.Threshold = Cw.Num(j, "Threshold") ?? throw Cw.Missing("Threshold");
        a.DatapointsToAlarm = Cw.Int(j, "DatapointsToAlarm", 1, 100_000) ?? a.EvaluationPeriods;
        if (a.DatapointsToAlarm > a.EvaluationPeriods) throw Cw.Invalid("DatapointsToAlarm must be less than or equal to EvaluationPeriods.");

        if (j.Array("Metrics") is { } metrics)
        {
            if (Cw.Str(j, "MetricName") is not null || Cw.Str(j, "Namespace") is not null || Cw.Str(j, "Statistic") is not null || Cw.Str(j, "ExtendedStatistic") is not null || j.Array("Dimensions") is not null)
                throw Cw.Combination("Metrics cannot be combined with MetricName, Namespace, Statistic, ExtendedStatistic or Dimensions.");
            var queries = ReadQueries(new JsonObject { ["Metrics"] = metrics.DeepClone() }, "Metrics");
            var returned = queries.Where(q => q.ReturnData).ToList();
            if (returned.Count != 1) throw Cw.Invalid("Exactly one metric query must have ReturnData set to true.");
            a.MetricsJson = metrics.ToJsonString();
            var byId = queries.ToDictionary(q => q.Id, StringComparer.Ordinal);
            a.Period = ReturnedPeriod(returned[0], byId, 0);
            a.Unit = null;
        }
        else
        {
            a.Namespace = CheckNamespace(Cw.Text(j, "Namespace"));
            a.MetricName = Cw.Text(j, "MetricName");
            a.Dimensions = Cw.Dimensions(j);
            a.Period = Cw.Int(j, "Period", 1, int.MaxValue) ?? throw Cw.Missing("Period");
            MetricQuery.CheckPeriod(a.Period);
            a.Statistic = Cw.Str(j, "Statistic");
            a.ExtendedStatistic = Cw.Str(j, "ExtendedStatistic");
            if (a.Statistic is null == a.ExtendedStatistic is null) throw Cw.Combination("Exactly one of Statistic and ExtendedStatistic must be specified.");
            if (a.Statistic is not null && !CwLimits.Statistics.Contains(a.Statistic)) throw Cw.Invalid($"The Statistic {a.Statistic} is not valid.");
            if (a.ExtendedStatistic is not null) Statistic.Parse(a.ExtendedStatistic);
            a.Unit = Cw.Str(j, "Unit");
            if (a.Unit is not null && !CwLimits.Units.Contains(a.Unit)) throw Cw.Invalid($"The Unit {a.Unit} is not valid.");
        }
        var window = (long)a.Period * a.EvaluationPeriods;
        if (a.Period >= 60 ? window > 7L * 86_400 : window > 3600) throw Cw.Invalid("The Period times EvaluationPeriods exceeds the longest window an alarm can look back over.");
        var tags = ReadTags(j, "Tags");
        var now = c.Now.ToUnixTimeMilliseconds();
        var created = false;
        Db(c).Write(s =>
        {
            var old = s.Get<AlarmDoc>("alarm", name);
            if (old is { Composite: true }) throw Cw.Invalid($"A composite alarm named {name} already exists.");
            if (old is not null)
            {
                a.State = old.State; a.StateReason = old.StateReason; a.StateReasonData = old.StateReasonData; a.StateUpdated = old.StateUpdated;
                a.StateTransitioned = old.StateTransitioned; a.Tags = ReadTags(j, "Tags", old.Tags);
            }
            else
            {
                a.State = "INSUFFICIENT_DATA"; a.StateReason = "Unchecked: Initial alarm creation"; a.StateUpdated = now; a.StateTransitioned = now; a.Tags = tags;
                created = true;
            }
            a.ConfigUpdated = now;
            s.Put("alarm", name, a);
            History(s, name, "MetricAlarm", now, "ConfigurationUpdate", created ? $"Alarm \"{name}\" created" : $"Alarm \"{name}\" updated",
                new JsonObject { ["version"] = "1.0", ["type"] = created ? "Create" : "Update", ["updatedAlarm"] = Describe(c.AccountId, c.Region, a) });
        });
        return new JsonObject();
    }

    private static int ReturnedPeriod(DataQuery q, Dictionary<string, DataQuery> byId, int depth)
    {
        if (q.Period is { } p) return p;
        if (depth > 40 || q.Expression is null) return 60;
        var first = MetricExpression.Parse(q.Expression).References.Select(r => byId.GetValueOrDefault(r)).FirstOrDefault(x => x is not null);
        return first is null ? 60 : ReturnedPeriod(first, byId, depth + 1);
    }

    private JsonObject PutCompositeAlarm(AwsContext c, JsonObject j)
    {
        var name = Cw.Text(j, "AlarmName");
        c.Authorize("cloudwatch:PutCompositeAlarm", AlarmArn(c.AccountId, c.Region, name));
        if (j.ContainsKey("ActionsSuppressor") && j["ActionsSuppressor"] is not null) throw AwsException.NotBuilt("monitoring", "ActionsSuppressor");
        var rule = Cw.Text(j, "AlarmRule", 1, 10_240);
        var parsed = AlarmRule.Parse(rule);
        var a = new AlarmDoc
        {
            Name = name, Composite = true, Rule = rule, Description = Cw.Str(j, "AlarmDescription") ?? "", ActionsEnabled = Cw.Flag(j, "ActionsEnabled") ?? true,
            OkActions = Actions(j, "OKActions"), AlarmActions = Actions(j, "AlarmActions"), InsufficientActions = Actions(j, "InsufficientDataActions"),
        };
        var tags = ReadTags(j, "Tags");
        var now = c.Now.ToUnixTimeMilliseconds();
        var created = false;
        Db(c).Write(s =>
        {
            if (parsed.References.Contains(name)) throw Cw.Invalid("A composite alarm cannot refer to itself.");
            foreach (var r in parsed.References)
                if (s.Get<AlarmDoc>("alarm", r) is null) throw Cw.Invalid($"The alarm {r} named in the AlarmRule does not exist.");
            var old = s.Get<AlarmDoc>("alarm", name);
            if (old is { Composite: false }) throw Cw.Invalid($"A metric alarm named {name} already exists.");
            if (Reaches(s, parsed.References, name, 0)) throw Cw.Invalid("The AlarmRule would make a composite alarm depend on itself.");
            if (old is not null)
            {
                a.State = old.State; a.StateReason = old.StateReason; a.StateReasonData = old.StateReasonData; a.StateUpdated = old.StateUpdated;
                a.StateTransitioned = old.StateTransitioned; a.Tags = ReadTags(j, "Tags", old.Tags);
            }
            else
            {
                a.StateReason = "Unchecked: Initial alarm creation"; a.StateUpdated = now; a.StateTransitioned = now; a.Tags = tags; created = true;
            }
            a.ConfigUpdated = now;
            s.Put("alarm", name, a);
            History(s, name, "CompositeAlarm", now, "ConfigurationUpdate", created ? $"Alarm \"{name}\" created" : $"Alarm \"{name}\" updated",
                new JsonObject { ["version"] = "1.0", ["type"] = created ? "Create" : "Update", ["updatedAlarm"] = Describe(c.AccountId, c.Region, a) });
        });
        return new JsonObject();
    }

    private static bool Reaches(ServiceStore.Session s, IEnumerable<string> names, string target, int depth)
    {
        if (depth > 50) return true;
        foreach (var n in names)
        {
            if (n == target) return true;
            if (s.Get<AlarmDoc>("alarm", n) is { Composite: true } child && Reaches(s, AlarmRule.Parse(child.Rule).References, target, depth + 1)) return true;
        }
        return false;
    }

    // ---- reading alarms ----------------------------------------------------------------------------------------------

    private static JsonObject Describe(string account, string region, AlarmDoc a)
    {
        var o = new JsonObject
        {
            ["AlarmName"] = a.Name, ["AlarmArn"] = AlarmArn(account, region, a.Name), ["AlarmDescription"] = a.Description,
            ["AlarmConfigurationUpdatedTimestamp"] = Cw.Seconds(a.ConfigUpdated), ["ActionsEnabled"] = a.ActionsEnabled,
            ["OKActions"] = Cw.StringArray(a.OkActions), ["AlarmActions"] = Cw.StringArray(a.AlarmActions), ["InsufficientDataActions"] = Cw.StringArray(a.InsufficientActions),
            ["StateValue"] = a.State, ["StateReason"] = a.StateReason, ["StateUpdatedTimestamp"] = Cw.Seconds(a.StateUpdated),
            ["StateTransitionedTimestamp"] = Cw.Seconds(a.StateTransitioned),
        };
        if (a.StateReasonData is not null) o["StateReasonData"] = a.StateReasonData;
        if (a.Composite) { o["AlarmRule"] = a.Rule; return o; }
        o["EvaluationPeriods"] = a.EvaluationPeriods; o["DatapointsToAlarm"] = a.DatapointsToAlarm; o["Threshold"] = a.Threshold;
        o["ComparisonOperator"] = a.Comparison; o["TreatMissingData"] = a.TreatMissingData;
        if (a.LowSample is not null) o["EvaluateLowSampleCountPercentile"] = a.LowSample;
        if (a.MetricsJson is not null) { o["Metrics"] = JsonNode.Parse(a.MetricsJson); return o; }
        o["Namespace"] = a.Namespace; o["MetricName"] = a.MetricName; o["Dimensions"] = Cw.DimensionArray(a.Dimensions); o["Period"] = a.Period;
        if (a.Statistic is not null) o["Statistic"] = a.Statistic;
        if (a.ExtendedStatistic is not null) o["ExtendedStatistic"] = a.ExtendedStatistic;
        if (a.Unit is not null) o["Unit"] = a.Unit;
        return o;
    }

    private static JsonObject Split(string account, string region, IEnumerable<AlarmDoc> page, string? next)
    {
        var list = page.ToList();
        var result = new JsonObject
        {
            ["MetricAlarms"] = new JsonArray(list.Where(a => !a.Composite).Select(a => (JsonNode)Describe(account, region, a)).ToArray()),
            ["CompositeAlarms"] = new JsonArray(list.Where(a => a.Composite).Select(a => (JsonNode)Describe(account, region, a)).ToArray()),
        };
        if (next is not null) result["NextToken"] = Cw.Token(next);
        return result;
    }

    private JsonObject DescribeAlarms(AwsContext c, JsonObject j)
    {
        c.Authorize("cloudwatch:DescribeAlarms", "*");
        var names = Cw.Strings(j, "AlarmNames");
        if (names.Count > 100) throw Cw.Invalid("The collection AlarmNames must not have a size greater than 100.");
        var prefix = Cw.Str(j, "AlarmNamePrefix");
        if (prefix is not null && names.Count > 0) throw Cw.Combination("AlarmNames and AlarmNamePrefix cannot be used together.");
        var types = Cw.Strings(j, "AlarmTypes");
        if (types.Any(t => t is not ("MetricAlarm" or "CompositeAlarm"))) throw Cw.Invalid("AlarmTypes holds MetricAlarm and CompositeAlarm.");
        var state = Cw.Str(j, "StateValue");
        if (state is not null and not ("OK" or "ALARM" or "INSUFFICIENT_DATA")) throw Cw.Invalid("StateValue must be OK, ALARM or INSUFFICIENT_DATA.");
        var actionPrefix = Cw.Str(j, "ActionPrefix");
        var limit = Cw.Int(j, "MaxRecords", 1, 100) ?? 50;
        if (Cw.Str(j, "ChildrenOfAlarmName") is not null || Cw.Str(j, "ParentsOfAlarmName") is not null) throw AwsException.NotBuilt("monitoring", "DescribeAlarms parent and child filters");
        var token = Cw.Untoken(Cw.Str(j, "NextToken"));
        var all = Db(c).Read(s => s.List<AlarmDoc>("alarm"));
        var filtered = all.Where(a => (names.Count == 0 || names.Contains(a.Name)) && (prefix is null || a.Name.StartsWith(prefix, StringComparison.Ordinal))
            && (types.Count == 0 || types.Contains(a.Composite ? "CompositeAlarm" : "MetricAlarm")) && (state is null || a.State == state)
            && (actionPrefix is null || a.OkActions.Concat(a.AlarmActions).Concat(a.InsufficientActions).Any(x => x.StartsWith(actionPrefix, StringComparison.Ordinal))))
            .OrderBy(a => a.Name, StringComparer.Ordinal);
        var page = Cw.Page(filtered, a => a.Name, token.Length == 0 ? null : token, limit, out var next);
        return Split(c.AccountId, c.Region, page, next);
    }

    private JsonObject DescribeAlarmsForMetric(AwsContext c, JsonObject j)
    {
        c.Authorize("cloudwatch:DescribeAlarmsForMetric", "*");
        var ns = Cw.Text(j, "Namespace");
        var name = Cw.Text(j, "MetricName");
        var dims = j.Array("Dimensions") is null ? null : Cw.Dimensions(j);
        var stat = Cw.Str(j, "Statistic");
        var extended = Cw.Str(j, "ExtendedStatistic");
        var period = Cw.Int(j, "Period", 1, int.MaxValue);
        var unit = Cw.Str(j, "Unit");
        var all = Db(c).Read(s => s.List<AlarmDoc>("alarm"));
        var found = all.Where(a => !a.Composite && a.MetricsJson is null && a.Namespace == ns && a.MetricName == name
            && (dims is null || a.Dimensions.Count == dims.Count && dims.All(d => a.Dimensions.TryGetValue(d.Key, out var v) && v == d.Value))
            && (stat is null || a.Statistic == stat) && (extended is null || a.ExtendedStatistic == extended) && (period is null || a.Period == period) && (unit is null || a.Unit == unit))
            .OrderBy(a => a.Name, StringComparer.Ordinal);
        return new JsonObject { ["MetricAlarms"] = new JsonArray(found.Select(a => (JsonNode)Describe(c.AccountId, c.Region, a)).ToArray()) };
    }

    private JsonObject DescribeAlarmHistory(AwsContext c, JsonObject j)
    {
        c.Authorize("cloudwatch:DescribeAlarmHistory", "*");
        var name = Cw.Str(j, "AlarmName");
        var types = Cw.Strings(j, "AlarmTypes");
        var item = Cw.Str(j, "HistoryItemType");
        if (item is not null and not ("ConfigurationUpdate" or "StateUpdate" or "Action")) throw Cw.Invalid("HistoryItemType must be ConfigurationUpdate, StateUpdate or Action.");
        var from = Cw.Time(j, "StartDate");
        var to = Cw.Time(j, "EndDate");
        var limit = Cw.Int(j, "MaxRecords", 1, 100) ?? 100;
        var scan = Cw.Str(j, "ScanBy") ?? "TimestampDescending";
        if (scan is not ("TimestampDescending" or "TimestampAscending")) throw Cw.Invalid("ScanBy must be TimestampDescending or TimestampAscending.");
        var tokenText = Cw.Untoken(Cw.Str(j, "NextToken"));
        var skip = 0;
        if (tokenText.Length > 0 && (!int.TryParse(tokenText, out skip) || skip < 0)) throw Cw.BadToken();
        var rows = Db(c).Read(s => s.Query(
            "SELECT alarm, kind, ts, type, summary, data FROM history WHERE ($a IS NULL OR alarm=$a) AND ($t IS NULL OR type=$t) AND ($f IS NULL OR ts>=$f) AND ($e IS NULL OR ts<=$e) ORDER BY ts " + (scan == "TimestampAscending" ? "ASC" : "DESC") + ", id " + (scan == "TimestampAscending" ? "ASC" : "DESC") + " LIMIT $l OFFSET $o",
            r => (Alarm: r.GetString(0), Kind: r.GetString(1), Ts: r.GetInt64(2), Type: r.GetString(3), Summary: r.GetString(4), Data: r.GetString(5)),
            ("$a", name), ("$t", item), ("$f", from), ("$e", to), ("$l", limit + 1), ("$o", skip)));
        var filtered = rows.Where(r => types.Count == 0 || types.Contains(r.Kind)).ToList();
        var more = filtered.Count > limit;
        var result = new JsonObject
        {
            ["AlarmHistoryItems"] = new JsonArray(filtered.Take(limit).Select(r => (JsonNode)new JsonObject
            {
                ["AlarmName"] = r.Alarm, ["AlarmType"] = r.Kind, ["Timestamp"] = Cw.Seconds(r.Ts), ["HistoryItemType"] = r.Type, ["HistorySummary"] = r.Summary, ["HistoryData"] = r.Data,
            }).ToArray()),
        };
        if (more) result["NextToken"] = Cw.Token((skip + limit).ToString(CultureInfo.InvariantCulture));
        return result;
    }

    // ---- changing alarms ---------------------------------------------------------------------------------------------

    private JsonObject DeleteAlarms(AwsContext c, JsonObject j)
    {
        var names = Cw.Strings(j, "AlarmNames");
        if (names.Count is 0 or > 100) throw Cw.Invalid("The collection AlarmNames must have between 1 and 100 members.");
        foreach (var n in names) c.Authorize("cloudwatch:DeleteAlarms", AlarmArn(c.AccountId, c.Region, n));
        var now = c.Now.ToUnixTimeMilliseconds();
        Db(c).Write(s =>
        {
            var docs = new List<AlarmDoc>();
            foreach (var n in names.Distinct(StringComparer.Ordinal))
                docs.Add(s.Get<AlarmDoc>("alarm", n) ?? throw Cw.NotFound($"The alarm {n} does not exist."));
            var all = s.List<AlarmDoc>("alarm");
            foreach (var parent in all.Where(a => a.Composite && !names.Contains(a.Name)))
                foreach (var r in AlarmRule.Parse(parent.Rule).References)
                    if (names.Contains(r)) throw new AwsException("ConflictException", $"The alarm {r} cannot be deleted because composite alarm {parent.Name} refers to it.", 409);
            foreach (var d in docs)
            {
                s.Delete("alarm", d.Name);
                History(s, d.Name, d.Composite ? "CompositeAlarm" : "MetricAlarm", now, "ConfigurationUpdate", $"Alarm \"{d.Name}\" deleted",
                    new JsonObject { ["version"] = "1.0", ["type"] = "Delete", ["deletedAlarm"] = Describe(c.AccountId, c.Region, d) });
            }
        });
        return new JsonObject();
    }

    private JsonObject SetAlarmState(AwsContext c, JsonObject j)
    {
        var name = Cw.Text(j, "AlarmName");
        c.Authorize("cloudwatch:SetAlarmState", AlarmArn(c.AccountId, c.Region, name));
        var state = Cw.Str(j, "StateValue") ?? throw Cw.Missing("StateValue");
        if (state is not ("OK" or "ALARM" or "INSUFFICIENT_DATA")) throw Cw.Invalid("StateValue must be OK, ALARM or INSUFFICIENT_DATA.");
        var reason = Cw.Text(j, "StateReason", 1, 1023);
        var data = Cw.Str(j, "StateReasonData");
        if (data is not null)
        {
            if (data.Length > 4000) throw Cw.Invalid("StateReasonData must be at most 4000 characters.");
            try { using var _ = JsonDocument.Parse(data); }
            catch (JsonException) { throw new AwsException("InvalidFormat", "StateReasonData must be valid JSON."); }
        }
        var pending = new List<Pending>();
        Db(c).Write(s =>
        {
            var a = s.Get<AlarmDoc>("alarm", name) ?? throw Cw.NotFound($"Alarm {name} does not exist.");
            Transition(s, c.AccountId, c.Region, a, state, reason, data, c.Now.ToUnixTimeMilliseconds(), pending, manual: true);
        });
        RunActions(c.AccountId, c.Region, pending);
        return new JsonObject();
    }

    private JsonObject EnableAlarmActions(AwsContext c, JsonObject j) => ToggleActions(c, j, true);

    private JsonObject DisableAlarmActions(AwsContext c, JsonObject j) => ToggleActions(c, j, false);

    private JsonObject ToggleActions(AwsContext c, JsonObject j, bool enabled)
    {
        var names = Cw.Strings(j, "AlarmNames");
        if (names.Count is 0 or > 100) throw Cw.Invalid("The collection AlarmNames must have between 1 and 100 members.");
        foreach (var n in names) c.Authorize(enabled ? "cloudwatch:EnableAlarmActions" : "cloudwatch:DisableAlarmActions", AlarmArn(c.AccountId, c.Region, n));
        Db(c).Write(s =>
        {
            foreach (var n in names)
                if (s.Get<AlarmDoc>("alarm", n) is { } a) { a.ActionsEnabled = enabled; s.Put("alarm", n, a); }
        });
        return new JsonObject();
    }

    // ---- tags --------------------------------------------------------------------------------------------------------

    private static string AlarmOf(AwsContext c, string arn)
    {
        var parts = arn.Split(':', 7);
        if (parts.Length < 7 || parts[2] != "cloudwatch" || parts[5] != "alarm" || parts[4] != c.AccountId || parts[3] != c.Region)
            throw new AwsException("ResourceNotFoundException", $"The resource {arn} does not exist.", 404);
        return parts[6];
    }

    private JsonObject TagResource(AwsContext c, JsonObject j)
    {
        var arn = Cw.Text(j, "ResourceARN", 1, 1024);
        c.Authorize("cloudwatch:TagResource", arn);
        var name = AlarmOf(c, arn);
        Db(c).Write(s =>
        {
            var a = s.Get<AlarmDoc>("alarm", name) ?? throw new AwsException("ResourceNotFoundException", $"The resource {arn} does not exist.", 404);
            a.Tags = ReadTags(j, "Tags", a.Tags);
            s.Put("alarm", name, a);
        });
        return new JsonObject();
    }

    private JsonObject UntagResource(AwsContext c, JsonObject j)
    {
        var arn = Cw.Text(j, "ResourceARN", 1, 1024);
        c.Authorize("cloudwatch:UntagResource", arn);
        var name = AlarmOf(c, arn);
        var keys = Cw.Strings(j, "TagKeys");
        Db(c).Write(s =>
        {
            var a = s.Get<AlarmDoc>("alarm", name) ?? throw new AwsException("ResourceNotFoundException", $"The resource {arn} does not exist.", 404);
            foreach (var k in keys) a.Tags.Remove(k);
            s.Put("alarm", name, a);
        });
        return new JsonObject();
    }

    private JsonObject ListTagsForResource(AwsContext c, JsonObject j)
    {
        var arn = Cw.Text(j, "ResourceARN", 1, 1024);
        c.Authorize("cloudwatch:ListTagsForResource", arn);
        var name = AlarmOf(c, arn);
        var tags = Db(c).Read(s => s.Get<AlarmDoc>("alarm", name)?.Tags) ?? throw new AwsException("ResourceNotFoundException", $"The resource {arn} does not exist.", 404);
        return new JsonObject { ["Tags"] = new JsonArray(tags.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => (JsonNode)new JsonObject { ["Key"] = t.Key, ["Value"] = t.Value }).ToArray()) };
    }

    // ---- history and actions -----------------------------------------------------------------------------------------

    private static void History(ServiceStore.Session s, string alarm, string kind, long ts, string type, string summary, JsonNode data) =>
        s.Run("INSERT INTO history(alarm,kind,ts,type,summary,data) VALUES($a,$k,$t,$y,$s,$d)", ("$a", alarm), ("$k", kind), ("$t", ts), ("$y", type), ("$s", summary), ("$d", data.ToJsonString(Wire.Options)));

    private sealed record Pending(AlarmDoc Alarm, string OldState, string Action, long At);

    /// <summary>Moves one alarm to a state, records history and queues its actions. Nothing happens when the state is the same.</summary>
    private static void Transition(ServiceStore.Session s, string account, string region, AlarmDoc a, string state, string reason, string? data, long now, List<Pending> pending, bool manual)
    {
        var old = a.State;
        var same = old == state;
        if (same && !manual)
        {
            if (a.StateReason != reason) { a.StateReason = reason; a.StateReasonData = data; s.Put("alarm", a.Name, a); }
            return;
        }
        a.State = state; a.StateReason = reason; a.StateReasonData = data; a.StateUpdated = now;
        if (!same) a.StateTransitioned = now;
        s.Put("alarm", a.Name, a);
        var oldNode = new JsonObject { ["stateValue"] = old };
        var newNode = new JsonObject { ["stateValue"] = state, ["stateReason"] = reason };
        if (data is not null) newNode["stateReasonData"] = JsonNode.Parse(data);
        History(s, a.Name, a.Composite ? "CompositeAlarm" : "MetricAlarm", now, "StateUpdate", $"Alarm updated from {old} to {state}",
            new JsonObject { ["version"] = "1.0", ["oldState"] = oldNode, ["newState"] = newNode });
        if (same || !a.ActionsEnabled) return;
        var list = state switch { "ALARM" => a.AlarmActions, "OK" => a.OkActions, _ => a.InsufficientActions };
        foreach (var action in list.Distinct(StringComparer.Ordinal)) pending.Add(new Pending(a, old, action, now));
    }

    private void RunActions(string account, string region, List<Pending> pending)
    {
        foreach (var p in pending)
        {
            var a = p.Alarm;
            var arn = AlarmArn(account, region, a.Name);
            var message = new JsonObject
            {
                ["AlarmName"] = a.Name, ["AlarmDescription"] = a.Description, ["AWSAccountId"] = account, ["AlarmConfigurationUpdatedTimestamp"] = Cw.Iso(a.ConfigUpdated),
                ["NewStateValue"] = a.State, ["NewStateReason"] = a.StateReason, ["StateChangeTime"] = Cw.Iso(p.At), ["Region"] = region, ["AlarmArn"] = arn, ["OldStateValue"] = p.OldState,
            };
            if (!a.Composite)
                message["Trigger"] = new JsonObject
                {
                    ["MetricName"] = a.MetricName, ["Namespace"] = a.Namespace, ["Statistic"] = a.Statistic, ["Period"] = a.Period, ["EvaluationPeriods"] = a.EvaluationPeriods,
                    ["ComparisonOperator"] = a.Comparison, ["Threshold"] = a.Threshold, ["TreatMissingData"] = a.TreatMissingData, ["Dimensions"] = Cw.DimensionArray(a.Dimensions),
                };
            string state, summary;
            try
            {
                _engine.Targets.SendAsync(new TargetDispatcher.Delivery { TargetArn = p.Action, SourceArn = arn, SourceService = "cloudwatch", Payload = message.ToJsonString(Wire.Options) })
                    .GetAwaiter().GetResult();
                state = "Succeeded"; summary = $"Successfully executed action {p.Action}";
            }
            catch (Exception e) when (e is AwsException or HttpRequestException or InvalidOperationException)
            {
                state = "Failed"; summary = $"Failed to execute action {p.Action}. Received error: \"{e.Message}\"";
            }
            Db(account, region).Write(s => History(s, a.Name, a.Composite ? "CompositeAlarm" : "MetricAlarm", p.At, "Action", summary,
                new JsonObject { ["actionState"] = state, ["notificationResource"] = p.Action, ["stateUpdateTimestamp"] = p.At, ["publishedMessage"] = message.ToJsonString(Wire.Options), ["version"] = "1.0" }));
        }
    }

    // ---- evaluation --------------------------------------------------------------------------------------------------

    private enum Slot { Missing, Good, Breach }

    private bool Breaches(AlarmDoc a, double v) => a.Comparison switch
    {
        "GreaterThanThreshold" => v > a.Threshold,
        "GreaterThanOrEqualToThreshold" => v >= a.Threshold,
        "LessThanThreshold" => v < a.Threshold,
        _ => v <= a.Threshold,
    };

    private static string Operator(string comparison, bool breach) => comparison switch
    {
        "GreaterThanThreshold" => breach ? "greater than" : "not greater than",
        "GreaterThanOrEqualToThreshold" => breach ? "greater than or equal to" : "not greater than or equal to",
        "LessThanThreshold" => breach ? "less than" : "not less than",
        _ => breach ? "less than or equal to" : "not less than or equal to",
    };

    /// <summary>Evaluates every alarm that is due (or all of them) and acts on the changes. Returns the number of state changes.</summary>
    public int Evaluate(bool force)
    {
        var changes = 0;
        var now = _engine.Clock.Now.ToUnixTimeMilliseconds();
        foreach (var (account, region) in _engine.Stores.Locations("monitoring"))
        {
            var store = Db(account, region);
            var alarms = store.Read(s => s.List<AlarmDoc>("alarm"));
            var pending = new List<Pending>();
            foreach (var a in alarms.Where(a => !a.Composite))
            {
                var interval = Math.Min(a.Period, 60) * 1000L;
                if (!force && Math.Abs(now - a.LastEvaluation) < interval) continue;
                var (state, reason, data) = ComputeMetricAlarm(store, a, now);
                store.Write(s =>
                {
                    var live = s.Get<AlarmDoc>("alarm", a.Name);
                    if (live is null || live.Composite) return;
                    live.LastEvaluation = now;
                    if (state is null) { s.Put("alarm", live.Name, live); return; }
                    var before = live.State;
                    Transition(s, account, region, live, state, reason, data, now, pending, manual: false);
                    s.Put("alarm", live.Name, live);
                    if (live.State != before) changes++;
                });
            }
            // Composite alarms read the states the metric alarms just reached. A rule can read another composite, so repeat until stable.
            for (var pass = 0; pass < 6; pass++)
            {
                var moved = false;
                store.Write(s =>
                {
                    var all = s.List<AlarmDoc>("alarm");
                    var states = all.ToDictionary(x => x.Name, x => x.State, StringComparer.Ordinal);
                    foreach (var comp in all.Where(x => x.Composite))
                    {
                        var rule = AlarmRule.Parse(comp.Rule);
                        var refs = rule.References.Select(r => states.GetValueOrDefault(r)).ToList();
                        string next, why;
                        if (refs.Count > 0 && refs.All(r => r is null or "INSUFFICIENT_DATA") && !rule.Evaluate(n => states.GetValueOrDefault(n)))
                        {
                            next = "INSUFFICIENT_DATA"; why = "Insufficient Data: every alarm named in the rule has no data.";
                        }
                        else if (rule.Evaluate(n => states.GetValueOrDefault(n)))
                        {
                            next = "ALARM"; why = $"arn:aws:cloudwatch:{region}:{account}:alarm:{comp.Name} evaluated to ALARM: the rule {comp.Rule} is true.";
                        }
                        else
                        {
                            next = "OK"; why = $"The rule {comp.Rule} is false.";
                        }
                        var before = comp.State;
                        Transition(s, account, region, comp, next, why, null, now, pending, manual: false);
                        if (comp.State != before) { states[comp.Name] = comp.State; moved = true; changes++; }
                    }
                });
                if (!moved) break;
            }
            RunActions(account, region, pending);
        }
        return changes;
    }

    private (string? State, string Reason, string? Data) ComputeMetricAlarm(ServiceStore store, AlarmDoc a, long now)
    {
        var step = MetricQuery.PeriodMs(a.Period);
        var lastSlot = now / step * step;
        var first = lastSlot - (a.EvaluationPeriods - 1) * step;
        var end = lastSlot + step;
        SortedDictionary<long, double> points;
        Dictionary<long, double> counts = [];
        if (a.MetricsJson is not null)
        {
            var queries = ReadQueries(new JsonObject { ["Metrics"] = JsonNode.Parse(a.MetricsJson) }, "Metrics");
            var returned = queries.First(q => q.ReturnData);
            points = RunQueries(store, queries, first, end, now)[returned.Id].Points;
        }
        else
        {
            var stat = Statistic.Parse(a.Statistic ?? a.ExtendedStatistic!);
            var rows = store.Read(s => MetricQuery.Fetch(s, a.Namespace!, a.MetricName!, Cw.Canonical(a.Dimensions), first, end, a.Unit));
            points = MetricQuery.Series(rows, first, end, a.Period, stat, now);
            if (a.ExtendedStatistic is not null && a.LowSample == "ignore")
                counts = MetricQuery.Series(rows, first, end, a.Period, Statistic.Parse("SampleCount"), now).ToDictionary(p => p.Key, p => p.Value);
        }
        var slots = new List<(long Time, Slot State, double? Value)>();
        for (var i = 0; i < a.EvaluationPeriods; i++)
        {
            var t = first + i * step;
            if (!points.TryGetValue(t, out var v) || a.LowSample == "ignore" && a.ExtendedStatistic is not null && counts.GetValueOrDefault(t) < 10) { slots.Add((t, Slot.Missing, null)); continue; }
            slots.Add((t, Breaches(a, v) ? Slot.Breach : Slot.Good, v));
        }
        var treat = a.TreatMissingData;
        var breaching = slots.Count(x => x.State == Slot.Breach) + (treat == "breaching" ? slots.Count(x => x.State == Slot.Missing) : 0);
        var good = slots.Count(x => x.State == Slot.Good) + (treat == "notBreaching" ? slots.Count(x => x.State == Slot.Missing) : 0);
        var m = a.DatapointsToAlarm;
        var n = a.EvaluationPeriods;
        string? state;
        if (breaching >= m) state = "ALARM";
        else if (good >= n - m + 1) state = "OK";
        else state = treat == "ignore" ? null : "INSUFFICIENT_DATA";
        if (treat == "missing" && slots.All(x => x.State == Slot.Missing)) state = "INSUFFICIENT_DATA";
        if (treat == "ignore" && slots.All(x => x.State == Slot.Missing)) state = null;
        var shown = slots.Where(x => x.Value is not null).ToList();
        string reason;
        if (state is "ALARM" or "OK")
        {
            var isBreach = state == "ALARM";
            var picked = shown.Where(x => isBreach ? x.State == Slot.Breach : x.State == Slot.Good).ToList();
            var list = string.Join(", ", shown.Select(x => $"{x.Value!.Value.ToString("0.0###", CultureInfo.InvariantCulture)} ({DateTimeOffset.FromUnixTimeMilliseconds(x.Time).UtcDateTime:dd/MM/yy HH:mm:ss})"));
            reason = $"Threshold Crossed: {picked.Count} out of the last {n} datapoint{(n == 1 ? "" : "s")} [{list}] {(picked.Count == 1 ? "was" : "were")} {Operator(a.Comparison, isBreach)} the threshold ({a.Threshold.ToString("0.0###", CultureInfo.InvariantCulture)}) (minimum {m} datapoint{(m == 1 ? "" : "s")} for {(isBreach ? "OK -> ALARM" : "ALARM -> OK")} transition).";
        }
        else reason = $"Insufficient Data: {slots.Count(x => x.State == Slot.Missing)} datapoint{(slots.Count(x => x.State == Slot.Missing) == 1 ? "" : "s")} {(slots.Count(x => x.State == Slot.Missing) == 1 ? "was" : "were")} unknown.";
        var data = new JsonObject
        {
            ["version"] = "1.0", ["queryDate"] = Cw.Iso(now), ["startDate"] = Cw.Iso(first), ["statistic"] = a.Statistic ?? a.ExtendedStatistic, ["period"] = a.Period,
            ["recentDatapoints"] = new JsonArray(shown.Select(x => (JsonNode)JsonValue.Create(x.Value!.Value)).ToArray()), ["threshold"] = a.Threshold,
        };
        return (state, reason, data.ToJsonString(Wire.Options));
    }
}
