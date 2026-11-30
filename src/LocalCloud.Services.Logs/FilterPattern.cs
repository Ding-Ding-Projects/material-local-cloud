using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Logs;

/// <summary>
/// The CloudWatch Logs filter pattern language: plain terms, JSON selectors and space-delimited fields.
/// A pattern that cannot be parsed raises InvalidParameterException and never anything else.
/// </summary>
public sealed class FilterPattern
{
    private const int MaxPatternLength = 1024;
    private const int MaxDepth = 32;
    private readonly Func<string, Dictionary<string, string>?> _match;

    private FilterPattern(Func<string, Dictionary<string, string>?> match) => _match = match;

    public static FilterPattern All { get; } = new(_ => new Dictionary<string, string>());

    public bool Matches(string message) => _match(message) is not null;

    /// <summary>Returns the named values captured by a space-delimited pattern or an empty set for other kinds; null when the message does not match.</summary>
    public Dictionary<string, string>? Match(string message) => _match(message);

    public static FilterPattern Parse(string? pattern)
    {
        pattern = pattern?.Trim() ?? "";
        if (pattern.Length == 0) return All;
        if (pattern.Length > MaxPatternLength) throw Invalid("The filter pattern is too long.");
        try
        {
            if (pattern[0] == '{') return new JsonParser(pattern).Parse();
            if (pattern[0] == '[') return DelimitedParser.Parse(pattern);
            return TermParser.Parse(pattern);
        }
        catch (AwsException) { throw; }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentException or InvalidOperationException or JsonException or IndexOutOfRangeException)
        {
            throw Invalid("The filter pattern is not valid.");
        }
    }

    internal static AwsException Invalid(string message) => new("InvalidParameterException", message);

    private static bool IsWord(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    /// <summary>Matches * against any run of characters.</summary>
    internal static bool Glob(string pattern, string text)
    {
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] == '*') { star = p++; mark = t; }
            else if (p < pattern.Length && pattern[p] == text[t]) { p++; t++; }
            else if (star >= 0) { p = star + 1; t = ++mark; }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }

    // ---- plain terms -------------------------------------------------------------------------------------------------

    private static class TermParser
    {
        private sealed record Term(string Text, bool Quoted);

        public static FilterPattern Parse(string pattern)
        {
            List<Term> required = [], optional = [], excluded = [];
            var i = 0;
            while (i < pattern.Length)
            {
                if (char.IsWhiteSpace(pattern[i])) { i++; continue; }
                var kind = 0;
                if (pattern[i] == '?') { kind = 1; i++; }
                else if (pattern[i] == '-') { kind = 2; i++; }
                if (i >= pattern.Length || char.IsWhiteSpace(pattern[i])) throw Invalid("A term is missing after the prefix.");
                Term term;
                if (pattern[i] == '"') term = Quoted(pattern, ref i);
                else
                {
                    var start = i;
                    while (i < pattern.Length && !char.IsWhiteSpace(pattern[i])) i++;
                    var text = pattern[start..i];
                    if (!text.All(IsWord)) throw Invalid($"Invalid character(s) in term '{text}'.");
                    term = new Term(text, false);
                }
                (kind == 0 ? required : kind == 1 ? optional : excluded).Add(term);
            }
            if (required.Count + optional.Count + excluded.Count > 50) throw Invalid("A filter pattern can hold at most 50 terms.");
            return new FilterPattern(message =>
            {
                if (!required.All(t => Has(message, t))) return null;
                if (optional.Count > 0 && !optional.Any(t => Has(message, t))) return null;
                if (excluded.Any(t => Has(message, t))) return null;
                return new Dictionary<string, string>();
            });
        }

        private static Term Quoted(string pattern, ref int i)
        {
            var text = new StringBuilder();
            i++;
            while (true)
            {
                if (i >= pattern.Length) throw Invalid("A quoted term is not closed.");
                var c = pattern[i++];
                if (c == '"') break;
                if (c == '\\' && i < pattern.Length) c = pattern[i++];
                text.Append(c);
            }
            if (text.Length == 0) throw Invalid("A quoted term cannot be empty.");
            return new Term(text.ToString(), true);
        }

        private static bool Has(string message, Term term)
        {
            if (term.Quoted) return message.Contains(term.Text, StringComparison.Ordinal);
            for (var at = message.IndexOf(term.Text, StringComparison.Ordinal); at >= 0; at = message.IndexOf(term.Text, at + 1, StringComparison.Ordinal))
            {
                var before = at == 0 || !IsWord(message[at - 1]);
                var end = at + term.Text.Length;
                if (before && (end == message.Length || !IsWord(message[end]))) return true;
            }
            return false;
        }
    }

    // ---- JSON selectors ----------------------------------------------------------------------------------------------

    /// <summary>Evaluates a selector such as $.a.b[0].c or $.items[*].id against a JSON message.</summary>
    public static IReadOnlyList<JsonNode?> Select(string message, string selector)
    {
        var steps = ParseSelector(selector);
        JsonNode? root;
        try { root = JsonNode.Parse(message, documentOptions: new JsonDocumentOptions { MaxDepth = MaxDepth }); }
        catch (JsonException) { return []; }
        return Walk(root, steps);
    }

    private static List<object> ParseSelector(string selector)
    {
        if (selector.Length == 0 || selector[0] != '$') throw Invalid("A selector must start with $.");
        var steps = new List<object>();
        var i = 1;
        while (i < selector.Length)
        {
            if (selector[i] == '.')
            {
                var start = ++i;
                while (i < selector.Length && selector[i] is not ('.' or '[')) i++;
                if (i == start) throw Invalid("A selector has an empty member name.");
                steps.Add(selector[start..i]);
            }
            else if (selector[i] == '[')
            {
                var close = selector.IndexOf(']', i);
                if (close < 0) throw Invalid("A selector has an unclosed index.");
                var inside = selector[(i + 1)..close];
                if (inside == "*") steps.Add(-1);
                else if (int.TryParse(inside, NumberStyles.None, CultureInfo.InvariantCulture, out var index)) steps.Add(index);
                else throw Invalid("A selector index must be a number or *.");
                i = close + 1;
            }
            else throw Invalid("A selector is not valid.");
        }
        if (steps.Count > 16) throw Invalid("A selector is too deep.");
        return steps;
    }

    private static List<JsonNode?> Walk(JsonNode? node, List<object> steps)
    {
        List<JsonNode?> current = [node];
        foreach (var step in steps)
        {
            List<JsonNode?> next = [];
            foreach (var n in current)
            {
                switch (step)
                {
                    case string name when n is JsonObject o && o.TryGetPropertyValue(name, out var v): next.Add(v); break;
                    case int index when n is JsonArray a:
                        if (index < 0) next.AddRange(a);
                        else if (index < a.Count) next.Add(a[index]);
                        break;
                }
            }
            current = next;
            if (current.Count == 0) break;
        }
        return current;
    }

    private sealed class JsonParser(string text)
    {
        private int _i;
        private int _depth;

        public FilterPattern Parse()
        {
            if (text[^1] != '}') throw Invalid("A JSON filter pattern must end with }.");
            _i = 1;
            var end = text.Length - 1;
            var expr = Or();
            Skip();
            if (_i != end) throw Invalid("A JSON filter pattern has unexpected text.");
            return new FilterPattern(message =>
            {
                JsonNode? root;
                try { root = JsonNode.Parse(message, documentOptions: new JsonDocumentOptions { MaxDepth = MaxDepth }); }
                catch (JsonException) { return null; }
                return root is JsonObject or JsonArray && expr(root) ? new Dictionary<string, string>() : null;
            });
        }

        private void Skip() { while (_i < text.Length && char.IsWhiteSpace(text[_i])) _i++; }

        private bool Eat(string token)
        {
            Skip();
            if (string.CompareOrdinal(text, _i, token, 0, token.Length) != 0) return false;
            _i += token.Length;
            return true;
        }

        private Func<JsonNode, bool> Or()
        {
            var left = And();
            while (Eat("||")) { var l = left; var r = And(); left = n => l(n) || r(n); }
            return left;
        }

        private Func<JsonNode, bool> And()
        {
            var left = Unary();
            while (Eat("&&")) { var l = left; var r = Unary(); left = n => l(n) && r(n); }
            return left;
        }

        private Func<JsonNode, bool> Unary()
        {
            if (++_depth > 20) throw Invalid("The filter pattern is nested too deeply.");
            try
            {
                if (Eat("(")) { var inner = Or(); if (!Eat(")")) throw Invalid("A parenthesis is not closed."); return inner; }
                return Comparison();
            }
            finally { _depth--; }
        }

        private string Word()
        {
            Skip();
            var start = _i;
            while (_i < text.Length && char.IsAsciiLetter(text[_i])) _i++;
            return text[start.._i].ToUpperInvariant();
        }

        private Func<JsonNode, bool> Comparison()
        {
            Skip();
            var start = _i;
            while (_i < text.Length && !char.IsWhiteSpace(text[_i]) && text[_i] is not ('=' or '!' or '<' or '>' or ')' or '}')) _i++;
            var steps = ParseSelector(text[start.._i]);
            Skip();
            if (_i < text.Length && char.IsAsciiLetter(text[_i]))
            {
                var first = Word();
                if (first == "IS")
                {
                    var second = Word();
                    if (second == "NULL") return n => Walk(n, steps).Any(x => x is null);
                    if (second == "NOT" && Word() == "NULL") return n => Walk(n, steps).Any(x => x is not null);
                    throw Invalid("IS must be followed by NULL or NOT NULL.");
                }
                if (first == "NOT" && Word() == "EXISTS") return n => Walk(n, steps).Count == 0;
                if (first == "EXISTS") return n => Walk(n, steps).Count > 0;
                throw Invalid("An unknown keyword follows a selector.");
            }
            string op;
            if (Eat("!=")) op = "!=";
            else if (Eat("<=")) op = "<=";
            else if (Eat(">=")) op = ">=";
            else if (Eat("=")) op = "=";
            else if (Eat("<")) op = "<";
            else if (Eat(">")) op = ">";
            else throw Invalid("A comparison operator is missing.");
            Skip();
            return Operand(steps, op);
        }

        private Func<JsonNode, bool> Operand(List<object> steps, string op)
        {
            if (_i >= text.Length) throw Invalid("A value is missing.");
            if (text[_i] == '"')
            {
                var value = new StringBuilder();
                _i++;
                while (true)
                {
                    if (_i >= text.Length) throw Invalid("A string is not closed.");
                    var c = text[_i++];
                    if (c == '"') break;
                    if (c == '\\' && _i < text.Length) c = text[_i++];
                    value.Append(c);
                }
                var literal = value.ToString();
                if (op is not ("=" or "!=")) throw Invalid("Strings support only = and !=.");
                return n => Walk(n, steps).Any(x => x is JsonValue v && v.GetValueKind() == JsonValueKind.String && Glob(literal, v.GetValue<string>()) == (op == "="));
            }
            var start = _i;
            while (_i < text.Length && !char.IsWhiteSpace(text[_i]) && text[_i] is not (')' or '&' or '|' or '}')) _i++;
            var token = text[start.._i];
            if (token is "true" or "false")
            {
                var flag = token == "true";
                if (op is not ("=" or "!=")) throw Invalid("Booleans support only = and !=.");
                return n => Walk(n, steps).Any(x => x is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False && (v.GetValue<bool>() == flag) == (op == "="));
            }
            if (token == "null")
            {
                if (op is not ("=" or "!=")) throw Invalid("null supports only = and !=.");
                return n => Walk(n, steps).Any(x => (x is null) == (op == "="));
            }
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)) throw Invalid($"The value '{token}' is not valid.");
            return n => Walk(n, steps).Any(x => x.AsDouble() is { } d && Compare(d, number, op));
        }
    }

    private static bool Compare(double left, double right, string op) => op switch
    {
        "=" => left == right, "!=" => left != right, "<" => left < right, ">" => left > right, "<=" => left <= right, ">=" => left >= right, _ => false,
    };

    // ---- space-delimited fields --------------------------------------------------------------------------------------

    private static class DelimitedParser
    {
        private sealed record Field(string Name, bool Ellipsis, Func<string, bool>? Test);

        public static FilterPattern Parse(string pattern)
        {
            if (pattern[^1] != ']') throw Invalid("A delimited filter pattern must end with ].");
            var parts = pattern[1..^1].Split(',').Select(p => p.Trim()).ToList();
            if (parts.Count == 0 || parts.Count > 50) throw Invalid("A delimited filter pattern needs between 1 and 50 fields.");
            var fields = new List<Field>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var part in parts)
            {
                if (part == "...") { fields.Add(new Field("...", true, null)); continue; }
                if (part.Length == 0) { fields.Add(new Field("", false, null)); continue; }
                var end = 0;
                while (end < part.Length && (IsWord(part[end]) || part[end] == '.')) end++;
                var name = part[..end];
                var rest = part[end..].Trim();
                if (name.Length == 0) throw Invalid("A field is not valid.");
                if (!names.Add(name)) throw Invalid($"The field name '{name}' is used twice.");
                fields.Add(new Field(name, false, rest.Length == 0 ? null : Condition(name, rest)));
            }
            if (fields.Count(f => f.Ellipsis) > 1) throw Invalid("A delimited filter pattern can hold one ellipsis.");
            return new FilterPattern(message => Run(fields, Split(message)));
        }

        private static Func<string, bool> Condition(string name, string text)
        {
            var groups = text.Split("||").Select(g => g.Split("&&").Select(c => Clause(name, c.Trim())).ToList()).ToList();
            return value => groups.Any(g => g.All(c => c(value)));
        }

        private static Func<string, bool> Clause(string name, string clause)
        {
            if (clause.StartsWith(name, StringComparison.Ordinal)) clause = clause[name.Length..].Trim();
            var op = clause.StartsWith("!=") ? "!=" : clause.StartsWith("<=") ? "<=" : clause.StartsWith(">=") ? ">=" : clause.StartsWith('=') ? "=" : clause.StartsWith('<') ? "<" : clause.StartsWith('>') ? ">" : throw Invalid("A field condition needs an operator.");
            var raw = clause[op.Length..].Trim();
            if (raw.Length == 0) throw Invalid("A field condition needs a value.");
            if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"') raw = raw[1..^1];
            else if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
                return v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var actual) && Compare(actual, number, op);
            if (op is not ("=" or "!=")) throw Invalid("String conditions support only = and !=.");
            return v => Glob(raw, v) == (op == "=");
        }

        private static List<string> Split(string message)
        {
            var result = new List<string>();
            var i = 0;
            while (i < message.Length)
            {
                if (char.IsWhiteSpace(message[i])) { i++; continue; }
                var close = message[i] == '"' ? '"' : message[i] == '[' ? ']' : '\0';
                if (close != '\0')
                {
                    var end = message.IndexOf(close, i + 1);
                    if (end >= 0) { result.Add(message[(i + 1)..end]); i = end + 1; continue; }
                }
                var start = i;
                while (i < message.Length && !char.IsWhiteSpace(message[i])) i++;
                result.Add(message[start..i]);
            }
            return result;
        }

        private static Dictionary<string, string>? Run(List<Field> fields, List<string> values)
        {
            var ellipsis = fields.FindIndex(f => f.Ellipsis);
            var fixedCount = fields.Count - (ellipsis >= 0 ? 1 : 0);
            if (ellipsis < 0 ? values.Count != fixedCount : values.Count < fixedCount) return null;
            var captured = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var f = 0; f < fields.Count; f++)
            {
                if (f == ellipsis) continue;
                var index = ellipsis >= 0 && f > ellipsis ? values.Count - (fields.Count - f) : f;
                var value = values[index];
                if (fields[f].Test is { } test && !test(value)) return null;
                if (fields[f].Name.Length > 0) captured[fields[f].Name] = value;
            }
            return captured;
        }
    }
}
