using System.Text.Json;
using System.Text.Json.Nodes;

namespace LocalCloud.Desktop.Features;

/// <summary>Edits on a JSON document addressed by a path of property names and array indexes. Every edit returns the new document text.</summary>
public static class JsonTreeEdit
{
    public static JsonNode? Parse(string json) => JsonNode.Parse(json, null, new JsonDocumentOptions { MaxDepth = QuicktypeEngine.MaxDepth, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });

    public static string Format(JsonNode? node) => node is null ? "null" : node.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    public static JsonNode? Get(JsonNode? root, IReadOnlyList<string> path)
    {
        var node = root;
        foreach (var segment in path)
        {
            node = node switch { JsonObject o => o[segment], JsonArray a when int.TryParse(segment, out var i) && i >= 0 && i < a.Count => a[i], _ => throw new KeyNotFoundException("No value at " + string.Join("/", path)) };
        }
        return node;
    }

    private static (JsonNode Parent, string Last) ParentOf(JsonNode? root, IReadOnlyList<string> path)
    {
        if (path.Count == 0) throw new InvalidOperationException("The root has no parent.");
        var parent = Get(root, path.Take(path.Count - 1).ToList()) ?? throw new KeyNotFoundException("No value at " + string.Join("/", path));
        return (parent, path[^1]);
    }

    /// <summary>Replaces the value at the path with the given JSON text (a bare word that is not JSON is stored as a string).</summary>
    public static string Set(string document, IReadOnlyList<string> path, string valueJson)
    {
        var root = Parse(document); JsonNode? value;
        try { value = Parse(valueJson); } catch (JsonException) { value = JsonValue.Create(valueJson); }
        if (path.Count == 0) return Format(value);
        var (parent, last) = ParentOf(root, path);
        if (parent is JsonObject o) o[last] = value;
        else if (parent is JsonArray a && int.TryParse(last, out var i) && i >= 0 && i < a.Count) a[i] = value;
        else throw new KeyNotFoundException("No value at " + string.Join("/", path));
        return Format(root);
    }

    public static string Remove(string document, IReadOnlyList<string> path)
    {
        var root = Parse(document);
        if (path.Count == 0) throw new InvalidOperationException("The root cannot be removed.");
        var (parent, last) = ParentOf(root, path);
        if (parent is JsonObject o) o.Remove(last);
        else if (parent is JsonArray a && int.TryParse(last, out var i) && i >= 0 && i < a.Count) a.RemoveAt(i);
        return Format(root);
    }

    /// <summary>Adds a property to the object at the path, or appends an item when the target is an array (the name is ignored).</summary>
    public static string Add(string document, IReadOnlyList<string> path, string name, string valueJson)
    {
        var root = Parse(document); var target = Get(root, path);
        JsonNode? value; try { value = Parse(valueJson); } catch (JsonException) { value = JsonValue.Create(valueJson); }
        switch (target)
        {
            case JsonObject o:
                if (string.IsNullOrEmpty(name)) throw new ArgumentException("A property name is required.");
                if (o.ContainsKey(name)) throw new ArgumentException("The property already exists: " + name);
                o[name] = value; break;
            case JsonArray a: a.Add(value); break;
            default: throw new InvalidOperationException("Only an object or an array can take a new value.");
        }
        return Format(root);
    }

    public static string Describe(JsonNode? node) => node switch
    {
        null => "null", JsonObject o => "{" + o.Count + "}", JsonArray a => "[" + a.Count + "]", JsonValue v => v.ToJsonString(), _ => "",
    };
}
