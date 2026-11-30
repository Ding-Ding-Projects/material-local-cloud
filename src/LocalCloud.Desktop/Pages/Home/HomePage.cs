using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Home;

/// <summary>
/// The home of the console: the engine and its real state, calls, recent services, service health, usage and what just
/// happened. Widgets can be added, removed and reordered; the choice is saved and restored.
/// </summary>
[Page("home", 10, "home.title", Icon = 0xe9b0)]
public sealed class HomePage : PageBase
{
    private static readonly string[] DefaultOrder = ["engine", "calls", "recent", "health", "usage", "happened"];
    private readonly Dictionary<string, HomeWidget> _widgets = new();
    private WidgetGrid _grid = new();
    private bool _editing, _refreshing;
    private HomeData? _last;

    public override IReadOnlyDictionary<string, Str> Strings => HomeStrings.All;

    private HomeWidget Make(string id) => id switch
    {
        "engine" => new EngineWidget(), "calls" => new CallsWidget(), "recent" => new RecentWidget(), "health" => new HealthWidget(),
        "usage" => new UsageWidget(), _ => new HappenedWidget(),
    };

    private IReadOnlyList<string> Order()
    {
        var saved = Context.Settings.GetList("home.widgets");
        if (saved.Count == 0 && !Context.Settings.GetBool("home.widgets.set", false)) return DefaultOrder;
        return saved.Where(DefaultOrder.Contains).Distinct().ToList();
    }

    private void SaveOrder(IEnumerable<string> ids) { Context.Settings.Set("home.widgets.set", true); Context.Settings.Set("home.widgets", ids); }

    public override FrameworkElement Build()
    {
        _widgets.Clear();
        _grid = new WidgetGrid();
        var body = Fill();
        var edit = Ui.Action(Loc.T(_editing ? "home.done" : "home.customize"), () => { _editing = !_editing; Context.Rebuild?.Invoke(); }, _editing ? "Filled" : "Outlined");
        var add = Ui.Action(Loc.T("home.add"), ShowAdd, "Filled", 0xe145);
        var reset = Ui.Action(Loc.T("home.reset"), () => { Context.Settings.Remove("home.widgets"); Context.Settings.Remove("home.widgets.set"); Context.Rebuild?.Invoke(); }, "Outlined");
        var frame = Ui.PageFrame(Loc.T("home.title"), Loc.T("home.help"), body, null, null, reset, edit, add);
        if (_last is not null) Apply(_last);
        Refresh();
        return frame;
    }

    private FrameworkElement Fill()
    {
        var order = Order();
        var index = 0;
        foreach (var id in order)
        {
            var w = Make(id); w.Context = Context; _widgets[id] = w;
            var card = w.Build();
            WidgetGrid.SetSpan(card, w.Span);
            var host = new Grid();
            host.Children.Add(card);
            if (_editing) host.Children.Add(EditBar(id, order));
            WidgetGrid.SetSpan(host, w.Span);
            _grid.Children.Add(host);
            Motion.Enter(host, "card", index++);
        }
        if (order.Count == 0) _grid.Children.Add(new Border { Child = Ui.Muted(Loc.T("home.empty")), Padding = new Thickness(0, 12, 0, 0) });
        return _grid;
    }

    /// <summary>Move earlier, move later and remove, shown on each widget while customising.</summary>
    private FrameworkElement EditBar(string id, IReadOnlyList<string> order)
    {
        var i = order.ToList().IndexOf(id);
        var title = Loc.T(_widgets[id].TitleKey);
        void Move(int by) { var l = order.ToList(); l.RemoveAt(i); l.Insert(Math.Clamp(i + by, 0, l.Count), id); SaveOrder(l); Context.Rebuild?.Invoke(); }
        var earlier = Ui.IconButton(0xe5c4, Loc.T("home.moveEarlier", title), () => Move(-1)); earlier.IsEnabled = i > 0;
        var later = Ui.IconButton(0xe5c8, Loc.T("home.moveLater", title), () => Move(1)); later.IsEnabled = i < order.Count - 1;
        var remove = Ui.IconButton(0xe5cd, Loc.T("home.remove", title), () => { SaveOrder(order.Where(x => x != id)); Context.Rebuild?.Invoke(); });
        var bar = Ui.Card(Ui.Row(earlier, later, remove), "S1", 2, "Ln");
        bar.HorizontalAlignment = HorizontalAlignment.Right; bar.VerticalAlignment = VerticalAlignment.Top; bar.Margin = new Thickness(0, 8, 8, 0); bar.CornerRadius = Tokens.Pill;
        return bar;
    }

    private void ShowAdd()
    {
        var shown = Order();
        var menu = new MenuPanel();
        var any = false;
        foreach (var id in DefaultOrder.Where(x => !shown.Contains(x)))
        {
            any = true;
            var captured = id;
            menu.Item(Loc.T(Make(id).TitleKey), 0xe145, () => { SaveOrder(shown.Append(captured)); Context.Rebuild?.Invoke(); });
        }
        if (!any) menu.Heading(Loc.T("home.allShown"));
        if (_grid.Parent is FrameworkElement anchor) Popups.Show(anchor, menu, 280, PlacementMode.Mouse);
    }

    public override async void Refresh()
    {
        if (_refreshing) return;
        _refreshing = true;
        // Results are applied through the dispatcher the page lives on, whatever thread the awaited work resumes on.
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        try
        {
            var data = await HomeData.LoadAsync(Context.Engine).ConfigureAwait(false);
            await dispatcher.InvokeAsync(() => { _last = data; Apply(data); });
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or IOException or UnauthorizedAccessException or FormatException)
        {
            await dispatcher.InvokeAsync(() => Apply(new HomeData { State = Context.Engine.State }));
        }
        finally { _refreshing = false; }
    }

    private void Apply(HomeData data) { foreach (var w in _widgets.Values) w.Update(data); }
}
