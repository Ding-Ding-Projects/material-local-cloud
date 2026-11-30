using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Client;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Kit;

/// <summary>
/// The base of a service page: its own left navigation, a flash bar for outcomes, one section shown at a time, and the common
/// engine states (stopped, denied, not built, unreachable). A section builds its whole view and registers a quiet reload.
/// </summary>
public abstract class ConsolePage : PageBase
{
    private Flashbar _flash = new();
    private Border _host = new();
    private Action? _reload;
    private DateTime _last = DateTime.MinValue;
    private string _current = "";

    protected abstract string DefaultSection { get; }
    protected abstract IReadOnlyList<NavGroup> Groups();
    protected abstract FrameworkElement Section(string key);
    /// <summary>The page title key, for the breadcrumb.</summary>
    protected abstract string ProductKey { get; }

    public string CurrentSection => _current;
    public Flashbar Flash => _flash;
    public override IReadOnlyList<NavGroup>? Nav => Groups();
    public override string? NavSelected => _current;
    public override void NavGo(string key) => Go(key);

    /// <summary>The engine client, or null while the engine is not running.</summary>
    public EngineClient? Client => Context.Engine.State == EngineState.Running ? Context.Engine.Client : null;
    public string Region => Context.Engine.Region;
    public string Account => Context.Engine.Connection?.Account ?? "";

    public override FrameworkElement Build()
    {
        _flash = new Flashbar(); _host = new Border();
        if (_current.Length == 0) _current = DefaultSection;
        _reload = null; _host.Child = Section(_current);
        var column = new StackPanel { Margin = new Thickness(24, 16, 24, 24), HorizontalAlignment = HorizontalAlignment.Stretch };
        column.Children.Add(_flash);
        column.Children.Add(_host);
        Motion.Enter(column, "page-entry");
        return Ui.Paint(new Border { Child = Ui.Scroll(column) }, Border.BackgroundProperty, "Bg");
    }

    /// <summary>Shows another section of this service.</summary>
    public void Go(string key)
    {
        _current = key; _reload = null;
        _host.Child = Section(key);
        NavChanged?.Invoke();
    }

    /// <summary>Sections call this once so the shell's two-second refresh keeps their list current.</summary>
    protected void OnReload(Action quiet) { _reload = quiet; }

    public override void Refresh()
    {
        if (_reload is null || (DateTime.UtcNow - _last).TotalSeconds < 4) return;
        _last = DateTime.UtcNow;
        _reload();
    }

    /// <summary>The page frame of a section: breadcrumbs, header with count, info link and actions, a help line, a scope line and the body.</summary>
    protected FrameworkElement Frame(string title, string help, UIElement body, int? count = null, Action? info = null, params UIElement[] actions)
    {
        var column = new StackPanel();
        column.Children.Add(Ui.Breadcrumbs((Loc.T("crumb.home"), () => Ui.Navigate?.Invoke("home")), (Loc.T(ProductKey), () => Go(DefaultSection)), (title, null)));
        column.Children.Add(PageHeader.Create(title, count, info, actions));
        var h = Ui.Muted(help); h.Margin = new Thickness(0, -4, 0, 4);
        column.Children.Add(h);
        var scope = Ui.Text(Context.Engine.State == EngineState.Running ? $"{Region}  ·  {Account}" : "-", Tokens.Type.Caption, "Mut", mono: true, wrap: false);
        scope.Tag = "literal"; scope.Margin = new Thickness(0, 0, 0, 12);
        column.Children.Add(scope);
        column.Children.Add(body);
        return column;
    }

    public void Say(string kind, string text)
    {
        while (_flash.Children.Count >= 3) _flash.Children.RemoveAt(0);
        _flash.Add(kind, text);
    }

    public static string Describe(Exception e) => e switch
    {
        EngineException { Code: "NotImplemented" } => Loc.T("kit.notBuilt"),
        EngineException x when x.Status == 403 || x.Code.StartsWith("AccessDenied", StringComparison.Ordinal) || x.Code == "UnauthorizedOperation" => Loc.T("kit.denied") + " " + x.Message,
        EngineException x => x.Code + ": " + x.Message,
        HttpRequestException or TaskCanceledException => Loc.T("kit.unreachable"),
        _ => e.Message,
    };

    /// <summary>Runs engine work, reports a failure as a flash message and returns whether it worked.</summary>
    public async Task<bool> Do(Func<Task> work, string? success = null)
    {
        if (Client is null) { Say("warn", Loc.T("kit.stopped")); return false; }
        try { await work(); if (success is not null) Say("good", success); return true; }
        catch (Exception e) when (e is not OperationCanceledException) { Say("bad", Describe(e)); return false; }
    }

    /// <summary>Shows the two-key confirmation for a destructive action and runs it only when it was confirmed.</summary>
    public Task<bool> Destroy(string title, string warning, IReadOnlyList<(string Label, string Value)> facts, Func<Task> action) =>
        SuperConfirmation.ShowAsync(Context, new SuperRequest(title, warning, facts, action));

    public void Wizard(string title, IReadOnlyList<WizardStep> steps, string finishLabel, Func<Task<string?>> finish, Action? done = null) =>
        Context.ShowDialog(new Theme.Controls.Wizard(title, steps, finishLabel, async () =>
        {
            if (Client is null) return Loc.T("kit.stopped");
            return await finish();
        }, () => { Context.HideDialog(); done?.Invoke(); }, Context.HideDialog));

    /// <summary>A dialog with a title, a body, and Cancel plus one action that returns an error message or null.</summary>
    public void Form(string title, UIElement body, string actionLabel, Func<Task<string?>> run, Action? done = null, double width = 560)
    {
        var error = Ui.Text("", Tokens.Type.Body, "Bad"); error.Visibility = Visibility.Collapsed;
        Button? go = null;
        go = Ui.Action(actionLabel, async () =>
        {
            go!.IsEnabled = false; error.Visibility = Visibility.Collapsed;
            string? failure;
            try { failure = Client is null ? Loc.T("kit.stopped") : await run(); } catch (Exception e) { failure = Describe(e); }
            go.IsEnabled = true;
            if (failure is not null) { error.Text = failure; error.Tag = "literal"; error.Visibility = Visibility.Visible; return; }
            Context.HideDialog(); done?.Invoke();
        }, "Filled");
        var cancel = Ui.Action(Loc.T("wiz.cancel"), Context.HideDialog, "Quiet");
        go.Margin = new Thickness(8, 0, 0, 0);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Children = { cancel, go } };
        var content = new StackPanel { Children = { Ui.Heading(title), new Border { Height = 12 }, Ui.Scroll(body), error, buttons } };
        var card = Ui.Card(content, "S1", 24); card.CornerRadius = Tokens.Lg; card.Width = width; card.MaxHeight = 680;
        Context.ShowDialog(card);
    }

    /// <summary>A read-only dialog with one Close button.</summary>
    public void Show(string title, UIElement body, double width = 560)
    {
        var close = Ui.Action(Loc.T("super.close"), Context.HideDialog, "Filled"); close.HorizontalAlignment = HorizontalAlignment.Right; close.Margin = new Thickness(0, 12, 0, 0);
        var card = Ui.Card(new StackPanel { Children = { Ui.Heading(title), new Border { Height = 12 }, Ui.Scroll(body), close } }, "S1", 24);
        card.CornerRadius = Tokens.Lg; card.Width = width; card.MaxHeight = 680;
        Context.ShowDialog(card);
    }
}

/// <summary>A resource table with a details panel below it and a loader. Selecting a row opens its details.</summary>
public sealed class ListView<T> where T : class
{
    private readonly ConsolePage _page;
    private readonly Func<Task<List<T>>> _load;
    private readonly Func<T, FrameworkElement> _details;
    private readonly string _empty;
    public ResourceTable<T> Table { get; }
    public SplitPanel Split { get; }
    public int Count { get; private set; }
    public event Action<IReadOnlyList<T>>? Loaded;

    public ListView(ConsolePage page, string title, IReadOnlyList<Column<T>> columns, Func<T, string> id, string prefs, string filter, string empty, Func<Task<List<T>>> load, Func<T, FrameworkElement> details)
    {
        _page = page; _load = load; _details = details; _empty = empty;
        Table = new ResourceTable<T>(title, columns, id, page.Context.Settings, prefs, filter) { EmptyText = empty, OnRefresh = () => _ = ReloadAsync(false) };
        Split = new SplitPanel(Table);
        Table.ActiveChanged += item => { if (item is null) Split.Close(); else Split.Open(_details(item), 420); };
    }

    public async Task ReloadAsync(bool quiet, bool force = false)
    {
        if (_page.Client is null) { Table.EmptyText = Loc.T("kit.stopped"); Table.SetItems([]); Count = 0; return; }
        Table.EmptyText = _empty;
        if (!quiet) Table.SetLoading();
        try
        {
            var items = await _load();
            var sig = string.Join('\u0001', items.Select(i => i.ToString()));
            Count = items.Count;
            // A quiet reload that found nothing new leaves the rows alone, so they do not replay their entry motion.
            if (quiet && !force && sig == _sig && !_failed) return;
            _sig = sig; _failed = false;
            Table.SetItems(items); Loaded?.Invoke(items);
        }
        catch (Exception e) when (e is not OperationCanceledException) { _failed = true; _sig = ""; Table.SetError(ConsolePage.Describe(e)); }
    }

    private string _sig = "";
    private bool _failed;

    /// <summary>Redraws the details of the active row from the freshly loaded data.</summary>
    public void Reopen() { if (Table.Active is { } a) Split.Open(_details(a), 420); }

    public async Task ReloadAndReopenAsync() { await ReloadAsync(true, true); Reopen(); }
}
