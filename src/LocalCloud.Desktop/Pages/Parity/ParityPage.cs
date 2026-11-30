using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Parity;

internal static class ParityStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["par.title"] = new("Feature inventory", "功能清單"),
        ["par.help"] = new("Every required feature, its real state and what is missing. Nothing is marked built without a check that ran.", "每項必要功能的真實狀態和缺少的部分。沒有執行過的檢查,就不會標為已完成。"),
        ["par.filter"] = new("Filter features", "篩選功能"),
        ["par.built"] = new("Built", "已完成"), ["par.partial"] = new("Partial", "部分完成"), ["par.unbuilt"] = new("Not built", "未完成"),
        ["par.gap"] = new("Missing: {0}", "缺少:{0}"), ["par.empty"] = new("No feature matches.", "沒有符合的功能。"), ["par.total"] = new("{0} features", "{0} 項功能"),
        ["par.check"] = new("Check: {0}", "檢查:{0}"),
    };
}

[Page("parity", 80, "par.title", Icon = 0xf0c5, Group = "system")]
public sealed class ParityPage : PageBase
{
    private sealed record Row(string Id, string Name, string State, string Gap, string Check);
    private static List<Row>? _rows;
    public override IReadOnlyDictionary<string, Str> Strings => ParityStrings.All;

    private static List<Row> Load()
    {
        if (_rows is not null) return _rows;
        var list = new List<Row>();
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("product-features.json");
            if (stream is not null)
                foreach (var e in JsonDocument.Parse(stream).RootElement.EnumerateArray())
                    list.Add(new(e.GetProperty("id").GetString() ?? "", e.GetProperty("name").GetString() ?? "", e.GetProperty("state").GetString() ?? "unbuilt", e.TryGetProperty("gap", out var g) ? g.GetString() ?? "" : "", e.TryGetProperty("check", out var c) ? c.GetString() ?? "" : ""));
        }
        catch (JsonException) { }
        return _rows = list;
    }

    public override FrameworkElement Build()
    {
        var all = Load();
        var search = new SearchBox(Loc.T("par.filter"), Loc.T("par.filter"));
        var list = new StackPanel();
        var summary = Ui.Muted("");
        void Render()
        {
            list.Children.Clear();
            var shown = all.Where(r => search.Matches(r.Id + " " + r.Name + " " + r.State + " " + r.Gap)).ToList();
            summary.Text = Loc.T("par.total", shown.Count) + "  " + Loc.T("par.built") + " " + shown.Count(r => r.State == "built") + "  " + Loc.T("par.partial") + " " + shown.Count(r => r.State == "partial") + "  " + Loc.T("par.unbuilt") + " " + shown.Count(r => r.State == "unbuilt");
            if (shown.Count == 0) list.Children.Add(Ui.Muted(Loc.T("par.empty")));
            var i = 0;
            foreach (var r in shown)
            {
                var (fill, fore, key) = r.State switch { "built" => ("GoodC", "Good", "par.built"), "partial" => ("WarnC", "Warn", "par.partial"), _ => ("BadC", "Bad", "par.unbuilt") };
                var name = Ui.Text(r.Name, Tokens.Type.Body, "Tx", FontWeights.Medium); name.Tag = "literal";
                var pill = Ui.Pill(Loc.T(key), fill, fore); pill.Margin = new Thickness(0, 0, 12, 0);
                var head = Ui.Row(pill, name);
                var col = new StackPanel { Children = { head } };
                if (r.Gap.Length > 0) { var g = Ui.Muted(Loc.T("par.gap", Wording.Apply(r.Gap))); g.Margin = new Thickness(0, 4, 0, 0); col.Children.Add(g); }
                if (r.Check.Length > 0) { var c = Ui.Muted(Loc.T("par.check", Wording.Apply(r.Check))); col.Children.Add(c); }
                var card = Ui.Card(col, "S1", 12); card.Margin = new Thickness(0, 0, 0, 8); card.CornerRadius = Tokens.Sm;
                list.Children.Add(card);
                Motion.Enter(card, "list-stagger", Math.Min(i++, 10));
            }
        }
        search.Changed += Render;
        Render();
        return Ui.PageFrame(Loc.T("par.title"), Loc.T("par.help"), Ui.Column(12, search, summary, list));
    }
}
