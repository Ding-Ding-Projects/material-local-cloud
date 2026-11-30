using LocalCloud.Core;

namespace LocalCloud.Services.DynamoDb;

/// <summary>A key condition split into the partition value and an optional sort key range.</summary>
internal sealed record KeyCondition(DValue Hash, string? SortOp, DValue? Low, DValue? High)
{
    private static AwsException Bad(string message) => AwsException.Invalid(message);

    public static KeyCondition Analyze(Node node, string hashName, DT hashType, string? rangeName, DT? rangeType)
    {
        var terms = new List<Node>();
        void Flatten(Node n)
        {
            if (n is LogicNode { And: true } l) { Flatten(l.Left); Flatten(l.Right); }
            else terms.Add(n);
        }
        Flatten(node);
        if (terms.Count > 2) throw Bad("KeyConditionExpressions must only contain one condition per key");
        DValue? hash = null;
        string? op = null;
        DValue? low = null, high = null;
        foreach (var term in terms)
        {
            var (path, name, kind, a, b) = Split(term);
            if (name == hashName)
            {
                if (hash is not null) throw Bad("KeyConditionExpressions must only contain one condition per key");
                if (kind != "=") throw Bad("Query key condition not supported");
                if (a!.Type != hashType) throw Bad("One or more parameter values were invalid: Condition parameter type does not match schema type");
                hash = a;
            }
            else if (rangeName is not null && name == rangeName)
            {
                if (op is not null) throw Bad("KeyConditionExpressions must only contain one condition per key");
                if (a!.Type != rangeType || (b is not null && b.Type != rangeType)) throw Bad("One or more parameter values were invalid: Condition parameter type does not match schema type");
                if (kind == "begins_with" && a.Type == DT.N) throw Bad("Query key condition not supported");
                op = kind;
                low = a;
                high = b;
                if (kind == "BETWEEN" && DValue.Compare(a, b!) > 0)
                    throw Bad("Invalid KeyConditionExpression: The BETWEEN operator requires upper bound to be greater than or equal to lower bound; lower bound operand: AttributeValue: " + a.ToJson().ToJsonString() + ", upper bound operand: AttributeValue: " + b!.ToJson().ToJsonString());
            }
            else throw Bad($"Query condition missed key schema element: {hashName}");
            _ = path;
        }
        if (hash is null) throw Bad($"Query condition missed key schema element: {hashName}");
        return new KeyCondition(hash, op, low, high);
    }

    private static (PathNode Path, string Name, string Kind, DValue? A, DValue? B) Split(Node term)
    {
        static PathNode KeyPath(Node n) => n is PathNode { Parts.Count: 1 } p ? p : throw Bad("Query key condition not supported");
        static DValue Constant(Node n) => n is ValueNode v ? v.Value : throw Bad("Query key condition not supported");
        switch (term)
        {
            case CmpNode c when c.Left is PathNode:
                if (c.Op == "<>") throw Bad("Invalid operator used in KeyConditionExpression: <>");
                return (KeyPath(c.Left), KeyPath(c.Left).Root, c.Op, Constant(c.Right), null);
            case CmpNode c when c.Right is PathNode:
            {
                if (c.Op == "<>") throw Bad("Invalid operator used in KeyConditionExpression: <>");
                var flipped = c.Op switch { "<" => ">", "<=" => ">=", ">" => "<", ">=" => "<=", var o => o };
                return (KeyPath(c.Right), KeyPath(c.Right).Root, flipped, Constant(c.Left), null);
            }
            case BetweenNode b: return (KeyPath(b.Value), KeyPath(b.Value).Root, "BETWEEN", Constant(b.Low), Constant(b.High));
            case FuncNode { Name: "begins_with" } f: return (KeyPath(f.Args[0]), KeyPath(f.Args[0]).Root, "begins_with", Constant(f.Args[1]), null);
            case LogicNode { And: false }: throw Bad("Invalid operator used in KeyConditionExpression: OR");
            case NotNode: throw Bad("Invalid operator used in KeyConditionExpression: NOT");
            case InNode: throw Bad("Invalid operator used in KeyConditionExpression: IN");
            case FuncNode f: throw Bad($"Invalid operator used in KeyConditionExpression: {f.Name}");
            default: throw Bad("Query key condition not supported");
        }
    }

    /// <summary>Lower inclusive and upper exclusive byte bounds on the encoded sort key, or null for open.</summary>
    public (byte[]? Low, bool LowInclusive, byte[]? High, bool HighInclusive) Bounds()
    {
        switch (SortOp)
        {
            case null: return (null, true, null, true);
            case "=": { var e = KeyCodec.Encode(Low!); return (e, true, e, true); }
            case "<": return (null, true, KeyCodec.Encode(Low!), false);
            case "<=": return (null, true, KeyCodec.Encode(Low!), true);
            case ">": return (KeyCodec.Encode(Low!), false, null, true);
            case ">=": return (KeyCodec.Encode(Low!), true, null, true);
            case "BETWEEN": return (KeyCodec.Encode(Low!), true, KeyCodec.Encode(High!), true);
            default:
            {
                var prefix = KeyCodec.Prefix(Low!);
                return (prefix, true, KeyCodec.After(prefix), false);
            }
        }
    }
}
