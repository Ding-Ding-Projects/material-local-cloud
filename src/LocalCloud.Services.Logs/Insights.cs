using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalCloud.Core;

namespace LocalCloud.Services.Logs;

public sealed record LogRecord(string Group, string Stream, long Timestamp, string Message, long Ingested);

public sealed record InsightsResult(List<List<(string Field, string Value)>> Rows, long Matched, long Scanned, long Bytes);

/// <summary>A subset of CloudWatch Logs Insights: fields, filter, parse, stats, sort, limit, dedup and display.</summary>
public static class Insights
{
    private const int MaxQueryLength = 10_000;
    private const int MaxCommands = 40;
    private static readonly TimeSpan RegexLimit = TimeSpan.FromMilliseconds(500);

    private static AwsException Malformed(string message) => new("MalformedQueryException", message);

    private sealed class Row
    {
        public Dictionary<string, object?> Values { get; } = new(StringComparer.Ordinal);
        public long Timestamp;
        public object? Get(string name) => Values.GetValueOrDefault(name);
    }

    public static string FormatTime(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);

    /// <summary>Checks only the syntax, so a bad query is refused before it is stored.</summary>
    public static void Validate(string query) => Run(query, [], 1);

    public static InsightsResult Run(string query, IEnumerable<LogRecord> records, int limit)
    {
        if (query.Length > MaxQueryLength) throw Malformed("The query is too long.");
        var commands = Split(query, '|').Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        if (commands.Count == 0) throw Malformed("The query is empty.");
        if (commands.Count > MaxCommands) throw Malformed("The query has too many commands.");
        var stages = commands.Select(Compile).ToList();

        var rows = new List<Row>();
        long scanned = 0, bytes = 0;
        foreach (var record in records)
        {
            scanned++;
            bytes += Encoding.UTF8.GetByteCount(record.Message);
            rows.Add(Load(record));
        }
        rows.Sort((a, b) => b.Timestamp.CompareTo(a.Timestamp));
        var state = new State { Rows = rows };
        var matched = scanned;
        foreach (var stage in stages)
        {
            stage(state);
            if (state.IsFilter) matched = state.Rows.Count;
        }
        var columns = state.Columns ?? ["@timestamp", "@message"];
        var output = state.Rows.Take(limit).Select(r =>
        {
            var line = columns.Select(c => (c, Show(r.Get(c)))).ToList();
            if (state.Columns is null || !state.Aggregated) line.Add(("@ptr", Show(r.Get("@ptr"))));
            return line;
        }).ToList();
        return new InsightsResult(output, matched, scanned, bytes);
    }

    private sealed class State
    {
        public List<Row> Rows = [];
        public List<string>? Columns;
        public bool Aggregated;
        public bool IsFilter;
    }

    private static Row Load(LogRecord record)
    {
        var row = new Row { Timestamp = record.Timestamp };
        row.Values["@timestamp"] = FormatTime(record.Timestamp);
        row.Values["@message"] = record.Message;
        row.Values["@logStream"] = record.Stream;
        row.Values["@log"] = record.Group;
        row.Values["@ingestionTime"] = FormatTime(record.Ingested);
        row.Values["@ptr"] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(record.Group + "/" + record.Stream + "/" + record.Timestamp.ToString(CultureInfo.InvariantCulture) + "/" + record.Ingested.ToString(CultureInfo.InvariantCulture) + "/" + record.Message)))[..40];
        if (record.Message.StartsWith('{'))
        {
            try
            {
                if (JsonNode.Parse(record.Message, documentOptions: new JsonDocumentOptions { MaxDepth = 16 }) is JsonObject o) Flatten(row, "", o, 0);
            }
            catch (JsonException) { }
        }
        return row;
    }

    private static void Flatten(Row row, string prefix, JsonNode? node, int count)
    {
        if (row.Values.Count > 1000) return;
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o) Flatten(row, prefix.Length == 0 ? k : prefix + "." + k, v, count + 1);
                break;
            case JsonArray a:
                for (var i = 0; i < a.Count && i < 100; i++) Flatten(row, prefix + "." + i.ToString(CultureInfo.InvariantCulture), a[i], count + 1);
                break;
            case JsonValue v when prefix.Length > 0:
                row.Values[prefix] = v.GetValueKind() switch
                {
                    JsonValueKind.Number => v.AsDouble(),
                    JsonValueKind.String => v.GetValue<string>(),
                    _ => v.ToJsonString().Trim('"'),
                };
                break;
        }
    }

    private static string Show(object? value) => value switch
    {
        null => "",
        double d => d.ToString("0.##########", CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    // ---- commands ----------------------------------------------------------------------------------------------------

    private static Action<State> Compile(string command)
    {
        var space = command.IndexOfAny([' ', '\t', '\n', '\r']);
        var verb = (space < 0 ? command : command[..space]).ToLowerInvariant();
        var rest = space < 0 ? "" : command[(space + 1)..].Trim();
        switch (verb)
        {
            case "fields": return Fields(rest);
            case "display": return Display(rest);
            case "filter":
                var test = new ExprParser(rest).ParseAll();
                return s => { s.Rows = s.Rows.Where(r => Truth(test(r))).ToList(); s.IsFilter = true; };
            case "parse": return Parse(rest);
            case "stats": return Stats(rest);
            case "sort": return Sort(rest);
            case "limit":
                if (!int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 1 || n > 10_000) throw Malformed("limit needs a number between 1 and 10000.");
                return s => { s.Rows = s.Rows.Take(n).ToList(); s.IsFilter = false; };
            case "dedup": return Dedup(rest);
            default: throw Malformed($"The command '{verb}' is not supported.");
        }
    }

    private static List<string> Names(string text)
    {
        var list = Split(text, ',').Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
        if (list.Count == 0) throw Malformed("A field list is empty.");
        return list;
    }

    private static Action<State> Fields(string text)
    {
        var items = Names(text).Select(n =>
        {
            var m = Regex.Match(n, @"^(.*?)\s+as\s+([A-Za-z_@][\w@.]*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var expr = new ExprParser(m.Success ? m.Groups[1].Value : n).ParseAll();
            return (Name: m.Success ? m.Groups[2].Value : n.Trim('`'), Expr: expr, Alias: m.Success);
        }).ToList();
        return s =>
        {
            foreach (var r in s.Rows)
                foreach (var item in items) if (item.Alias) r.Values[item.Name] = item.Expr(r);
            s.Columns = items.Select(i => i.Name).ToList();
            s.IsFilter = false;
        };
    }

    private static Action<State> Display(string text)
    {
        var names = Names(text).Select(n => n.Trim('`')).ToList();
        return s => { s.Columns = names; s.IsFilter = false; };
    }

    private static Action<State> Dedup(string text)
    {
        var names = Names(text).Select(n => n.Trim('`')).ToList();
        return s =>
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            s.Rows = s.Rows.Where(r => seen.Add(string.Join("\u001f", names.Select(n => Show(r.Get(n)))))).ToList();
            s.IsFilter = false;
        };
    }

    private static Action<State> Sort(string text)
    {
        var keys = Names(text).Select(n =>
        {
            var parts = n.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            var desc = false;
            if (parts.Length == 2)
            {
                if (parts[1].Equals("desc", StringComparison.OrdinalIgnoreCase)) desc = true;
                else if (!parts[1].Equals("asc", StringComparison.OrdinalIgnoreCase)) throw Malformed("sort direction must be asc or desc.");
            }
            else if (parts.Length != 1) throw Malformed("sort needs a field and an optional direction.");
            return (Field: parts[0].Trim('`'), Desc: desc);
        }).ToList();
        return s =>
        {
            IOrderedEnumerable<Row>? ordered = null;
            foreach (var (field, desc) in keys)
            {
                Func<Row, object?> key = r => r.Get(field);
                var comparer = Comparer<object?>.Create(CompareValues);
                ordered = ordered is null ? (desc ? s.Rows.OrderByDescending(key, comparer) : s.Rows.OrderBy(key, comparer))
                    : desc ? ordered.ThenByDescending(key, comparer) : ordered.ThenBy(key, comparer);
            }
            s.Rows = ordered!.ToList();
            s.IsFilter = false;
        };
    }

    private static Action<State> Parse(string text)
    {
        // parse [field] "glob" as a, b   |   parse [field] /regex/
        var m = Regex.Match(text, @"^(?:(?<field>[A-Za-z_@][\w@.]*)\s+)?(?:(?<glob>""(?:[^""\\]|\\.)*""|'(?:[^'\\]|\\.)*')|/(?<re>(?:[^/\\]|\\.)+)/)(?:\s+as\s+(?<names>.+))?$", RegexOptions.CultureInvariant | RegexOptions.Singleline);
        if (!m.Success) throw Malformed("parse needs a pattern.");
        var field = m.Groups["field"].Success ? m.Groups["field"].Value : "@message";
        if (m.Groups["re"].Success)
        {
            var regex = BuildRegex(m.Groups["re"].Value);
            var groups = regex.GetGroupNames().Where(g => !int.TryParse(g, out _)).ToList();
            if (groups.Count == 0) throw Malformed("A parse expression needs named groups.");
            return s =>
            {
                foreach (var r in s.Rows)
                {
                    var match = SafeMatch(regex, Show(r.Get(field)));
                    if (match is not { Success: true }) continue;
                    foreach (var g in groups) if (match.Groups[g].Success) r.Values[g] = match.Groups[g].Value;
                }
                s.IsFilter = false;
            };
        }
        if (!m.Groups["names"].Success) throw Malformed("A glob parse needs an as clause.");
        var literal = Unquote(m.Groups["glob"].Value);
        var aliases = Names(m.Groups["names"].Value);
        var parts = literal.Split('*');
        if (parts.Length - 1 != aliases.Count) throw Malformed("The number of * must equal the number of names.");
        var pattern = "^" + string.Join("(.*?)", parts.Select(Regex.Escape)) + "$";
        var glob = BuildRegex(pattern);
        return s =>
        {
            foreach (var r in s.Rows)
            {
                var match = SafeMatch(glob, Show(r.Get(field)));
                if (match is not { Success: true }) continue;
                for (var i = 0; i < aliases.Count; i++) r.Values[aliases[i]] = match.Groups[i + 1].Value;
            }
            s.IsFilter = false;
        };
    }

    private static Regex BuildRegex(string pattern)
    {
        if (pattern.Length > 1000) throw Malformed("A pattern is too long.");
        try { return new Regex(pattern, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, RegexLimit); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException) { throw Malformed("The pattern is not valid or uses a feature that is not supported."); }
    }

    private static Match? SafeMatch(Regex regex, string text)
    {
        try { return regex.Match(text); }
        catch (RegexMatchTimeoutException) { return null; }
    }

    private static string Unquote(string text)
    {
        var q = text[0];
        var sb = new StringBuilder();
        for (var i = 1; i < text.Length - 1; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length - 1) i++;
            sb.Append(text[i]);
        }
        return sb.ToString();
    }

    // ---- stats -------------------------------------------------------------------------------------------------------

    private sealed record Aggregate(string Name, string Function, Func<Row, object?>? Arg, double Percentile);

    private static Action<State> Stats(string text)
    {
        var by = Regex.Match(text, @"\sby\s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var aggText = by.Success ? text[..by.Index] : text;
        var groupText = by.Success ? text[(by.Index + by.Length)..] : "";
        var aggregates = Names(aggText).Select(ParseAggregate).ToList();
        var groups = groupText.Length == 0 ? [] : Names(groupText).Select(g =>
        {
            var bin = Regex.Match(g, @"^bin\(\s*(\d+)\s*(ms|s|m|h|d|w)?\s*\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (bin.Success)
            {
                var size = long.Parse(bin.Groups[1].Value, CultureInfo.InvariantCulture) * bin.Groups[2].Value.ToLowerInvariant() switch { "ms" => 1L, "s" => 1000L, "m" => 60_000L, "h" => 3_600_000L, "d" => 86_400_000L, "w" => 604_800_000L, _ => 1000L };
                if (size < 1) throw Malformed("A bin size must be positive.");
                return (Name: g.Replace(" ", ""), Key: (Func<Row, object?>)(r => FormatTime(r.Timestamp / size * size)), Sort: (Func<Row, long>)(r => r.Timestamp / size * size));
            }
            var name = g.Trim('`');
            return (Name: name, Key: (Func<Row, object?>)(r => r.Get(name)), Sort: (Func<Row, long>)(_ => 0));
        }).ToList();
        if (aggregates.Count == 0) throw Malformed("stats needs an aggregate.");
        return s =>
        {
            var buckets = new Dictionary<string, (List<object?> Key, List<Row> Rows)>(StringComparer.Ordinal);
            foreach (var r in s.Rows)
            {
                var key = groups.Select(g => g.Key(r)).ToList();
                var id = string.Join("\u001f", key.Select(Show));
                if (!buckets.TryGetValue(id, out var bucket)) buckets[id] = bucket = (key, []);
                bucket.Rows.Add(r);
            }
            if (groups.Count == 0 && buckets.Count == 0) buckets[""] = ([], []);
            var result = new List<Row>();
            foreach (var (_, (key, rows)) in buckets.OrderBy(b => b.Key, StringComparer.Ordinal))
            {
                var row = new Row { Timestamp = rows.Count > 0 ? rows.Max(r => r.Timestamp) : 0 };
                for (var i = 0; i < groups.Count; i++) row.Values[groups[i].Name] = key[i];
                foreach (var a in aggregates) row.Values[a.Name] = Compute(a, rows);
                result.Add(row);
            }
            s.Rows = result;
            s.Columns = groups.Select(g => g.Name).Concat(aggregates.Select(a => a.Name)).ToList();
            s.Aggregated = true;
            s.IsFilter = false;
        };
    }

    private static Aggregate ParseAggregate(string text)
    {
        var m = Regex.Match(text, @"^(?<fn>[A-Za-z_]+)\(\s*(?<arg>.*?)\s*\)(?:\s+as\s+(?<alias>[A-Za-z_@][\w@.]*))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
        if (!m.Success) throw Malformed($"'{text}' is not an aggregate.");
        var fn = m.Groups["fn"].Value.ToLowerInvariant();
        var arg = m.Groups["arg"].Value;
        double percentile = 0;
        if (fn == "pct")
        {
            var comma = arg.LastIndexOf(',');
            if (comma < 0 || !double.TryParse(arg[(comma + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out percentile) || percentile is < 0 or > 100) throw Malformed("pct needs a field and a percentile between 0 and 100.");
            arg = arg[..comma].Trim();
        }
        else if (fn is not ("count" or "count_distinct" or "sum" or "avg" or "min" or "max" or "earliest" or "latest")) throw Malformed($"The aggregate '{fn}' is not supported.");
        if (arg.Length == 0 && fn != "count") throw Malformed($"{fn} needs a field.");
        Func<Row, object?>? value = arg is "" or "*" ? null : new ExprParser(arg).ParseAll();
        return new Aggregate(m.Groups["alias"].Success ? m.Groups["alias"].Value : $"{fn}({text[(fn.Length + 1)..text.LastIndexOf(')')].Trim()})", fn, value, percentile);
    }

    private static object? Compute(Aggregate a, List<Row> rows)
    {
        if (a.Function == "count") return (double)(a.Arg is null ? rows.Count : rows.Count(r => a.Arg(r) is not null));
        var values = rows.Select(r => a.Arg!(r)).Where(v => v is not null).ToList();
        if (a.Function == "count_distinct") return (double)values.Select(Show).Distinct(StringComparer.Ordinal).Count();
        if (a.Function is "earliest") return rows.OrderBy(r => r.Timestamp).Select(r => a.Arg!(r)).FirstOrDefault(v => v is not null);
        if (a.Function is "latest") return rows.OrderByDescending(r => r.Timestamp).Select(r => a.Arg!(r)).FirstOrDefault(v => v is not null);
        var numbers = values.Select(v => v is double d ? d : double.TryParse(Show(v), NumberStyles.Float, CultureInfo.InvariantCulture, out var p) ? p : double.NaN).Where(d => !double.IsNaN(d)).ToList();
        if (numbers.Count == 0) return null;
        return a.Function switch
        {
            "sum" => numbers.Sum(),
            "avg" => numbers.Average(),
            "min" => numbers.Min(),
            "max" => numbers.Max(),
            "pct" => Percentile(numbers, a.Percentile),
            _ => null,
        };
    }

    private static double Percentile(List<double> values, double p)
    {
        values.Sort();
        var rank = (int)Math.Ceiling(p / 100d * values.Count);
        return values[Math.Clamp(rank - 1, 0, values.Count - 1)];
    }

    // ---- expressions -------------------------------------------------------------------------------------------------

    private static int CompareValues(object? a, object? b)
    {
        if (a is null || b is null) return a is null ? (b is null ? 0 : -1) : 1;
        if (TryNumber(a, out var x) && TryNumber(b, out var y)) return x.CompareTo(y);
        return string.CompareOrdinal(Show(a), Show(b));
    }

    private static bool TryNumber(object? v, out double d)
    {
        if (v is double dd) { d = dd; return true; }
        return double.TryParse(v as string, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
    }

    private static bool Truth(object? v) => v switch { null => false, bool b => b, double d => d != 0, string s => s.Length > 0, _ => true };

    private sealed class ExprParser(string text)
    {
        private int _i;
        private int _depth;

        public Func<Row, object?> ParseAll()
        {
            var expr = Or();
            Skip();
            if (_i < text.Length) throw Malformed($"Unexpected text near '{text[_i..Math.Min(text.Length, _i + 12)]}'.");
            return expr;
        }

        private void Skip() { while (_i < text.Length && char.IsWhiteSpace(text[_i])) _i++; }

        private bool Keyword(string word)
        {
            Skip();
            if (string.Compare(text, _i, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) != 0) return false;
            var end = _i + word.Length;
            if (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_')) return false;
            _i = end;
            return true;
        }

        private bool Symbol(string symbol)
        {
            Skip();
            if (string.CompareOrdinal(text, _i, symbol, 0, symbol.Length) != 0) return false;
            _i += symbol.Length;
            return true;
        }

        private Func<Row, object?> Or()
        {
            var left = And();
            while (Keyword("or")) { var l = left; var r = And(); left = row => Truth(l(row)) || Truth(r(row)); }
            return left;
        }

        private Func<Row, object?> And()
        {
            var left = Not();
            while (Keyword("and")) { var l = left; var r = Not(); left = row => Truth(l(row)) && Truth(r(row)); }
            return left;
        }

        private Func<Row, object?> Not()
        {
            if (Keyword("not")) { var inner = Not(); return row => !Truth(inner(row)); }
            return Comparison();
        }

        private Func<Row, object?> Comparison()
        {
            var left = Sum();
            Skip();
            var negate = false;
            var save = _i;
            if (Keyword("not")) negate = true;
            if (Keyword("like"))
            {
                Skip();
                if (_i < text.Length && text[_i] == '/')
                {
                    var end = _i + 1;
                    while (end < text.Length && text[end] != '/') { if (text[end] == '\\') end++; end++; }
                    if (end >= text.Length) throw Malformed("A regular expression is not closed.");
                    var regex = BuildRegex(text[(_i + 1)..end]);
                    _i = end + 1;
                    return row => (SafeMatch(regex, Show(left(row)))?.Success == true) != negate;
                }
                var literal = Sum();
                return row => Show(left(row)).Contains(Show(literal(row)), StringComparison.Ordinal) != negate;
            }
            if (Keyword("in"))
            {
                if (!Symbol("[")) throw Malformed("in needs a list in brackets.");
                var items = new List<Func<Row, object?>>();
                while (!Symbol("]"))
                {
                    if (items.Count > 0 && !Symbol(",")) throw Malformed("A list item is missing a comma.");
                    items.Add(Sum());
                    if (items.Count > 100) throw Malformed("A list is too long.");
                }
                return row => items.Any(i => CompareValues(left(row), i(row)) == 0) != negate;
            }
            if (negate) _i = save;
            foreach (var op in new[] { "!=", "<=", ">=", "=", "<", ">" })
            {
                if (!Symbol(op)) continue;
                var right = Sum();
                return row =>
                {
                    var a = left(row);
                    var b = right(row);
                    if (a is null || b is null) return op == "!=" && !(a is null && b is null);
                    var c = CompareValues(a, b);
                    return op switch { "=" => c == 0, "!=" => c != 0, "<" => c < 0, ">" => c > 0, "<=" => c <= 0, _ => c >= 0 };
                };
            }
            return left;
        }

        private Func<Row, object?> Sum()
        {
            var left = Product();
            while (true)
            {
                Skip();
                if (_i < text.Length && text[_i] is '+' or '-')
                {
                    var plus = text[_i++] == '+';
                    var l = left; var r = Product();
                    left = row => Arithmetic(l(row), r(row), plus ? (x, y) => x + y : (x, y) => x - y);
                }
                else return left;
            }
        }

        private Func<Row, object?> Product()
        {
            var left = Primary();
            while (true)
            {
                Skip();
                if (_i < text.Length && text[_i] is '*' or '/' or '%')
                {
                    var op = text[_i++];
                    var l = left; var r = Primary();
                    left = row => Arithmetic(l(row), r(row), op == '*' ? (x, y) => x * y : op == '/' ? (x, y) => y == 0 ? double.NaN : x / y : (x, y) => y == 0 ? double.NaN : x % y);
                }
                else return left;
            }
        }

        private static object? Arithmetic(object? a, object? b, Func<double, double, double> f)
        {
            if (!TryNumber(a, out var x) || !TryNumber(b, out var y)) return null;
            var r = f(x, y);
            return double.IsFinite(r) ? r : null;
        }

        private Func<Row, object?> Primary()
        {
            if (++_depth > 30) throw Malformed("The expression is nested too deeply.");
            try
            {
                Skip();
                if (_i >= text.Length) throw Malformed("An expression is incomplete.");
                var c = text[_i];
                if (c == '(') { _i++; var inner = Or(); if (!Symbol(")")) throw Malformed("A parenthesis is not closed."); return inner; }
                if (c is '"' or '\'')
                {
                    var end = _i + 1;
                    while (end < text.Length && text[end] != c) { if (text[end] == '\\') end++; end++; }
                    if (end >= text.Length) throw Malformed("A string is not closed.");
                    var literal = Unquote(text[_i..(end + 1)]);
                    _i = end + 1;
                    return _ => literal;
                }
                if (char.IsDigit(c) || c == '-')
                {
                    var start = _i++;
                    while (_i < text.Length && (char.IsDigit(text[_i]) || text[_i] is '.' or 'e' or 'E')) _i++;
                    if (!double.TryParse(text[start.._i], NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) throw Malformed("A number is not valid.");
                    return _ => number;
                }
                if (c == '`')
                {
                    var end = text.IndexOf('`', _i + 1);
                    if (end < 0) throw Malformed("A quoted name is not closed.");
                    var quoted = text[(_i + 1)..end];
                    _i = end + 1;
                    return row => row.Get(quoted);
                }
                var s = _i;
                while (_i < text.Length && (char.IsLetterOrDigit(text[_i]) || text[_i] is '_' or '@' or '.' or '-')) _i++;
                var name = text[s.._i];
                if (name.Length == 0) throw Malformed($"Unexpected character '{c}'.");
                Skip();
                if (_i < text.Length && text[_i] == '(')
                {
                    _i++;
                    var args = new List<Func<Row, object?>>();
                    while (!Symbol(")"))
                    {
                        if (args.Count > 0 && !Symbol(",")) throw Malformed("A function argument is missing a comma.");
                        args.Add(Or());
                        if (args.Count > 8) throw Malformed("A function has too many arguments.");
                    }
                    return Function(name.ToLowerInvariant(), args);
                }
                return row => row.Get(name);
            }
            finally { _depth--; }
        }

        private static Func<Row, object?> Function(string name, List<Func<Row, object?>> args)
        {
            void Need(int n) { if (args.Count != n) throw Malformed($"{name} needs {n} argument(s)."); }
            switch (name)
            {
                case "ispresent": Need(1); return row => args[0](row) is not null;
                case "strlen": Need(1); return row => args[0](row) is { } v ? (double)Show(v).Length : null;
                case "tolower": Need(1); return row => args[0](row) is { } v ? Show(v).ToLowerInvariant() : null;
                case "toupper": Need(1); return row => args[0](row) is { } v ? Show(v).ToUpperInvariant() : null;
                case "abs": Need(1); return row => TryNumber(args[0](row), out var d) ? Math.Abs(d) : null;
                case "ceil": Need(1); return row => TryNumber(args[0](row), out var d) ? Math.Ceiling(d) : null;
                case "floor": Need(1); return row => TryNumber(args[0](row), out var d) ? Math.Floor(d) : null;
                default: throw Malformed($"The function '{name}' is not supported.");
            }
        }
    }

    // Splits on a separator outside quotes, regular expressions, brackets and parentheses.
    private static List<string> Split(string text, char separator)
    {
        var parts = new List<string>();
        var depth = 0;
        char quote = '\0';
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                if (c == '\\') i++;
                else if (c == quote) quote = '\0';
                continue;
            }
            if (c is '"' or '\'' or '`') quote = c;
            else if (c == '/' && separator == '|' && IsRegexStart(text, i)) quote = '/';
            else if (c is '(' or '[') depth++;
            else if (c is ')' or ']') depth--;
            else if (c == separator && depth <= 0) { parts.Add(text[start..i]); start = i + 1; }
        }
        parts.Add(text[start..]);
        return parts;
    }

    private static bool IsRegexStart(string text, int i)
    {
        var j = i - 1;
        while (j >= 0 && char.IsWhiteSpace(text[j])) j--;
        if (j < 0) return false;
        var end = j + 1;
        while (j >= 0 && char.IsLetter(text[j])) j--;
        var word = text[(j + 1)..end].ToLowerInvariant();
        return word is "like" or "parse" or "message" or "field" || (j >= 0 && text[j] == '@') || text[end - 1] == '"' || (end - 1 >= 0 && text[end - 1] is '=' or '(');
    }
}
