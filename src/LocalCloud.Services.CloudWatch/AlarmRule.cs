using System.Text;

namespace LocalCloud.Services.CloudWatch;

/// <summary>
/// The composite alarm rule language: ALARM("name"), OK("name"), INSUFFICIENT_DATA("name"), TRUE, FALSE, NOT, AND, OR and parentheses.
/// A name can also be given as an alarm ARN. Anything else is a validation error.
/// </summary>
internal sealed class AlarmRule
{
    private const int MaxLength = 10_240;
    private const int MaxReferences = 100;
    private const int MaxDepth = 40;
    private readonly Node _root;

    private AlarmRule(Node root, List<string> references) { _root = root; References = references; }

    /// <summary>Names of the alarms the rule reads, in order and without repeats.</summary>
    public IReadOnlyList<string> References { get; }

    public static AlarmRule Parse(string text)
    {
        if (text.Length is 0 or > MaxLength) throw Cw.Invalid($"The AlarmRule must be between 1 and {MaxLength} characters.");
        var parser = new Parser(text);
        var root = parser.All();
        if (parser.References.Count > MaxReferences) throw Cw.Invalid($"The AlarmRule can refer to at most {MaxReferences} alarms.");
        return new AlarmRule(root, parser.References);
    }

    /// <summary>Evaluates the rule. <paramref name="stateOf"/> returns the state of a named alarm, or null when it does not exist.</summary>
    public bool Evaluate(Func<string, string?> stateOf) => _root.Eval(stateOf);

    private abstract class Node { public abstract bool Eval(Func<string, string?> state); }

    private sealed class Const(bool value) : Node { public override bool Eval(Func<string, string?> state) => value; }

    private sealed class Ref(string state, string name) : Node { public override bool Eval(Func<string, string?> s) => s(name) == state; }

    private sealed class Not(Node inner) : Node { public override bool Eval(Func<string, string?> state) => !inner.Eval(state); }

    private sealed class And(Node a, Node b) : Node { public override bool Eval(Func<string, string?> state) => a.Eval(state) && b.Eval(state); }

    private sealed class Or(Node a, Node b) : Node { public override bool Eval(Func<string, string?> state) => a.Eval(state) || b.Eval(state); }

    private sealed class Parser(string text)
    {
        private int _p;
        private int _depth;
        public List<string> References { get; } = [];

        public Node All()
        {
            var node = Or();
            Skip();
            if (_p < text.Length) throw Bad($"Unexpected text at position {_p + 1}.");
            return node;
        }

        private static LocalCloud.Core.AwsException Bad(string message) => Cw.Invalid("The AlarmRule is not valid: " + message);

        private void Skip() { while (_p < text.Length && char.IsWhiteSpace(text[_p])) _p++; }

        private bool Word(string word)
        {
            Skip();
            if (string.Compare(text, _p, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) != 0) return false;
            var end = _p + word.Length;
            if (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_')) return false;
            _p = end;
            return true;
        }

        private Node Or()
        {
            var left = AndNode();
            while (Word("OR")) left = new Or(left, AndNode());
            return left;
        }

        private Node AndNode()
        {
            var left = NotNode();
            while (Word("AND")) left = new And(left, NotNode());
            return left;
        }

        private Node NotNode()
        {
            if (++_depth > MaxDepth) throw Bad("The rule is nested too deeply.");
            try { return Word("NOT") ? new Not(NotNode()) : Atom(); }
            finally { _depth--; }
        }

        private Node Atom()
        {
            Skip();
            if (_p < text.Length && text[_p] == '(')
            {
                _p++;
                var inner = Or();
                Skip();
                if (_p >= text.Length || text[_p] != ')') throw Bad("A closing parenthesis is missing.");
                _p++;
                return inner;
            }
            if (Word("TRUE")) return new Const(true);
            if (Word("FALSE")) return new Const(false);
            foreach (var state in new[] { "INSUFFICIENT_DATA", "ALARM", "OK" })
            {
                if (!Word(state)) continue;
                Skip();
                if (_p >= text.Length || text[_p] != '(') throw Bad($"{state} needs an alarm name in parentheses.");
                _p++;
                var name = Name();
                Skip();
                if (_p >= text.Length || text[_p] != ')') throw Bad("A closing parenthesis is missing.");
                _p++;
                if (!References.Contains(name)) References.Add(name);
                return new Ref(state, name);
            }
            throw Bad($"Expected an alarm function, TRUE, FALSE, NOT or a parenthesis at position {_p + 1}.");
        }

        private string Name()
        {
            Skip();
            var value = new StringBuilder();
            if (_p < text.Length && text[_p] == '"')
            {
                _p++;
                while (_p < text.Length && text[_p] != '"')
                {
                    if (text[_p] == '\\' && _p + 1 < text.Length) _p++;
                    value.Append(text[_p++]);
                }
                if (_p >= text.Length) throw Bad("A quoted alarm name is not closed.");
                _p++;
            }
            else
            {
                while (_p < text.Length && text[_p] != ')') value.Append(text[_p++]);
            }
            var name = value.ToString().Trim();
            if (name.StartsWith("arn:", StringComparison.Ordinal))
            {
                var parts = name.Split(':', 7);
                if (parts.Length < 7 || parts[2] != "cloudwatch" || parts[5] != "alarm") throw Bad("The ARN does not name an alarm.");
                name = parts[6];
            }
            return name.Length is >= 1 and <= 255 ? name : throw Bad("An alarm name must be 1 to 255 characters.");
        }
    }
}
