using System.Text;
using LocalCloud.Core;

namespace LocalCloud.Services.DynamoDb;

/// <summary>Evaluates parsed condition, filter and projection expressions against an item.</summary>
internal static class ExprEval
{
    public static bool Test(Node node, IReadOnlyDictionary<string, DValue> item)
    {
        switch (node)
        {
            case LogicNode l: return l.And ? Test(l.Left, item) && Test(l.Right, item) : Test(l.Left, item) || Test(l.Right, item);
            case NotNode n: return !Test(n.Inner, item);
            case CmpNode c: return Compare(c.Op, Value(c.Left, item), Value(c.Right, item));
            case BetweenNode b:
            {
                var v = Value(b.Value, item);
                var lo = Value(b.Low, item);
                var hi = Value(b.High, item);
                if (lo is not null && hi is not null && lo.Type == hi.Type && lo.IsScalarKey && DValue.Compare(lo, hi) > 0)
                    throw AwsException.Invalid("Invalid ConditionExpression: The BETWEEN operator requires upper bound to be greater than or equal to lower bound; lower bound operand: AttributeValue: " + lo.ToJson().ToJsonString() + ", upper bound operand: AttributeValue: " + hi.ToJson().ToJsonString());
                return Compare(">=", v, lo) && Compare("<=", v, hi);
            }
            case InNode i:
            {
                var v = Value(i.Value, item);
                return v is not null && i.Options.Any(o => Compare("=", v, Value(o, item)));
            }
            case FuncNode f: return Function(f, item);
            default: throw AwsException.Invalid("Invalid expression: the operand is not a condition.");
        }
    }

    public static DValue? Lookup(PathNode path, IReadOnlyDictionary<string, DValue> item)
    {
        if (!item.TryGetValue(path.Root, out var current)) return null;
        for (var i = 1; i < path.Parts.Count; i++)
        {
            var part = path.Parts[i];
            if (part.Name is not null)
            {
                if (current.Type != DT.M || !current.Map.TryGetValue(part.Name, out current!)) return null;
            }
            else
            {
                if (current.Type != DT.L || part.Index >= current.Items.Count) return null;
                current = current.Items[part.Index];
            }
        }
        return current;
    }

    public static DValue? Value(Node node, IReadOnlyDictionary<string, DValue> item) => node switch
    {
        PathNode p => Lookup(p, item),
        ValueNode v => v.Value,
        FuncNode { Name: "size" } f => Size(Value(f.Args[0], item)),
        FuncNode { Name: "if_not_exists" } f => Value(f.Args[0], item) ?? Value(f.Args[1], item),
        FuncNode { Name: "list_append" } f => Append(Value(f.Args[0], item), Value(f.Args[1], item)),
        ArithNode a => Arithmetic(a, item),
        _ => throw AwsException.Invalid("Invalid expression: the operand cannot be evaluated."),
    };

    private static DValue? Size(DValue? v) => v switch
    {
        null => null,
        { Type: DT.S } => DValue.N(v.Str.EnumerateRunes().Count()),
        { Type: DT.B } => DValue.N(v.Bin.Length),
        { Type: DT.L or DT.SS or DT.NS or DT.BS } => DValue.N(v.Items.Count),
        { Type: DT.M } => DValue.N(v.Map.Count),
        _ => null,
    };

    private static DValue Append(DValue? a, DValue? b)
    {
        if (a is null || b is null) throw AwsException.Invalid("The provided expression refers to an attribute that does not exist in the item");
        if (a.Type != DT.L || b.Type != DT.L) throw AwsException.Invalid("An operand in the update expression has an incorrect data type");
        return DValue.List([.. a.Items.Select(i => i.Clone()), .. b.Items.Select(i => i.Clone())]);
    }

    private static DValue Arithmetic(ArithNode a, IReadOnlyDictionary<string, DValue> item)
    {
        var l = Value(a.Left, item);
        var r = Value(a.Right, item);
        if (l is null || r is null) throw AwsException.Invalid("The provided expression refers to an attribute that does not exist in the item");
        if (l.Type != DT.N || r.Type != DT.N) throw AwsException.Invalid("An operand in the update expression has an incorrect data type");
        return DValue.N(DNumber.Add(l.Num, r.Num, a.Subtract));
    }

    private static bool Compare(string op, DValue? a, DValue? b)
    {
        if (a is null || b is null) return op == "<>" && (a is not null || b is not null || false);
        if (op == "=") return a.ValueEquals(b);
        if (op == "<>") return !a.ValueEquals(b);
        if (a.Type != b.Type || !a.IsScalarKey) return false;
        var c = DValue.Compare(a, b);
        return op switch { "<" => c < 0, "<=" => c <= 0, ">" => c > 0, _ => c >= 0 };
    }

    private static bool Function(FuncNode f, IReadOnlyDictionary<string, DValue> item)
    {
        switch (f.Name)
        {
            case "attribute_exists": return Value(f.Args[0], item) is not null;
            case "attribute_not_exists": return Value(f.Args[0], item) is null;
            case "attribute_type":
                return Value(f.Args[0], item) is { } v && v.TypeName == ((ValueNode)f.Args[1]).Value.Str;
            case "begins_with":
            {
                var a = Value(f.Args[0], item);
                var b = Value(f.Args[1], item);
                if (a is null || b is null || a.Type != b.Type) return false;
                return a.Type switch
                {
                    DT.S => a.Str.StartsWith(b.Str, StringComparison.Ordinal),
                    DT.B => a.Bin.AsSpan().StartsWith(b.Bin),
                    _ => false,
                };
            }
            case "contains":
            {
                var a = Value(f.Args[0], item);
                var b = Value(f.Args[1], item);
                if (a is null || b is null) return false;
                return a.Type switch
                {
                    DT.S => b.Type == DT.S && a.Str.Contains(b.Str, StringComparison.Ordinal),
                    DT.B => b.Type == DT.B && a.Bin.AsSpan().IndexOf(b.Bin) >= 0,
                    DT.SS or DT.NS or DT.BS => b.Type == a.ElementType && a.Items.Any(i => i.ValueEquals(b)),
                    DT.L => a.Items.Any(i => i.ValueEquals(b)),
                    _ => false,
                };
            }
            default: throw AwsException.Invalid($"Invalid ConditionExpression: The function {f.Name} cannot be used as a condition.");
        }
    }

    /// <summary>Builds the item that holds only the requested paths.</summary>
    public static Dictionary<string, DValue> Project(IReadOnlyDictionary<string, DValue> item, IReadOnlyList<PathNode> paths)
    {
        var result = new Dictionary<string, DValue>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var value = Lookup(path, item);
            if (value is null) continue;
            Place(result, path, 0, value.Clone());
        }
        return result;
    }

    private static void Place(Dictionary<string, DValue> map, PathNode path, int index, DValue value)
    {
        var name = path.Parts[index].Name!;
        if (index == path.Parts.Count - 1) { map[name] = value; return; }
        var next = path.Parts[index + 1];
        if (next.Name is not null)
        {
            if (!map.TryGetValue(name, out var child) || child.Type != DT.M) map[name] = child = DValue.Object(new Dictionary<string, DValue>(StringComparer.Ordinal));
            Place(child.Map, path, index + 1, value);
            return;
        }
        // A list index selects one element; the projected list keeps only the selected elements.
        if (!map.TryGetValue(name, out var list) || list.Type != DT.L) map[name] = list = DValue.List([]);
        if (index + 1 == path.Parts.Count - 1) { list.Items.Add(value); return; }
        var holder = new Dictionary<string, DValue>(StringComparer.Ordinal);
        var rest = new PathNode([new PathPart("_", 0), .. path.Parts.Skip(index + 2)]);
        if (path.Parts[index + 2].Name is null) { list.Items.Add(value); return; }
        Place(holder, new PathNode([new PathPart("_", 0), .. path.Parts.Skip(index + 2)]), 0, value);
        _ = rest;
        list.Items.Add(holder.TryGetValue("_", out var inner) ? inner : value);
    }
}
