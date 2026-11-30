using System.Globalization;
using LocalCloud.Core;

namespace LocalCloud.Services.CloudWatch;

/// <summary>One time series: data points keyed by their start time in milliseconds.</summary>
public sealed record Series(string Id, string Label, SortedDictionary<long, double> Points);

public abstract record MathValue;
public sealed record Scalar(double X) : MathValue;

/// <summary>A single time series or an array of them. Aggregate functions treat the two differently.</summary>
public sealed record SeriesSet(List<Series> Items, bool IsArray) : MathValue;

/// <summary>What an expression needs from the query that runs it.</summary>
public sealed class MathContext
{
    public required Func<string, MathValue> Resolve { get; init; }
    public required Func<string?, List<Series>> Metrics { get; init; }
    public required int PeriodSeconds { get; init; }
    public required long SlotStartMs { get; init; }
    public required long EndMs { get; init; }
}

/// <summary>
/// The metric math subset: + - * / ^ comparisons, &amp;&amp;, ||, parentheses and the functions
/// SUM AVG MIN MAX METRICS IF FILL PERIOD RATE ABS CEIL FLOOR. Anything else is a validation error.
/// </summary>
public sealed class MetricExpression
{
    private const int MaxLength = 2000;
    private const int MaxDepth = 40;
    private readonly Node _root;

    private MetricExpression(Node root, HashSet<string> references) { _root = root; References = references; }

    /// <summary>Identifiers that name other queries.</summary>
    public IReadOnlySet<string> References { get; }

    public static MetricExpression Parse(string text)
    {
        if (text.Length is 0 or > MaxLength) throw Bad("The expression must be between 1 and 2000 characters.");
        var parser = new Parser(text);
        var root = parser.ParseAll();
        return new MetricExpression(root, parser.References);
    }

    public MathValue Evaluate(MathContext context) => _root.Eval(context, 0);

    private static AwsException Bad(string message) => new("InvalidParameterValueException", message);

    // ---- syntax tree -------------------------------------------------------------------------------------------------

    private abstract class Node { public abstract MathValue Eval(MathContext c, int depth); }

    private sealed class Number(double value) : Node { public override MathValue Eval(MathContext c, int depth) => new Scalar(value); }

    private sealed class Reference(string id) : Node
    {
        public override MathValue Eval(MathContext c, int depth) => depth > MaxDepth ? throw Bad("The expression is nested too deeply.") : c.Resolve(id);
    }

    private sealed class Negate(Node inner) : Node
    {
        public override MathValue Eval(MathContext c, int depth) => Map(inner.Eval(c, depth + 1), x => -x);
    }

    private sealed class Binary(string op, Node left, Node right) : Node
    {
        public override MathValue Eval(MathContext c, int depth)
        {
            if (depth > MaxDepth) throw Bad("The expression is nested too deeply.");
            return Combine(left.Eval(c, depth + 1), right.Eval(c, depth + 1), Operator(op));
        }
    }

    private sealed class Call(string name, List<Node> args, string? word) : Node
    {
        public override MathValue Eval(MathContext c, int depth)
        {
            if (depth > MaxDepth) throw Bad("The expression is nested too deeply.");
            var values = args.Select(a => a is Word or Text ? new Scalar(0) : a.Eval(c, depth + 1)).ToList();
            switch (name)
            {
                case "ABS": return Map(One(values), Math.Abs);
                case "CEIL": return Map(One(values), Math.Ceiling);
                case "FLOOR": return Map(One(values), Math.Floor);
                case "SUM": return Aggregate(One(values), v => v.Sum());
                case "AVG": return Aggregate(One(values), v => v.Average());
                case "MIN": return Aggregate(One(values), v => v.Min());
                case "MAX": return Aggregate(One(values), v => v.Max());
                case "PERIOD": One(values); return new Scalar(c.PeriodSeconds);
                case "RATE": return Rate(One(values));
                case "METRICS":
                    if (values.Count > 1) throw Bad("METRICS takes at most one argument.");
                    return new SeriesSet(c.Metrics(filter), true);
                case "IF":
                    if (values.Count != 3) throw Bad("IF needs three arguments.");
                    return If(values[0], values[1], values[2]);
                case "FILL":
                    if (args.Count != 2) throw Bad("FILL needs two arguments.");
                    return Fill(values[0], values[1], word, c);
                default: throw Bad($"The function {name} is not supported.");
            }
        }

        private string? filter => args.Count == 1 && args[0] is Text t ? t.Value : null;

        private MathValue One(List<MathValue> values) => values.Count == 1 ? values[0] : throw Bad($"{name} needs one argument.");
    }

    private sealed class Text(string value) : Node
    {
        public string Value => value;
        public override MathValue Eval(MathContext c, int depth) => new Scalar(0);
    }

    private sealed class Word(string word) : Node
    {
        public string Value => word;
        public override MathValue Eval(MathContext c, int depth) => throw Bad($"{word} can only be used as the second argument of FILL.");
    }

    // ---- evaluation --------------------------------------------------------------------------------------------------

    private static Func<double, double, double?> Operator(string op) => op switch
    {
        "+" => (a, b) => a + b,
        "-" => (a, b) => a - b,
        "*" => (a, b) => a * b,
        "/" => (a, b) => b == 0 ? null : a / b,
        "^" => (a, b) => Math.Pow(a, b),
        "==" => (a, b) => a == b ? 1 : 0,
        "!=" => (a, b) => a != b ? 1 : 0,
        "<" => (a, b) => a < b ? 1 : 0,
        ">" => (a, b) => a > b ? 1 : 0,
        "<=" => (a, b) => a <= b ? 1 : 0,
        ">=" => (a, b) => a >= b ? 1 : 0,
        "&&" => (a, b) => a != 0 && b != 0 ? 1 : 0,
        "||" => (a, b) => a != 0 || b != 0 ? 1 : 0,
        _ => throw Bad($"The operator {op} is not supported."),
    };

    private static double? Finite(double? v) => v is { } d && double.IsFinite(d) ? d : null;

    private static MathValue Map(MathValue value, Func<double, double> f) => value switch
    {
        Scalar s => new Scalar(f(s.X)),
        SeriesSet set => new SeriesSet(set.Items.Select(x => new Series(x.Id, x.Label, new SortedDictionary<long, double>(x.Points.Where(p => double.IsFinite(f(p.Value))).ToDictionary(p => p.Key, p => f(p.Value))))).ToList(), set.IsArray),
        _ => value,
    };

    private static Series Align(Series a, Series b, Func<double, double, double?> f)
    {
        var points = new SortedDictionary<long, double>();
        foreach (var (t, x) in a.Points)
            if (b.Points.TryGetValue(t, out var y) && Finite(f(x, y)) is { } r) points[t] = r;
        return new Series(a.Id, a.Label, points);
    }

    private static Series WithScalar(Series s, double k, bool scalarFirst, Func<double, double, double?> f)
    {
        var points = new SortedDictionary<long, double>();
        foreach (var (t, x) in s.Points)
            if (Finite(scalarFirst ? f(k, x) : f(x, k)) is { } r) points[t] = r;
        return new Series(s.Id, s.Label, points);
    }

    private static MathValue Combine(MathValue a, MathValue b, Func<double, double, double?> f)
    {
        switch (a, b)
        {
            case (Scalar x, Scalar y): return Finite(f(x.X, y.X)) is { } value ? new Scalar(value) : throw Bad("The expression did not produce a finite number.");
            case (Scalar x, SeriesSet set): return new SeriesSet(set.Items.Select(s => WithScalar(s, x.X, true, f)).ToList(), set.IsArray);
            case (SeriesSet set, Scalar y): return new SeriesSet(set.Items.Select(s => WithScalar(s, y.X, false, f)).ToList(), set.IsArray);
            case (SeriesSet l, SeriesSet r):
                if (l.IsArray && r.IsArray) throw Bad("Two arrays of time series cannot be combined.");
                if (l.IsArray) return new SeriesSet(l.Items.Select(s => Align(s, r.Items[0], f)).ToList(), true);
                if (r.IsArray) return new SeriesSet(r.Items.Select(s => Align(l.Items[0], s, f)).ToList(), true);
                return new SeriesSet([Align(l.Items[0], r.Items[0], f)], false);
        }
        throw Bad("The expression is not valid.");
    }

    private static MathValue Aggregate(MathValue value, Func<IEnumerable<double>, double> f)
    {
        switch (value)
        {
            case Scalar: return value;
            case SeriesSet { IsArray: false } single:
                return single.Items[0].Points.Count == 0 ? throw Bad("The series has no data to aggregate.") : new Scalar(f(single.Items[0].Points.Values));
            case SeriesSet set:
                var points = new SortedDictionary<long, double>();
                foreach (var t in set.Items.SelectMany(s => s.Points.Keys).Distinct())
                    points[t] = f(set.Items.Where(s => s.Points.ContainsKey(t)).Select(s => s.Points[t]));
                return new SeriesSet([new Series("", "", points)], false);
        }
        return value;
    }

    private static MathValue Rate(MathValue value)
    {
        if (value is not SeriesSet set) throw Bad("RATE needs a time series.");
        return new SeriesSet(set.Items.Select(s =>
        {
            var points = new SortedDictionary<long, double>();
            KeyValuePair<long, double>? last = null;
            foreach (var p in s.Points)
            {
                if (last is { } l && p.Key > l.Key) points[p.Key] = (p.Value - l.Value) / ((p.Key - l.Key) / 1000d);
                last = p;
            }
            return new Series(s.Id, s.Label, points);
        }).ToList(), set.IsArray);
    }

    private static MathValue If(MathValue condition, MathValue then, MathValue otherwise)
    {
        if (condition is Scalar c) return c.X != 0 ? then : otherwise;
        var set = (SeriesSet)condition;
        if (set.IsArray) throw Bad("IF needs a single time series as its condition.");
        var points = new SortedDictionary<long, double>();
        foreach (var (t, flag) in set.Items[0].Points)
        {
            var pick = flag != 0 ? then : otherwise;
            switch (pick)
            {
                case Scalar s: points[t] = s.X; break;
                case SeriesSet { IsArray: false } one when one.Items[0].Points.TryGetValue(t, out var v): points[t] = v; break;
                case SeriesSet { IsArray: true }: throw Bad("IF cannot return an array.");
            }
        }
        return new SeriesSet([new Series("", "", points)], false);
    }

    private static MathValue Fill(MathValue value, MathValue filler, string? word, MathContext c)
    {
        if (value is not SeriesSet set) throw Bad("FILL needs a time series.");
        var step = Math.Max(1, c.PeriodSeconds) * 1000L;
        return new SeriesSet(set.Items.Select(s =>
        {
            var points = new SortedDictionary<long, double>(s.Points);
            double? last = null;
            for (var t = c.SlotStartMs; t < c.EndMs; t += step)
            {
                if (s.Points.TryGetValue(t, out var present)) { last = present; continue; }
                switch (word)
                {
                    case "REPEAT": if (last is { } l) points[t] = l; break;
                    case "LINEAR":
                        var before = s.Points.LastOrDefault(p => p.Key < t);
                        var after = s.Points.FirstOrDefault(p => p.Key > t);
                        if (s.Points.Keys.Any(k => k < t) && s.Points.Keys.Any(k => k > t))
                            points[t] = before.Value + (after.Value - before.Value) * (t - before.Key) / (double)(after.Key - before.Key);
                        break;
                    default: points[t] = filler is Scalar fill ? fill.X : throw Bad("FILL needs REPEAT, LINEAR or a number."); break;
                }
            }
            return new Series(s.Id, s.Label, points);
        }).ToList(), set.IsArray);
    }

    // ---- parser ------------------------------------------------------------------------------------------------------

    private sealed class Parser(string text)
    {
        private int _i;
        private int _depth;
        public HashSet<string> References { get; } = new(StringComparer.Ordinal);

        public Node ParseAll()
        {
            var node = Or();
            Skip();
            if (_i < text.Length) throw Bad($"Unexpected text '{text[_i..Math.Min(text.Length, _i + 10)]}' in the expression.");
            return node;
        }

        private void Skip() { while (_i < text.Length && char.IsWhiteSpace(text[_i])) _i++; }

        private bool Eat(string token)
        {
            Skip();
            if (string.CompareOrdinal(text, _i, token, 0, token.Length) != 0) return false;
            _i += token.Length;
            return true;
        }

        private Node Binary(Func<Node> next, params string[] ops)
        {
            var left = next();
            while (true)
            {
                var op = ops.FirstOrDefault(Eat);
                if (op is null) return left;
                left = new Binary(op, left, next());
            }
        }

        private Node Or() => Binary(And, "||");
        private Node And() => Binary(Comparison, "&&");

        private Node Comparison()
        {
            var left = Sum();
            foreach (var op in new[] { "==", "!=", "<=", ">=", "<", ">" })
                if (Eat(op)) return new Binary(op, left, Sum());
            return left;
        }

        private Node Sum() => Binary(Product, "+", "-");
        private Node Product() => Binary(Unary, "*", "/");

        private Node Unary()
        {
            if (++_depth > 60) throw Bad("The expression is nested too deeply.");
            try
            {
                if (Eat("-")) return new Negate(Unary());
                var node = Primary();
                return Eat("^") ? new Binary("^", node, Unary()) : node;
            }
            finally { _depth--; }
        }

        private Node Primary()
        {
            Skip();
            if (_i >= text.Length) throw Bad("The expression is incomplete.");
            if (Eat("(")) { var inner = Or(); if (!Eat(")")) throw Bad("A parenthesis is not closed."); return inner; }
            var c = text[_i];
            if (char.IsDigit(c) || c == '.')
            {
                var start = _i;
                while (_i < text.Length && (char.IsDigit(text[_i]) || text[_i] is '.' or 'e' or 'E' || (text[_i] is '+' or '-' && text[_i - 1] is 'e' or 'E'))) _i++;
                if (!double.TryParse(text[start.._i], NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)) throw Bad("A number is not valid.");
                return new Number(number);
            }
            if (c == '"')
            {
                var end = text.IndexOf('"', _i + 1);
                if (end < 0) throw Bad("A string is not closed.");
                var value = text[(_i + 1)..end];
                _i = end + 1;
                return new Text(value);
            }
            if (!char.IsAsciiLetter(c)) throw Bad($"Unexpected character '{c}'.");
            var s = _i;
            while (_i < text.Length && (char.IsAsciiLetterOrDigit(text[_i]) || text[_i] == '_')) _i++;
            var name = text[s.._i];
            Skip();
            if (_i < text.Length && text[_i] == '(')
            {
                _i++;
                var args = new List<Node>();
                if (!Eat(")"))
                {
                    do
                    {
                        Skip();
                        var save = _i;
                        var word = ReadWord();
                        if (word is "REPEAT" or "LINEAR") { args.Add(new Word(word)); continue; }
                        _i = save;
                        args.Add(Or());
                        if (args.Count > 8) throw Bad("A function has too many arguments.");
                    } while (Eat(","));
                    if (!Eat(")")) throw Bad("A function call is not closed.");
                }
                var upper = name.ToUpperInvariant();
                var fillWord = upper == "FILL" && args.Count == 2 && args[1] is Word w ? w.Value : null;
                return new Call(upper, args, fillWord);
            }
            if (!char.IsAsciiLetterLower(name[0])) throw Bad($"'{name}' is not a valid identifier.");
            References.Add(name);
            return new Reference(name);
        }

        private string ReadWord()
        {
            var start = _i;
            while (_i < text.Length && char.IsAsciiLetter(text[_i])) _i++;
            Skip();
            var end = _i;
            return _i >= text.Length || text[_i] is ',' or ')' ? text[start..end].Trim() : "";
        }
    }
}
