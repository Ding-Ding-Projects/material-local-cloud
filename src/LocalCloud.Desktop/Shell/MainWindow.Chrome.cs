using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shell;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Shell;

/// <summary>The frame around the workspace: global bar, favourites bar, per-page navigation and status bar.</summary>
public sealed partial class MainWindow
{
    private Button? _favStar;

    private static void Hit(UIElement e) => WindowChrome.SetIsHitTestVisibleInChrome(e, true);

    private IReadOnlyList<string> Favourites()
    {
        var saved = _settings.GetList("favourites");
        return saved.Count > 0 || _settings.GetBool("favourites.set", false) ? saved : [.. ServiceCatalogue.DefaultFavourites, "requests"];
    }

    private void SetFavourites(IEnumerable<string> ids) { _settings.Set("favourites.set", true); _settings.Set("favourites", ids); BuildFavourites(); }

    private bool HasPage(string id) => _pages.Any(p => p.Meta.Id == id);

    /// <summary>A name for a favourite: a service name is a product name, a page title is localised.</summary>
    private string NameOf(string id) => ServiceCatalogue.All.FirstOrDefault(s => s.Id == id)?.Name ?? (HasPage(id) ? TitleOf(id) : id);

    private int IconOf(string id) => ServiceCatalogue.All.FirstOrDefault(s => s.Id == id)?.Icon ?? _pages.FirstOrDefault(p => p.Meta.Id == id)?.Meta.Icon ?? 0xe5d4;

    private void NoteRecent(string? id)
    {
        if (id is null || ServiceCatalogue.All.All(s => s.Id != id)) return;
        var list = _settings.GetList("recents").Where(x => x != id).Prepend(id).Take(5).ToList();
        _settings.Set("recents", list);
    }

    // ---- global bar -----------------------------------------------------------------------------------------

    private void BuildTitle()
    {
        var grid = new Grid { Margin = new Thickness(10, 0, 0, 0) };
        for (var i = 0; i < 9; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 2 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto, MinWidth = i == 2 ? 60 : 0 });
        void Put(FrameworkElement e, int col, bool hit = true) { Grid.SetColumn(e, col); grid.Children.Add(e); if (hit) Hit(e); }

        var mark = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Center, Child = Ui.Icon(0xf15c, 18, "OnAccent") };
        Ui.Paint(mark, Border.BackgroundProperty, "Accent");
        // A logo made in the logo studio replaces the built-in mark.
        if (CustomLogo() is { } logo) { mark.Background = null; mark.Child = new System.Windows.Controls.Image { Source = logo, Width = 28, Height = 28 }; AutomationProperties.SetName(mark, Loc.T("app.name")); }
        var name = Ui.Text(Loc.T("app.name"), 14, "GbTx", FontWeights.SemiBold, wrap: false); name.Margin = new Thickness(10, 0, 14, 0); if (_compactRail) name.Visibility = Visibility.Collapsed;
        Put(Ui.Row(mark, name), 0, hit: false);

        var services = new Button { Style = (Style)FindResource("Bar"), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 0, 8, 0) };
        var servicesLabel = Ui.Text(Loc.T("bar.services"), Tokens.Type.Body, "GbTx", FontWeights.Medium, wrap: false); servicesLabel.Margin = new Thickness(8, 0, 4, 0); if (_compactRail) servicesLabel.Visibility = Visibility.Collapsed;
        services.Content = Ui.Row(Ui.Icon(0xe9f4, 18, "GbDim"), servicesLabel, Ui.Icon(0xe5cf, 18, "GbDim"));
        AutomationProperties.SetName(services, Loc.T("bar.services"));
        services.Click += (_, _) => ShowServices(services);
        Put(services, 1);

        var search = new Button { Style = (Style)FindResource("Bar"), Margin = new Thickness(8, 0, 12, 0), MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Stretch, Height = 32, Padding = new Thickness(12, 0, 12, 0) };
        var inner = new Grid();
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); inner.ColumnDefinitions.Add(new ColumnDefinition()); inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inner.Children.Add(Ui.Icon(0xef7a, 18, "GbDim"));
        var narrowBoth = _compactRail && Loc.Language == LocalCloud.Desktop.Services.Language.Both;
        var hint = Ui.Text(_compactRail || Loc.Language == LocalCloud.Desktop.Services.Language.Both ? Loc.T("bar.searchShort") : Loc.T("bar.search"), Tokens.Type.Body, "GbDim", wrap: false); hint.Margin = new Thickness(10, 0, 12, 0); Grid.SetColumn(hint, 1); if (!narrowBoth) inner.Children.Add(hint);
        var key = Ui.Text("Alt+S", Tokens.Type.Caption, "GbDim", mono: true, wrap: false); Grid.SetColumn(key, 2); Literal(key); if (!_compactRail) inner.Children.Add(key);
        search.Content = inner; AutomationProperties.SetName(search, Loc.T("bar.search"));
        Ui.Paint(search, BackgroundProperty, "GbHover");
        search.Click += (_, _) => ShowPalette();
        Put(search, 2);

        Put(BuildEngineStrip(), 3);
        var tools = Ui.Row(Ui.BarIcon(0xeb8e, Loc.T("bar.terminal"), () => OpenPage("terminal")), BellButton(), Ui.BarIcon(0xe8b8, Loc.T("bar.settings"), () => OpenPage("settings")));
        Put(tools, 4);
        var extra = _features.TitleItems();
        if (extra.Count > 0) Put(Ui.Row([.. extra.Select(ShellButton)]), 7);

        var region = new Button { Style = (Style)FindResource("Bar"), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 0, 6, 0) };
        var regionText = Ui.Text(_engine.Region, Tokens.Type.Body, "GbTx", wrap: false); Literal(regionText);
        region.Content = Ui.Row(regionText, Ui.Icon(0xe5cf, 18, "GbDim"));
        AutomationProperties.SetName(region, Loc.T("bar.region") + " " + _engine.Region);
        region.Click += (_, _) => ShowRegions(region);
        Put(region, 5);

        var account = new Button { Style = (Style)FindResource("Bar"), Padding = new Thickness(10, 0, 6, 0) };
        var accountLabel = Ui.Text(Loc.T("bar.accountLabel"), Tokens.Type.Body, "GbTx", wrap: false); accountLabel.Margin = new Thickness(6, 0, 2, 0); if (_compactRail) accountLabel.Visibility = Visibility.Collapsed;
        account.Content = Ui.Row(Ui.Icon(0xe9de, 18, "GbDim"), accountLabel, Ui.Icon(0xe5cf, 18, "GbDim"));
        AutomationProperties.SetName(account, Loc.T("bar.account"));
        account.Click += (_, _) => ShowAccount(account);
        Put(account, 6);

        var caption = Ui.Row(CaptionButton(0xe931, Loc.T("win.min"), () => WindowState = WindowState.Minimized), CaptionButton(0xe3c6, Loc.T("win.max"), () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized), CaptionButton(0xe5cd, Loc.T("win.close"), Close));
        Put(caption, 8);
        _titleHost.Child = grid;
    }

    private Button ShellButton(ShellItem item)
    {
        var b = new Button { Style = (Style)FindResource("Bar"), Padding = new Thickness(8, 0, 8, 0), ToolTip = item.Tooltip ?? item.Text };
        var label = Ui.Text(item.Text, Tokens.Type.Body, "GbTx", wrap: false); label.Margin = new Thickness(item.Icon is null ? 0 : 6, 0, 0, 0); if (item.Literal) Literal(label);
        b.Content = item.Icon is { } c ? Ui.Row(Ui.Icon(c, 18, "GbDim"), label) : label;
        AutomationProperties.SetName(b, item.Tooltip ?? item.Text);
        b.Click += (_, _) => item.Click?.Invoke();
        return b;
    }

    private System.Windows.Media.Imaging.BitmapImage? CustomLogo()
    {
        var file = System.IO.Path.Combine(_settings.Folder, "logo", "logo-32.png");
        if (!System.IO.File.Exists(file)) return null;
        try
        {
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit(); image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; image.UriSource = new Uri(file); image.EndInit(); image.Freeze();
            return image;
        }
        catch (Exception e) when (e is System.IO.IOException or NotSupportedException or UriFormatException or InvalidOperationException) { return null; }
    }

    private Button BellButton() => Ui.BarIcon(0xe7f5, Loc.T("notif.title") + (_notifications.Count > 0 ? $" ({_notifications.Count})" : ""), ShowNotifications);

    private Button CaptionButton(int glyph, string name, Action click)
    {
        var b = Ui.BarIcon(glyph, name, click);
        b.Width = 46; b.Height = 44; b.MinHeight = 44;
        Hit(b);
        return b;
    }

    private FrameworkElement BuildEngineStrip()
    {
        var s = _engine.State;
        var address = _engine.Connection is { } c ? new Uri(c.Endpoint).Authority : null;
        var (text, fill, fore) = s switch
        {
            EngineState.Running => (address ?? Loc.T("engine.running"), "GoodC", "Good"),
            EngineState.Starting => (Loc.T("engine.starting"), "InfoC", "Info"),
            EngineState.Stopping => (Loc.T("engine.stopping"), "WarnC", "Warn"),
            EngineState.Failed => (Loc.T("engine.failed"), "BadC", "Bad"),
            _ => (Loc.T("engine.stopped"), "S3", "Dim"),
        };
        var label = Ui.Text(text, Tokens.Type.Label, fore, FontWeights.Medium, wrap: false);
        if (s == EngineState.Running && address is not null) Literal(label);
        var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        Ui.Paint(dot, System.Windows.Shapes.Shape.FillProperty, fore);
        var pill = new Border { Child = Ui.Row(dot, label), CornerRadius = Tokens.Pill, Padding = new Thickness(10, 4, 12, 4), Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        Ui.Paint(pill, Border.BackgroundProperty, fill);
        if (_engine.Error is { } err) pill.ToolTip = err;
        var stateKey = s switch { EngineState.Running => "engine.running", EngineState.Starting => "engine.starting", EngineState.Stopping => "engine.stopping", EngineState.Failed => "engine.failed", _ => "engine.stopped" };
        AutomationProperties.SetName(pill, Loc.T(stateKey));
        var running = s == EngineState.Running;
        var busy = s is EngineState.Starting or EngineState.Stopping;
        var start = Ui.BarIcon(0xe037, Loc.T("engine.start"), () => _ = _engine.StartAsync()); start.IsEnabled = !running && !busy;
        var stop = Ui.BarIcon(0xe047, Loc.T("engine.stop"), () => _ = _engine.StopAsync()); stop.IsEnabled = running;
        var restart = Ui.BarIcon(0xf053, Loc.T("engine.restart"), () => _ = _engine.RestartAsync()); restart.IsEnabled = running;
        foreach (var b in new[] { start, stop, restart }) { b.Width = 32; b.Height = 32; }
        return Ui.Row(pill, start, stop, restart);
    }

    // ---- menus ----------------------------------------------------------------------------------------------

    private void OpenService(string id)
    {
        if (HasPage(id)) OpenPage(id);
        else if (ServiceCatalogue.All.FirstOrDefault(s => s.Id == id) is { Engine: true } built) Notify(Loc.T("svc.pageSoon", built.Name), "info");
        else Notify(Loc.T("svc.unavailable") + ": " + NameOf(id), "warn");
    }

    private void ShowServices(FrameworkElement anchor)
    {
        Popup? popup = null;
        var cascade = 0;
        var search = new SearchBox(Loc.T("svc.search"), Loc.T("svc.search"));
        var list = new StackPanel();
        void Row(ServiceInfo svc)
        {
            var available = HasPage(svc.Id) || svc.Engine;
            var fav = Favourites().Contains(svc.Id);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var scratch = new MenuPanel();
            var row = scratch.Item(svc.Name, svc.Icon, () => { if (popup is not null) popup.IsOpen = false; OpenService(svc.Id); }, available, HasPage(svc.Id) ? null : svc.Engine ? Loc.T("svc.engineOnly") : Loc.T("svc.unavailable"), literal: true);
            scratch.Children.Clear();
            grid.Children.Add(row);
            var star = Ui.IconButton(fav ? 0x2605 : 0x2606, Loc.T(fav ? "bar.favRemove" : "bar.favAdd", svc.Name), () => { ToggleFavourite(svc.Id); Render(); });
            star.Width = 32; star.Height = 32; star.MinHeight = 32; star.IsEnabled = available;
            Grid.SetColumn(star, 1); grid.Children.Add(star);
            list.Children.Add(grid);
            Motion.Enter(grid, "cascade", Math.Min(cascade++, 14));
        }
        void Section(string title, IEnumerable<ServiceInfo> items)
        {
            var any = items.ToList();
            if (any.Count == 0) return;
            var h = Ui.Text(title, Tokens.Type.Caption, "Mut", FontWeights.Medium, wrap: false); h.Margin = new Thickness(10, 10, 0, 2);
            list.Children.Add(h);
            foreach (var svc in any) Row(svc);
        }
        void Render()
        {
            list.Children.Clear(); cascade = 0;
            var shown = ServiceCatalogue.All.Where(s => search.Matches(s.Name)).ToList();
            if (shown.Count == 0 && !_pages.Any(p => p.Meta.Group is not ("main" or "build" or "system") && search.Matches(Loc.T(p.Meta.TitleKey)))) { list.Children.Add(new Border { Padding = new Thickness(12), Child = Ui.Muted(Loc.T("svc.none")) }); return; }
            var favs = Favourites();
            if (search.Text.Length == 0)
            {
                Section(Loc.T("svc.favourites"), shown.Where(s => favs.Contains(s.Id)));
                var recents = _settings.GetList("recents");
                Section(Loc.T("svc.recent"), recents.Select(id => shown.FirstOrDefault(s => s.Id == id)).OfType<ServiceInfo>());
            }
            foreach (var group in shown.GroupBy(s => s.CategoryKey)) Section(Loc.T(group.Key), group);
            // Tools, settings and help pages are reachable here too, in their own groups, so the left navigation can stay short.
            foreach (var group in _pages.Where(p => p.Meta.Group is not ("main" or "build" or "system")).GroupBy(p => p.Meta.Group))
            {
                var matching = group.Where(p => search.Matches(Loc.T(p.Meta.TitleKey))).ToList();
                if (matching.Count == 0) continue;
                var h = Ui.Text(Loc.T("group." + group.Key), Tokens.Type.Caption, "Mut", FontWeights.Medium, wrap: false); h.Margin = new Thickness(10, 10, 0, 2);
                list.Children.Add(h);
                foreach (var info in matching)
                {
                    var id = info.Meta.Id;
                    var scratch = new MenuPanel();
                    var row = scratch.Item(Loc.T(info.Meta.TitleKey), info.Meta.Icon, () => { if (popup is not null) popup.IsOpen = false; OpenPage(id); }, true, null);
                    scratch.Children.Clear();
                    list.Children.Add(row);
                }
            }
        }
        search.Changed += Render;
        Render();
        var head = new StackPanel { Children = { search.WithBuilder("services"), new Border { Height = 4 }, list } };
        popup = Popups.Show(anchor, head, 380, maxHeight: 640);
        search.Box.Focus();
    }

    private void ToggleFavourite(string id)
    {
        var favs = Favourites().ToList();
        if (!favs.Remove(id)) favs.Add(id);
        SetFavourites(favs);
    }

    private void ShowRegions(FrameworkElement anchor)
    {
        var menu = new MenuPanel();
        menu.Heading(Loc.T("region.title"));
        foreach (var r in Popups.Regions)
        {
            var region = r;
            menu.Item(region, region == _engine.Region ? 0x2713 : null, () =>
            {
                var before = _engine.Region; _settings.Set("region", region); _engine.ApplyRegion(); BuildTitle(); BuildStatus();
                if (!_probe && before != region && Content is Grid rootGrid) RegionMap.Show(rootGrid, before, region);
                Notify(Loc.T("region.changed", region), "good");
            }, literal: true);
        }
        var note = Ui.Muted(Loc.T("region.note")); note.Margin = new Thickness(10, 8, 10, 6);
        menu.Children.Add(note);
        Popups.Show(anchor, menu, 240, PlacementMode.Bottom, 520);
    }

    private void ShowAccount(FrameworkElement anchor)
    {
        var c = _engine.Connection;
        var panel = new StackPanel { Margin = new Thickness(8) };
        void Pair(string key, string value)
        {
            panel.Children.Add(Ui.Muted(Loc.T(key)));
            var t = Ui.Text(value, Tokens.Type.Body, "Tx", mono: true, wrap: false); Literal(t); t.Margin = new Thickness(0, 0, 0, 10);
            panel.Children.Add(t);
        }
        Pair("acct.account", c?.Account ?? "000000000000");
        Pair("acct.key", c?.AccessKeyId ?? "-");
        panel.Children.Add(Ui.Muted(Loc.T("acct.mode")));
        var seg = Ui.Segments([("Enforce", Loc.T("acct.enforce")), ("Open", Loc.T("acct.open"))], _engine.IamMode, v => { _settings.Set("engine.iam", v); Notify(Loc.T("acct.restart"), "info"); }, Loc.T("acct.mode"));
        seg.Margin = new Thickness(0, 4, 0, 4);
        panel.Children.Add(seg);
        var restartNote = Ui.Muted(Loc.T("acct.restart")); restartNote.Margin = new Thickness(0, 0, 0, 10); panel.Children.Add(restartNote);
        panel.Children.Add(Ui.Action(Loc.T("acct.identity"), async () =>
        {
            if (_engine.Client is null) { Notify(Loc.T("acct.stopped"), "warn"); return; }
            try { Notify(Loc.T("acct.identityIs", await _engine.VerifyAsync()), "good"); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or LocalCloud.Client.EngineException) { Notify(e.Message, "bad"); }
        }, "Outlined"));
        Popups.Show(anchor, panel, 300, PlacementMode.Bottom);
    }

    // ---- favourites bar -------------------------------------------------------------------------------------

    private void BuildFavourites()
    {
        var grid = new Grid { Margin = new Thickness(10, 0, 16, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var row = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var star = Ui.IconButton(0x2605, Loc.T("bar.favourite"), () => { if (_favStar is { } s) ShowServices(s); });
        star.Width = 30; star.Height = 30; star.MinHeight = 30; _favStar = star;
        row.Children.Add(star);
        foreach (var id in Favourites())
        {
            var available = HasPage(id) || ServiceCatalogue.All.Any(s => s.Id == id && s.Engine);
            var name = NameOf(id);
            var b = new Button { Style = (Style)FindResource("Quiet"), Padding = new Thickness(8, 0, 10, 0), MinHeight = 28, Height = 28, Margin = new Thickness(0, 1, 0, 1) };
            if (ServiceCatalogue.All.Any(s => s.Id == id)) b.Tag = "literal";
            var label = Ui.Text(name, Tokens.Type.Label, available ? "Tx" : "Mut", wrap: false); label.Margin = new Thickness(6, 0, 0, 0);
            if (ServiceCatalogue.All.Any(s => s.Id == id)) Literal(label);
            b.Content = Ui.Row(Ui.Icon(IconOf(id), 16, available ? "Dim" : "Mut"), label);
            AutomationProperties.SetName(b, available ? name : name + ", " + Loc.T("svc.unavailable"));
            if (!available) b.Opacity = 0.75;
            var captured = id; b.Click += (_, _) => OpenService(captured);
            row.Children.Add(b);
        }
        grid.Children.Add(row);
        var sub = Ui.Text($"{_version} · {Loc.T("app.updated", _built)}", Tokens.Type.Caption, "Mut", mono: true, wrap: false);
        Literal(sub);
        Grid.SetColumn(sub, 1); grid.Children.Add(sub);
        _favHost.Child = grid;
    }

    // ---- per-page left navigation ---------------------------------------------------------------------------

    private void BuildRail()
    {
        var collapsed = _compactRail || _railCollapsed;
        _railColumn.Width = new GridLength(collapsed ? 64 : 232);
        var active = _workspace.ActiveId;
        PageBase? page = active is not null && _instances.TryGetValue(active, out var inst) ? inst.Page : null;
        var nav = page?.Nav;

        var shell = new Grid();
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition());
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new Grid { Margin = new Thickness(collapsed ? 0 : 16, 8, 6, 4), MinHeight = 40 };
        head.ColumnDefinitions.Add(new ColumnDefinition()); head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = active is null ? "" : TitleOf(active);
        if (!collapsed) head.Children.Add(Ui.Text(title, Tokens.Type.Title, "Tx", FontWeights.Bold, wrap: true));
        var burger = Ui.IconButton(0xe5cb, Loc.T("nav.collapse"), () => { _railCollapsed = !_railCollapsed; BuildRail(); });
        if (collapsed) burger.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetColumn(burger, collapsed ? 0 : 1); head.Children.Add(burger);
        shell.Children.Add(head);

        var panel = new StackPanel { Margin = new Thickness(8, 4, 8, 8) };
        ToggleButton Entry(string label, int? icon, bool selected, string? trail, Action click)
        {
            var content = new Grid();
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); content.ColumnDefinitions.Add(new ColumnDefinition()); content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (icon is { } c) content.Children.Add(Ui.Icon(c, 20, selected ? "Tx" : "Dim"));
            if (!collapsed)
            {
                var l = Ui.Text(label, Tokens.Type.Body, selected ? "OnSel" : "Tx", selected ? FontWeights.Medium : FontWeights.Normal, wrap: true); l.Margin = new Thickness(icon is null ? 8 : 10, 2, 4, 2);
                Grid.SetColumn(l, 1); content.Children.Add(l);
                if (trail is not null) { var t = Ui.Text(trail, Tokens.Type.Caption, "Mut", wrap: false); Grid.SetColumn(t, 2); content.Children.Add(t); }
            }
            else if (icon is null)
            {
                var initial = Ui.Text(label.Length > 0 ? label[..1].ToUpperInvariant() : "", Tokens.Type.Body, "Dim", FontWeights.Medium, wrap: false);
                initial.HorizontalAlignment = HorizontalAlignment.Center;
                content.Children.Add(initial);
            }
            var b = new ToggleButton { Content = content, IsChecked = selected, Style = (Style)FindResource("Row"), Margin = new Thickness(0, 1, 0, 1), MinHeight = 38, ToolTip = label };
            AutomationProperties.SetName(b, label);
            b.Click += (_, _) => click();
            return b;
        }

        if (nav is not null && page is not null)
        {
            foreach (var group in nav)
            {
                if (!collapsed) { var h = Ui.Text(group.Title, Tokens.Type.Label, "Tx", FontWeights.Bold, wrap: false); h.Margin = new Thickness(12, 14, 0, 4); panel.Children.Add(h); }
                else panel.Children.Add(new Border { Height = 10 });
                foreach (var item in group.Items)
                {
                    var key = item.Key;
                    panel.Children.Add(Entry(item.Label, null, page.NavSelected == key, item.Count?.ToString(CultureInfo.InvariantCulture), () => { page.NavGo(key); BuildRail(); }));
                }
            }
        }
        else
        {
            // A service shows its own navigation above. Any other page shows only its own group, so the rail stays short;
            // every tool is still reachable from the Tools page and from the Services menu.
            var activeGroup = _pages.FirstOrDefault(p => p.Meta.Id == _workspace.ActiveId)?.Meta.Group ?? "main";
            var shownGroups = activeGroup is "main" or "build" or "system" ? new[] { "main", "build", "system" } : new[] { activeGroup };
            foreach (var group in _pages.Where(p => shownGroups.Contains(p.Meta.Group)).GroupBy(p => p.Meta.Group).OrderBy(g => Array.IndexOf(shownGroups, g.Key)))
            {
                var closed = !collapsed && _settings.GetBool("rail.closed." + group.Key, false);
                if (!collapsed)
                {
                    // A group header folds its entries away; the choice is saved. The group with the open page never folds shut.
                    var key = group.Key;
                    var groupTitle = Loc.T("group." + key);
                    var h = new ToggleButton { Style = (Style)FindResource("Row"), IsChecked = false, Padding = new Thickness(12, 0, 8, 0), MinHeight = 30, Margin = new Thickness(0, 8, 0, 2) };
                    var row = new Grid();
                    row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.Children.Add(Ui.Text(groupTitle, Tokens.Type.Label, "Tx", FontWeights.Bold, wrap: false));
                    var chevron = Ui.Icon(closed ? 0xe5cc : 0xe5cf, 18, "Dim"); Grid.SetColumn(chevron, 1); row.Children.Add(chevron);
                    h.Content = row;
                    AutomationProperties.SetName(h, Loc.T("nav.groupToggle", groupTitle)); AutomationProperties.SetItemStatus(h, closed ? "collapsed" : "expanded");
                    h.Click += (_, _) => { _settings.Set("rail.closed." + key, !closed); BuildRail(); };
                    panel.Children.Add(h);
                }
                else panel.Children.Add(new Border { Height = 10 });
                var holdsActive = group.Any(p => p.Meta.Id == _workspace.ActiveId);
                if (closed && !holdsActive) continue;
                foreach (var info in group)
                {
                    var id = info.Meta.Id;
                    panel.Children.Add(Entry(Loc.T(info.Meta.TitleKey), info.Meta.Icon, _workspace.ActiveId == id, null, () => OpenPage(id)));
                }
            }
            if (!shownGroups.Contains("main") && _pages.Any(p => p.Meta.Id == "tools"))
                panel.Children.Add(Entry(Loc.T("tools.all"), 0xea3c, false, null, () => OpenPage("tools")));
        }
        var scroller = Ui.Scroll(panel);
        Grid.SetRow(scroller, 1); shell.Children.Add(scroller);

        var foot = new StackPanel { Margin = new Thickness(8, 4, 8, 10) };
        foot.Children.Add(Ui.Paint(new Border { Height = 1, Margin = new Thickness(4, 0, 4, 6) }, Border.BackgroundProperty, "Ln"));
        foot.Children.Add(Entry(Loc.T("tabs.new"), 0xe145, false, null, ShowCatalog));
        Grid.SetRow(foot, 2); shell.Children.Add(foot);
        _railHost.Child = shell;
    }

    // ---- status bar -----------------------------------------------------------------------------------------

    private void BuildStatus()
    {
        var c = _engine.Connection;
        var left = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        void Add(string text) { var t = Ui.Text(text, Tokens.Type.Caption, "Mut", wrap: false); t.Margin = new Thickness(0, 0, 18, 0); left.Children.Add(t); }
        Add(Loc.T("status.offline"));
        Add(Loc.T("status.account", c?.Account ?? "000000000000"));
        Add(Loc.T("status.region", _engine.Region));
        // The mode is shown in its own localised words, so personal wording reaches it like every other word.
        var mode = _engine.Health?["iam"]?.ToString() ?? _engine.IamMode;
        Add(Loc.T("status.iam", mode switch { "Enforce" => Loc.T("acct.enforce"), "Open" => Loc.T("acct.open"), _ => mode }));
        Add(Loc.T("status.affiliation"));
        foreach (var item in _features.StatusItems()) { var t = Ui.Text(item.Text, Tokens.Type.Caption, "Mut", wrap: false); t.Margin = new Thickness(0, 0, 18, 0); t.ToolTip = item.Tooltip; if (item.Literal) Literal(t); left.Children.Add(t); }
        var grid = new Grid { Margin = new Thickness(16, 2, 8, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(left);
        var bell = Ui.IconButton(0xe7f5, Loc.T("notif.title") + (_notifications.Count > 0 ? $" ({_notifications.Count})" : ""), ShowNotifications); bell.Height = 26; bell.MinHeight = 26;
        var insp = Ui.IconButton(0xe88e, Loc.T("inspector.toggle"), ToggleInspector); insp.Height = 26; insp.MinHeight = 26;
        var tail = Ui.Row(bell, insp);
        // The accessibility menu lives here, in the bar, so it never floats over a page's content.
        if (_settings.GetBool("acc.button", true))
        {
            var acc = Ui.IconButton(0x267F, Loc.T("acc.menu"), () => LocalCloud.Desktop.Features.AccessibilityFeature.ShowMenu(_context)); acc.Height = 26; acc.MinHeight = 26;
            tail.Children.Insert(0, acc);
        } Grid.SetColumn(tail, 1); grid.Children.Add(tail);
        _statusHost.Child = grid;
    }
}
