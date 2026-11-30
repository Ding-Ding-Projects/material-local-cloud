using System.Text.Json;
using LocalCloud.Desktop.Features;

namespace LocalCloud.Features.A;

internal static class QuicktypeChecks
{
    private const string Json = "{\"id\":1,\"user_name\":\"Ada\",\"tags\":[\"a\"],\"address\":{\"city\":\"L\",\"zip\":null},\"orders\":[{\"sku\":\"x\",\"qty\":2},{\"sku\":\"y\",\"qty\":2.5,\"note\":\"gift\"}],\"class\":true}";

    public static Task Run(Action<string, bool> check)
    {
        var shape = QuicktypeEngine.Infer(Json);
        var objects = QuicktypeEngine.Objects(shape).Select(o => o.TypeName).ToList();
        check("quicktype: nested objects named from properties", objects.SequenceEqual(["Root", "Address", "Order"]));
        var order = QuicktypeEngine.Objects(shape).First(o => o.TypeName == "Order");
        check("quicktype: int and double merge to double, missing field optional", order.Fields["qty"].Kind == JsonKind.Double && order.IsOptional("note") && !order.IsOptional("sku"));
        check("quicktype: null makes the field nullable", shape.Fields["address"].Fields["zip"].Nullable);
        foreach (var t in QuicktypeEngine.Targets) check("quicktype: " + t + " generates non-empty output", QuicktypeEngine.Generate(t, shape).Length > 40);
        var cs = QuicktypeEngine.Generate("C#", shape);
        check("quicktype: C# keeps wire names and handles keyword", cs.Contains("JsonPropertyName(\"user_name\")") && cs.Contains("bool Class") && cs.Contains("List<Order> Orders"));
        check("quicktype: C# optional field is nullable", cs.Contains("string? Note"));
        var ts = QuicktypeEngine.Generate("TypeScript", shape);
        check("quicktype: TypeScript optional marker and arrays", ts.Contains("note?: string;") && ts.Contains("orders: Order[];") && ts.Contains("zip: null;"));
        var py = QuicktypeEngine.Generate("Python", shape);
        check("quicktype: Python dataclass puts required fields first", py.Contains("class Order:") && py.IndexOf("sku: str", StringComparison.Ordinal) < py.IndexOf("note: str | None = None", StringComparison.Ordinal));
        check("quicktype: Go json tags and pointers", QuicktypeEngine.Generate("Go", shape).Contains("Note *string `json:\"note,omitempty\"`"));
        check("quicktype: Rust renames keyword and snake cases", QuicktypeEngine.Generate("Rust", shape) is var rs && rs.Contains("rename = \"user_name\"") == false && rs.Contains("pub user_name: String") && rs.Contains("pub class_: bool") && rs.Contains("rename = \"class\""));
        check("quicktype: Kotlin and Swift codable", QuicktypeEngine.Generate("Kotlin", shape).Contains("@SerialName(\"user_name\") val userName: String") && QuicktypeEngine.Generate("Swift", shape).Contains("case userName = \"user_name\""));
        var schema = JsonDocument.Parse(QuicktypeEngine.Generate("JSON Schema", shape)).RootElement;
        check("quicktype: schema is valid JSON with required list", schema.GetProperty("properties").GetProperty("orders").GetProperty("items").GetProperty("required").GetArrayLength() == 2);
        check("quicktype: schema marks required properties", schema.GetProperty("required").EnumerateArray().Any(x => x.GetString() == "id") && schema.GetProperty("$schema").GetString()!.Contains("2020-12"));
        check("quicktype: empty and top-level array", QuicktypeEngine.Generate("TypeScript", QuicktypeEngine.Infer("[]")).Contains("unknown[]") && QuicktypeEngine.Objects(QuicktypeEngine.Infer("[{\"a\":1},{\"a\":2}]")).Count == 1);
        check("quicktype: mixed scalar becomes any", QuicktypeEngine.Infer("[1,\"a\"]").Element!.Kind == JsonKind.Any);
        check("quicktype: invalid JSON throws a parse error", Throws(() => QuicktypeEngine.Infer("{bad")));
        check("quicktype: oversized input refused", Throws(() => QuicktypeEngine.Infer(new string(' ', QuicktypeEngine.MaxChars + 1))));
        check("quicktype: depth bounded", Throws(() => QuicktypeEngine.Infer(new string('[', 200) + new string(']', 200))));
        check("quicktype: naming helpers", QuicktypeEngine.Pascal("user_name") == "UserName" && QuicktypeEngine.Camel("HTTPServer") == "httpServer" && QuicktypeEngine.Snake("userName") == "user_name" && QuicktypeEngine.Singular("categories") == "category" && QuicktypeEngine.Pascal("123abc") == "N123abc");
        // tree editing
        var doc = "{\"a\":{\"b\":[1,2]},\"c\":\"x\"}";
        check("tree: set a nested value", JsonTreeEdit.Get(JsonTreeEdit.Parse(JsonTreeEdit.Set(doc, ["a", "b", "1"], "9")), ["a", "b", "1"])!.GetValue<int>() == 9);
        check("tree: set a bare word stores a string", JsonTreeEdit.Get(JsonTreeEdit.Parse(JsonTreeEdit.Set(doc, ["c"], "hello")), ["c"])!.GetValue<string>() == "hello");
        check("tree: remove an array item", JsonTreeEdit.Get(JsonTreeEdit.Parse(JsonTreeEdit.Remove(doc, ["a", "b", "0"])), ["a", "b"])!.AsArray().Count == 1);
        check("tree: add a property and an item", JsonTreeEdit.Parse(JsonTreeEdit.Add(doc, [], "d", "true"))!["d"]!.GetValue<bool>() && JsonTreeEdit.Get(JsonTreeEdit.Parse(JsonTreeEdit.Add(doc, ["a", "b"], "", "3")), ["a", "b"])!.AsArray().Count == 3);
        check("tree: duplicate property refused", Throws(() => JsonTreeEdit.Add(doc, [], "c", "1")));
        check("tree: missing path refused", Throws(() => JsonTreeEdit.Set(doc, ["zzz", "q"], "1")));
        return Task.CompletedTask;
    }

    private static bool Throws(Action a) { try { a(); return false; } catch { return true; } }
}
