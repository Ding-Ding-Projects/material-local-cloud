using System.Text;
using System.Text.Json;

namespace LocalCloud.Desktop.Features;

public enum JsonKind { Null, Bool, Int, Double, String, Object, Array, Any }

/// <summary>The inferred shape of a JSON value. Array elements are merged into one element shape.</summary>
public sealed class JsonShape
{
    public JsonKind Kind { get; set; }
    public JsonShape? Element { get; set; }
    public Dictionary<string, JsonShape> Fields { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> Seen { get; } = new(StringComparer.Ordinal);
    public int Samples { get; set; }
    public bool Nullable { get; set; }
    public string TypeName { get; set; } = "";
    public bool IsOptional(string field) => Seen[field] < Samples;
}

/// <summary>Infers one shape from JSON text and writes it as types for nine targets. No external generator is used.</summary>
public static class QuicktypeEngine
{
    public static readonly IReadOnlyList<string> Targets = ["C#", "TypeScript", "Python", "Go", "Java", "Kotlin", "Swift", "Rust", "JSON Schema"];
    public const int MaxChars = 2 * 1024 * 1024;
    public const int MaxDepth = 64;

    public static string Extension(string target) => target switch { "C#" => "cs", "TypeScript" => "ts", "Python" => "py", "Go" => "go", "Java" => "java", "Kotlin" => "kt", "Swift" => "swift", "Rust" => "rs", _ => "schema.json" };

    public static JsonShape Infer(string json, string rootName = "Root")
    {
        if (json.Length > MaxChars) throw new FormatException("The JSON is larger than " + MaxChars / 1024 + " KiB.");
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = MaxDepth, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var shape = From(doc.RootElement);
        Name(shape, Pascal(rootName), []);
        return shape;
    }

    private static JsonShape From(JsonElement e)
    {
        var s = new JsonShape { Samples = 1 };
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                s.Kind = JsonKind.Object;
                foreach (var p in e.EnumerateObject()) { s.Fields[p.Name] = From(p.Value); s.Seen[p.Name] = 1; }
                break;
            case JsonValueKind.Array:
                s.Kind = JsonKind.Array;
                foreach (var item in e.EnumerateArray()) s.Element = s.Element is null ? From(item) : Merge(s.Element, From(item));
                s.Element ??= new JsonShape { Kind = JsonKind.Any, Samples = 1 };
                break;
            case JsonValueKind.String: s.Kind = JsonKind.String; break;
            case JsonValueKind.True or JsonValueKind.False: s.Kind = JsonKind.Bool; break;
            case JsonValueKind.Number: s.Kind = e.TryGetInt64(out _) ? JsonKind.Int : JsonKind.Double; break;
            default: s.Kind = JsonKind.Null; s.Nullable = true; break;
        }
        return s;
    }

    /// <summary>Merges two shapes of the same position: unequal scalars become <see cref="JsonKind.Any"/>, int and double become double, null makes a shape nullable.</summary>
    public static JsonShape Merge(JsonShape a, JsonShape b)
    {
        if (a.Kind == JsonKind.Null) { b.Nullable = true; b.Samples += a.Samples; return b; }
        if (b.Kind == JsonKind.Null) { a.Nullable = true; a.Samples += b.Samples; return a; }
        var r = new JsonShape { Samples = a.Samples + b.Samples, Nullable = a.Nullable || b.Nullable };
        if (a.Kind == b.Kind)
        {
            r.Kind = a.Kind;
            if (a.Kind == JsonKind.Object)
            {
                foreach (var k in a.Fields.Keys.Union(b.Fields.Keys))
                {
                    var inA = a.Fields.TryGetValue(k, out var fa); var inB = b.Fields.TryGetValue(k, out var fb);
                    r.Fields[k] = inA && inB ? Merge(fa!, fb!) : (inA ? fa! : fb!);
                    r.Seen[k] = (inA ? a.Seen[k] : 0) + (inB ? b.Seen[k] : 0);
                }
            }
            else if (a.Kind == JsonKind.Array) r.Element = a.Element is null ? b.Element : b.Element is null ? a.Element : Merge(a.Element, b.Element);
            return r;
        }
        r.Kind = (a.Kind, b.Kind) is (JsonKind.Int, JsonKind.Double) or (JsonKind.Double, JsonKind.Int) ? JsonKind.Double : JsonKind.Any;
        return r;
    }

    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while",
        "function", "var", "let", "type", "import", "export", "package", "func", "chan", "map", "range", "select", "def", "lambda", "from", "pass", "None", "fun", "val", "when", "object", "init", "self", "Self", "fn", "mod", "pub", "match", "impl", "trait", "where", "final", "synchronized", "throws", "extends", "implements", "native", "transient", "super", "assert",
    };

    /// <summary>Words split on anything that is not a letter or digit and on lower-to-upper changes.</summary>
    public static List<string> Words(string text)
    {
        var words = new List<string>(); var cur = new StringBuilder();
        void Flush() { if (cur.Length > 0) { words.Add(cur.ToString()); cur.Clear(); } }
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (!char.IsLetterOrDigit(c)) { Flush(); continue; }
            if (cur.Length > 0 && char.IsUpper(c) && (char.IsLower(text[i - 1]) || (i + 1 < text.Length && char.IsLower(text[i + 1]) && char.IsUpper(text[i - 1])))) Flush();
            cur.Append(c);
        }
        Flush();
        return words;
    }

    public static string Pascal(string text)
    {
        var s = string.Concat(Words(text).Select(w => w.Length > 1 && w.All(c => char.IsUpper(c) || char.IsDigit(c)) ? char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant() : char.ToUpperInvariant(w[0]) + w[1..]));
        if (s.Length == 0) s = "Value";
        return char.IsDigit(s[0]) ? "N" + s : s;
    }

    public static string Camel(string text) { var p = Pascal(text); var s = char.ToLowerInvariant(p[0]) + p[1..]; return Reserved.Contains(s) ? s + "_" : s; }
    public static string Snake(string text) { var s = string.Join('_', Words(text).Select(w => w.ToLowerInvariant())); if (s.Length == 0) s = "value"; if (char.IsDigit(s[0])) s = "n_" + s; return Reserved.Contains(s) ? s + "_" : s; }

    public static string Singular(string name) => name.EndsWith("ies", StringComparison.Ordinal) && name.Length > 3 ? name[..^3] + "y" : name.EndsWith("ses", StringComparison.Ordinal) ? name[..^2] : name.EndsWith('s') && !name.EndsWith("ss", StringComparison.Ordinal) && name.Length > 1 ? name[..^1] : name;

    private static void Name(JsonShape s, string name, HashSet<string> used)
    {
        if (s.Kind == JsonKind.Object)
        {
            var n = name; var i = 2; while (!used.Add(n)) n = name + i++;
            s.TypeName = n;
            foreach (var (k, v) in s.Fields) Name(v, Pascal(k), used);
        }
        else if (s.Kind == JsonKind.Array && s.Element is not null) Name(s.Element, Singular(name), used);
    }

    /// <summary>All object shapes in declaration order, parents before children.</summary>
    public static List<JsonShape> Objects(JsonShape root)
    {
        var list = new List<JsonShape>();
        void Walk(JsonShape s)
        {
            if (s.Kind == JsonKind.Object) { list.Add(s); foreach (var f in s.Fields.Values) Walk(f); }
            else if (s.Kind == JsonKind.Array && s.Element is not null) Walk(s.Element);
        }
        Walk(root);
        return list;
    }

    public static string Generate(string target, JsonShape root, string rootName = "Root", string? @namespace = null)
    {
        var sb = new StringBuilder();
        switch (target)
        {
            case "C#": CSharp(sb, root, rootName, @namespace); break;
            case "TypeScript": TypeScript(sb, root); break;
            case "Python": Python(sb, root); break;
            case "Go": Go(sb, root); break;
            case "Java": Java(sb, root); break;
            case "Kotlin": Kotlin(sb, root); break;
            case "Swift": Swift(sb, root); break;
            case "Rust": Rust(sb, root); break;
            case "JSON Schema": return Schema(root, rootName);
            default: throw new ArgumentException("Unknown target: " + target, nameof(target));
        }
        return sb.ToString();
    }

    public static string FromJson(string target, string json, string rootName = "Root") => Generate(target, Infer(json, rootName), rootName);

    private static string Ind(int n) => new(' ', n);
    private static string Lit(string s) => JsonSerializer.Serialize(s);

    // C#
    private static string CsType(JsonShape s, bool optional)
    {
        var t = s.Kind switch { JsonKind.Bool => "bool", JsonKind.Int => "long", JsonKind.Double => "double", JsonKind.String => "string", JsonKind.Object => s.TypeName, JsonKind.Array => "List<" + CsType(s.Element!, false) + ">", _ => "JsonElement" };
        var reference = s.Kind is JsonKind.String or JsonKind.Object or JsonKind.Array or JsonKind.Any;
        return optional || s.Nullable ? (t.EndsWith('?') || (reference && t == "JsonElement") ? t : t + "?") : t;
    }
    private static void CSharp(StringBuilder sb, JsonShape root, string rootName, string? ns)
    {
        sb.AppendLine("using System.Text.Json;").AppendLine("using System.Text.Json.Serialization;").AppendLine();
        if (!string.IsNullOrWhiteSpace(ns)) sb.Append("namespace ").Append(ns).AppendLine(";").AppendLine();
        if (root.Kind != JsonKind.Object) sb.Append("// Root value: ").AppendLine(CsType(root, false)).AppendLine();
        foreach (var o in Objects(root))
        {
            sb.Append("public sealed record ").Append(o.TypeName).AppendLine("(");
            var props = o.Fields.Select(f => Ind(4) + "[property: JsonPropertyName(" + Lit(f.Key) + ")] " + CsType(f.Value, o.IsOptional(f.Key)) + " " + Escape(Pascal(f.Key), "@")).ToList();
            sb.AppendLine(string.Join(",\n", props)).AppendLine(");").AppendLine();
        }
    }
    private static string Escape(string name, string prefix) => Reserved.Contains(name) ? prefix + name : name;

    // TypeScript
    private static string TsType(JsonShape s)
    {
        var t = s.Kind switch { JsonKind.Bool => "boolean", JsonKind.Int or JsonKind.Double => "number", JsonKind.String => "string", JsonKind.Object => s.TypeName, JsonKind.Array => (s.Element!.Kind == JsonKind.Any ? "unknown" : TsType(s.Element)) + "[]", JsonKind.Null => "null", _ => "unknown" };
        return s.Nullable && s.Kind != JsonKind.Null ? t + " | null" : t;
    }
    private static void TypeScript(StringBuilder sb, JsonShape root)
    {
        foreach (var o in Objects(root))
        {
            sb.Append("export interface ").Append(o.TypeName).AppendLine(" {");
            foreach (var (k, v) in o.Fields) sb.Append(Ind(2)).Append(System.Text.RegularExpressions.Regex.IsMatch(k, "^[A-Za-z_$][A-Za-z0-9_$]*$") ? k : Lit(k)).Append(o.IsOptional(k) ? "?" : "").Append(": ").Append(TsType(v)).AppendLine(";");
            sb.AppendLine("}").AppendLine();
        }
        if (root.Kind != JsonKind.Object) sb.Append("export type Root = ").Append(TsType(root)).AppendLine(";");
    }

    // Python
    private static string PyType(JsonShape s)
    {
        var t = s.Kind switch { JsonKind.Bool => "bool", JsonKind.Int => "int", JsonKind.Double => "float", JsonKind.String => "str", JsonKind.Object => s.TypeName, JsonKind.Array => "list[" + PyType(s.Element!) + "]", JsonKind.Null => "None", _ => "Any" };
        return s.Nullable && s.Kind is not (JsonKind.Null or JsonKind.Any) ? t + " | None" : t;
    }
    private static void Python(StringBuilder sb, JsonShape root)
    {
        sb.AppendLine("from __future__ import annotations").AppendLine("from dataclasses import dataclass").AppendLine("from typing import Any").AppendLine();
        foreach (var o in Objects(root).AsEnumerable().Reverse())
        {
            sb.AppendLine("@dataclass").Append("class ").Append(o.TypeName).AppendLine(":");
            if (o.Fields.Count == 0) sb.Append(Ind(4)).AppendLine("pass");
            // Required fields first: dataclass fields without defaults cannot follow fields with defaults.
            foreach (var (k, v) in o.Fields.OrderBy(f => o.IsOptional(f.Key))) sb.Append(Ind(4)).Append(Snake(k)).Append(": ").Append(o.IsOptional(k) && !PyType(v).EndsWith("None") ? PyType(v) + " | None" : PyType(v)).AppendLine(o.IsOptional(k) ? " = None" : "");
            sb.AppendLine();
        }
    }

    // Go
    private static string GoType(JsonShape s, bool optional)
    {
        var t = s.Kind switch { JsonKind.Bool => "bool", JsonKind.Int => "int64", JsonKind.Double => "float64", JsonKind.String => "string", JsonKind.Object => s.TypeName, JsonKind.Array => "[]" + GoType(s.Element!, false), _ => "interface{}" };
        return (optional || s.Nullable) && s.Kind is JsonKind.Bool or JsonKind.Int or JsonKind.Double or JsonKind.String or JsonKind.Object ? "*" + t : t;
    }
    private static void Go(StringBuilder sb, JsonShape root)
    {
        sb.AppendLine("package model").AppendLine();
        foreach (var o in Objects(root))
        {
            sb.Append("type ").Append(o.TypeName).AppendLine(" struct {");
            foreach (var (k, v) in o.Fields) sb.Append('\t').Append(Pascal(k)).Append(' ').Append(GoType(v, o.IsOptional(k))).Append(" `json:").Append(Lit(k + (o.IsOptional(k) ? ",omitempty" : ""))).AppendLine("`");
            sb.AppendLine("}").AppendLine();
        }
    }

    // Java (records)
    private static string JavaType(JsonShape s)
        => s.Kind switch { JsonKind.Bool => s.Nullable ? "Boolean" : "boolean", JsonKind.Int => s.Nullable ? "Long" : "long", JsonKind.Double => s.Nullable ? "Double" : "double", JsonKind.String => "String", JsonKind.Object => s.TypeName, JsonKind.Array => "java.util.List<" + JavaBoxed(s.Element!) + ">", _ => "Object" };
    private static string JavaBoxed(JsonShape s) => s.Kind switch { JsonKind.Bool => "Boolean", JsonKind.Int => "Long", JsonKind.Double => "Double", _ => JavaType(s) };
    private static void Java(StringBuilder sb, JsonShape root)
    {
        sb.AppendLine("import com.fasterxml.jackson.annotation.JsonProperty;").AppendLine();
        foreach (var o in Objects(root))
        {
            sb.Append("public record ").Append(o.TypeName).AppendLine("(");
            sb.AppendLine(string.Join(",\n", o.Fields.Select(f => Ind(4) + "@JsonProperty(" + Lit(f.Key) + ") " + (o.IsOptional(f.Key) ? JavaBoxed(f.Value) : JavaType(f.Value)) + " " + Camel(f.Key)))).AppendLine(") {}").AppendLine();
        }
    }

    // Kotlin
    private static string KtType(JsonShape s, bool optional)
    {
        var t = s.Kind switch { JsonKind.Bool => "Boolean", JsonKind.Int => "Long", JsonKind.Double => "Double", JsonKind.String => "String", JsonKind.Object => s.TypeName, JsonKind.Array => "List<" + KtType(s.Element!, false) + ">", _ => "Any" };
        return optional || s.Nullable ? t + "?" : t;
    }
    private static void Kotlin(StringBuilder sb, JsonShape root)
    {
        sb.AppendLine("import kotlinx.serialization.SerialName").AppendLine("import kotlinx.serialization.Serializable").AppendLine();
        foreach (var o in Objects(root))
        {
            sb.AppendLine("@Serializable").Append("data class ").Append(o.TypeName).AppendLine("(");
            sb.AppendLine(string.Join(",\n", o.Fields.Select(f => Ind(4) + "@SerialName(" + Lit(f.Key) + ") val " + Camel(f.Key) + ": " + KtType(f.Value, o.IsOptional(f.Key)) + (o.IsOptional(f.Key) ? " = null" : "")))).AppendLine(")").AppendLine();
        }
    }

    // Swift
    private static string SwiftType(JsonShape s, bool optional)
    {
        var t = s.Kind switch { JsonKind.Bool => "Bool", JsonKind.Int => "Int", JsonKind.Double => "Double", JsonKind.String => "String", JsonKind.Object => s.TypeName, JsonKind.Array => "[" + SwiftType(s.Element!, false) + "]", _ => "String" };
        return optional || s.Nullable ? t + "?" : t;
    }
    private static void Swift(StringBuilder sb, JsonShape root)
    {
        sb.AppendLine("import Foundation").AppendLine();
        foreach (var o in Objects(root))
        {
            sb.Append("struct ").Append(o.TypeName).AppendLine(": Codable {");
            foreach (var (k, v) in o.Fields) sb.Append(Ind(4)).Append("let ").Append(Camel(k)).Append(": ").AppendLine(SwiftType(v, o.IsOptional(k)));
            sb.AppendLine().Append(Ind(4)).AppendLine("enum CodingKeys: String, CodingKey {");
            foreach (var (k, _) in o.Fields) sb.Append(Ind(8)).Append("case ").Append(Camel(k)).Append(" = ").AppendLine(Lit(k));
            if (o.Fields.Count == 0) sb.Append(Ind(8)).AppendLine("case _empty");
            sb.Append(Ind(4)).AppendLine("}").AppendLine("}").AppendLine();
        }
    }

    // Rust
    private static string RsType(JsonShape s, bool optional)
    {
        var t = s.Kind switch { JsonKind.Bool => "bool", JsonKind.Int => "i64", JsonKind.Double => "f64", JsonKind.String => "String", JsonKind.Object => s.TypeName, JsonKind.Array => "Vec<" + RsType(s.Element!, false) + ">", _ => "serde_json::Value" };
        return (optional || s.Nullable) && t != "serde_json::Value" ? "Option<" + t + ">" : t;
    }
    private static void Rust(StringBuilder sb, JsonShape root)
    {
        sb.AppendLine("use serde::{Deserialize, Serialize};").AppendLine();
        foreach (var o in Objects(root))
        {
            sb.AppendLine("#[derive(Debug, Clone, Serialize, Deserialize)]").Append("pub struct ").Append(o.TypeName).AppendLine(" {");
            foreach (var (k, v) in o.Fields)
            {
                var field = Snake(k);
                if (field != k) sb.Append(Ind(4)).Append("#[serde(rename = ").Append(Lit(k)).AppendLine(")]");
                if (o.IsOptional(k)) sb.Append(Ind(4)).AppendLine("#[serde(default, skip_serializing_if = \"Option::is_none\")]");
                sb.Append(Ind(4)).Append("pub ").Append(field).Append(": ").Append(RsType(v, o.IsOptional(k))).AppendLine(",");
            }
            sb.AppendLine("}").AppendLine();
        }
    }

    // JSON Schema
    private static System.Text.Json.Nodes.JsonNode SchemaOf(JsonShape s)
    {
        var o = new System.Text.Json.Nodes.JsonObject();
        string? type = s.Kind switch { JsonKind.Bool => "boolean", JsonKind.Int => "integer", JsonKind.Double => "number", JsonKind.String => "string", JsonKind.Object => "object", JsonKind.Array => "array", JsonKind.Null => "null", _ => null };
        if (type is not null) o["type"] = s.Nullable && s.Kind != JsonKind.Null ? new System.Text.Json.Nodes.JsonArray(type, "null") : type;
        if (s.Kind == JsonKind.Object)
        {
            var props = new System.Text.Json.Nodes.JsonObject(); var req = new System.Text.Json.Nodes.JsonArray();
            foreach (var (k, v) in s.Fields) { props[k] = SchemaOf(v); if (!s.IsOptional(k)) req.Add(k); }
            o["properties"] = props; if (req.Count > 0) o["required"] = req; o["additionalProperties"] = true;
        }
        else if (s.Kind == JsonKind.Array && s.Element is not null) o["items"] = SchemaOf(s.Element);
        return o;
    }
    public static string Schema(JsonShape root, string title)
    {
        var node = (System.Text.Json.Nodes.JsonObject)SchemaOf(root);
        var result = new System.Text.Json.Nodes.JsonObject { ["$schema"] = "https://json-schema.org/draft/2020-12/schema", ["title"] = title };
        foreach (var kv in node.ToList()) { node.Remove(kv.Key); result[kv.Key] = kv.Value; }
        return result.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}
