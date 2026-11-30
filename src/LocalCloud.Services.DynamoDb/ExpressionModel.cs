using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.DynamoDb;

internal abstract record Node;
internal sealed record PathPart(string? Name, int Index);
internal sealed record PathNode(IReadOnlyList<PathPart> Parts) : Node
{
    public string Root => Parts[0].Name!;
    public override string ToString() => string.Concat(Parts.Select((p, i) => p.Name is null ? $"[{p.Index}]" : (i == 0 ? p.Name : "." + p.Name)));
}
internal sealed record ValueNode(DValue Value, string? Placeholder = null) : Node;
internal sealed record FuncNode(string Name, IReadOnlyList<Node> Args) : Node;
internal sealed record CmpNode(string Op, Node Left, Node Right) : Node;
internal sealed record BetweenNode(Node Value, Node Low, Node High) : Node;
internal sealed record InNode(Node Value, IReadOnlyList<Node> Options) : Node;
internal sealed record LogicNode(bool And, Node Left, Node Right) : Node;
internal sealed record NotNode(Node Inner) : Node;
internal sealed record ArithNode(bool Subtract, Node Left, Node Right) : Node;

internal enum UpdateKind { Set, Remove, Add, Delete }
internal sealed record UpdateAction(UpdateKind Kind, PathNode Path, Node? Value);
internal sealed record UpdateExpr(IReadOnlyList<UpdateAction> Actions);

/// <summary>The placeholder maps of one request, checked for undefined and unused entries.</summary>
internal sealed class ExprContext
{
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DValue> _values = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usedNames = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usedValues = new(StringComparer.Ordinal);
    private bool _hasExpression;

    public ExprContext(JsonObject? names, JsonObject? values)
    {
        if (names is not null)
        {
            if (names.Count == 0) throw AwsException.Invalid("ExpressionAttributeNames must not be empty");
            foreach (var (key, value) in names)
            {
                if (key.Length < 2 || key[0] != '#') throw AwsException.Invalid($"ExpressionAttributeNames contains invalid key: Syntax error; key: \"{key}\"");
                if (value is not JsonValue v || !v.TryGetValue<string>(out var text)) throw new AwsException("SerializationException", "Unexpected value type in payload");
                if (text.Length == 0) throw AwsException.Invalid($"ExpressionAttributeNames contains invalid value: Empty attribute name for key {key}");
                _names[key] = text;
            }
        }
        if (values is not null)
        {
            if (values.Count == 0) throw AwsException.Invalid("ExpressionAttributeValues must not be empty");
            foreach (var (key, value) in values)
            {
                if (key.Length < 2 || key[0] != ':') throw AwsException.Invalid($"ExpressionAttributeValues contains invalid key: Syntax error; key: \"{key}\"");
                _values[key] = DValue.FromJson(value);
            }
        }
    }

    public void MarkUsed() => _hasExpression = true;

    public string Name(string placeholder, string what)
    {
        if (!_names.TryGetValue(placeholder, out var name)) throw AwsException.Invalid($"Invalid {what}: An expression attribute name used in the document path is not defined; attribute name: {placeholder}");
        _usedNames.Add(placeholder);
        return name;
    }

    public DValue Value(string placeholder, string what)
    {
        if (!_values.TryGetValue(placeholder, out var value)) throw AwsException.Invalid($"Invalid {what}: An expression attribute value used in expression is not defined; attribute value: {placeholder}");
        _usedValues.Add(placeholder);
        return value;
    }

    /// <summary>Call after every expression of the request was parsed.</summary>
    public void CheckUnused()
    {
        if (!_hasExpression)
        {
            if (_names.Count > 0) throw AwsException.Invalid("ExpressionAttributeNames can only be specified when using expressions");
            if (_values.Count > 0) throw AwsException.Invalid("ExpressionAttributeValues can only be specified when using expressions");
        }
        var names = _names.Keys.Where(k => !_usedNames.Contains(k)).Order(StringComparer.Ordinal).ToList();
        if (names.Count > 0) throw AwsException.Invalid($"Value provided in ExpressionAttributeNames unused in expressions: keys: {{{string.Join(", ", names)}}}");
        var values = _values.Keys.Where(k => !_usedValues.Contains(k)).Order(StringComparer.Ordinal).ToList();
        if (values.Count > 0) throw AwsException.Invalid($"Value provided in ExpressionAttributeValues unused in expressions: keys: {{{string.Join(", ", values)}}}");
    }
}
