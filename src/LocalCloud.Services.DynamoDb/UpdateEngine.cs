using LocalCloud.Core;

namespace LocalCloud.Services.DynamoDb;

/// <summary>Applies a parsed update expression to a copy of an item.</summary>
internal static class UpdateEngine
{
    /// <summary>Returns "overlap" when one path contains the other, "conflict" when they disagree on the shape of a parent, else null.</summary>
    public static string? Overlap(PathNode a, PathNode b)
    {
        var shared = Math.Min(a.Parts.Count, b.Parts.Count);
        for (var i = 0; i < shared; i++)
        {
            var x = a.Parts[i];
            var y = b.Parts[i];
            if ((x.Name is null) != (y.Name is null)) return "conflict";
            if (x.Name is not null ? x.Name != y.Name : x.Index != y.Index) return null;
        }
        return "overlap";
    }

    private static AwsException BadPath() => AwsException.Invalid("The document path provided in the update expression is invalid for update");
    private static AwsException BadType() => AwsException.Invalid("An operand in the update expression has an incorrect data type");

    public static Dictionary<string, DValue> Apply(UpdateExpr expression, IReadOnlyDictionary<string, DValue> original, IReadOnlySet<string> keyNames)
    {
        foreach (var action in expression.Actions)
            if (keyNames.Contains(action.Path.Root))
                throw AwsException.Invalid($"One or more parameter values were invalid: Cannot update attribute {action.Path.Root}. This attribute is part of the key");

        // Every right-hand side is read from the original item before anything changes.
        var values = expression.Actions.Select(a => a.Value is null ? null : ExprEval.Value(a.Value, original)).ToList();
        for (var i = 0; i < expression.Actions.Count; i++)
        {
            var a = expression.Actions[i];
            if (a.Kind == UpdateKind.Set && values[i] is null) throw AwsException.Invalid("The provided expression refers to an attribute that does not exist in the item");
            if (a.Kind is UpdateKind.Add or UpdateKind.Delete && values[i] is null) throw AwsException.Invalid("The provided expression refers to an attribute that does not exist in the item");
        }

        var item = DValue.CloneItem(original);
        for (var i = 0; i < expression.Actions.Count; i++)
        {
            var a = expression.Actions[i];
            if (a.Kind == UpdateKind.Set) Set(item, a.Path, values[i]!.Clone());
            else if (a.Kind == UpdateKind.Add) Add(item, a.Path, values[i]!);
            else if (a.Kind == UpdateKind.Delete) Delete(item, a.Path, values[i]!);
        }
        // Removing from the highest list index first keeps the lower indexes valid.
        foreach (var a in expression.Actions.Where(a => a.Kind == UpdateKind.Remove).OrderByDescending(a => a.Path.Parts[^1].Index))
            Remove(item, a.Path);
        return item;
    }

    private static DValue? Parent(Dictionary<string, DValue> item, PathNode path, bool create)
    {
        if (path.Parts.Count == 1) return null;
        if (!item.TryGetValue(path.Root, out var current)) return null;
        for (var i = 1; i < path.Parts.Count - 1; i++)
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
        _ = create;
        return current;
    }

    private static void Set(Dictionary<string, DValue> item, PathNode path, DValue value)
    {
        if (path.Parts.Count == 1) { item[path.Root] = value; return; }
        var parent = Parent(item, path, false) ?? throw BadPath();
        var last = path.Parts[^1];
        if (last.Name is not null)
        {
            if (parent.Type != DT.M) throw BadPath();
            parent.Map[last.Name] = value;
        }
        else
        {
            if (parent.Type != DT.L) throw BadPath();
            if (last.Index < parent.Items.Count) parent.Items[last.Index] = value;
            else parent.Items.Add(value);
        }
    }

    private static void Remove(Dictionary<string, DValue> item, PathNode path)
    {
        if (path.Parts.Count == 1) { item.Remove(path.Root); return; }
        var parent = Parent(item, path, false);
        if (parent is null) return;
        var last = path.Parts[^1];
        if (last.Name is not null) { if (parent.Type == DT.M) parent.Map.Remove(last.Name); }
        else if (parent.Type == DT.L && last.Index < parent.Items.Count) parent.Items.RemoveAt(last.Index);
    }

    private static void Add(Dictionary<string, DValue> item, PathNode path, DValue operand)
    {
        var existing = ExprEval.Lookup(path, item);
        if (operand.Type == DT.N)
        {
            if (existing is not null && existing.Type != DT.N) throw BadType();
            Set(item, path, DValue.N(DNumber.Add(existing?.Num ?? DNumber.Zero, operand.Num, false)));
        }
        else if (operand.IsSet)
        {
            if (existing is null) { Set(item, path, operand.Clone()); return; }
            if (existing.Type != operand.Type) throw AwsException.Invalid("An operand in the update expression has an incorrect data type");
            foreach (var element in operand.Items)
                if (!existing.Items.Any(i => i.ValueEquals(element))) existing.Items.Add(element.Clone());
        }
        else throw AwsException.Invalid($"Incorrect operand type for operator or function; operator: ADD, operand type: {operand.TypeName}");
    }

    private static void Delete(Dictionary<string, DValue> item, PathNode path, DValue operand)
    {
        if (!operand.IsSet) throw AwsException.Invalid($"Incorrect operand type for operator or function; operator: DELETE, operand type: {operand.TypeName}");
        var existing = ExprEval.Lookup(path, item);
        if (existing is null) return;
        if (existing.Type != operand.Type) throw AwsException.Invalid("An operand in the update expression has an incorrect data type");
        existing.Items.RemoveAll(i => operand.Items.Any(o => o.ValueEquals(i)));
        if (existing.Items.Count == 0) Remove(item, path);
    }
}
