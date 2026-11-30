using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LocalCloud.Workspace;

public enum DockDirection { Within, Left, Right, Above, Below }

/// <summary>
/// Hosts dockview for tabs, splits and drag, and places native WPF content over the
/// panel rectangles it reports. The web layer never draws application content.
/// </summary>
public sealed class DockHost : Grid
{
    private const string HostName = "workspace.local";
    private readonly WebView2CompositionControl _web = new();
    private readonly Canvas _layer = new() { ClipToBounds = true };
    private readonly Dictionary<string, ContentControl> _panes = new();
    private readonly Queue<object> _pending = new();
    private bool _ready;

    public event Action? Ready;
    public event Action<string>? CloseRequested;
    public event Action<string?>? ActiveChanged;
    public event Action<string>? LayoutChanged;
    public event Action<bool, IReadOnlyList<string>>? Restored;
    /// <summary>A file dropped over the web layer: its bytes, or null when it was over the size limit.</summary>
    public event Action<byte[]?>? FileDropped;

    /// <summary>Creates content for a panel id when a saved layout brings it back.</summary>
    public Func<string, FrameworkElement?>? ContentFactory { get; set; }

    public bool IsInteracting { get; private set; }
    public IReadOnlyDictionary<string, ContentControl> Panes => _panes;
    public string? ActiveId { get; private set; }
    public WebView2CompositionControl Web => _web;

    public DockHost()
    {
        Children.Add(_web);
        Children.Add(_layer);
    }

    public async Task StartAsync(string userDataFolder)
    {
        Directory.CreateDirectory(userDataFolder);
        var environment = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
        await _web.EnsureCoreWebView2Async(environment);
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsPinchZoomEnabled = false;
        core.SetVirtualHostNameToFolderMapping(HostName, Path.Combine(AppContext.BaseDirectory, "workspace-web"), CoreWebView2HostResourceAccessKind.Deny);
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith($"https://{HostName}/", StringComparison.Ordinal)) e.Cancel = true;
        };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.WebMessageReceived += OnMessage;
        core.Navigate($"https://{HostName}/index.html");
    }

    public void Open(string id, string title, FrameworkElement content, string? reference = null, DockDirection direction = DockDirection.Within)
    {
        EnsurePane(id, content);
        Send(new { type = "open", id, title, reference, direction = direction.ToString().ToLowerInvariant() });
    }

    public void Activate(string id) => Send(new { type = "activate", id });
    public void SetTitle(string id, string title) => Send(new { type = "title", id, title });
    public void SetTheme(IReadOnlyDictionary<string, string> colors) => Send(new { type = "theme", colors });
    public void SetLabels(IReadOnlyDictionary<string, string> values) => Send(new { type = "labels", values });
    public void Restore(string layout) => Send(new { type = "restore", layout });
    public void RequestLayout() => Send(new { type = "snapshot" });

    public void Close(string id)
    {
        Send(new { type = "close", id });
        if (!_panes.Remove(id, out var pane)) return;
        _layer.Children.Remove(pane);
        pane.Content = null;
    }

    private void EnsurePane(string id, FrameworkElement? content)
    {
        if (_panes.TryGetValue(id, out var pane))
        {
            if (content is not null) pane.Content = content;
            return;
        }
        pane = new ContentControl { Content = content, Visibility = Visibility.Collapsed, Focusable = false, IsTabStop = false };
        _panes[id] = pane;
        _layer.Children.Add(pane);
    }

    private void Send(object message)
    {
        if (!_ready) { _pending.Enqueue(message); return; }
        _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message));
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith($"https://{HostName}/", StringComparison.Ordinal)) return;
        using var json = JsonDocument.Parse(e.WebMessageAsJson);
        var root = json.RootElement;
        switch (root.GetProperty("type").GetString())
        {
            case "ready":
                _ready = true;
                while (_pending.TryDequeue(out var message)) Send(message);
                Ready?.Invoke();
                break;
            case "rects":
                foreach (var panel in root.GetProperty("panels").EnumerateArray()) Place(panel);
                break;
            case "interaction":
                IsInteracting = root.GetProperty("active").GetBoolean();
                // Native panes stop taking input and fade, so drop targets underneath stay visible.
                _layer.IsHitTestVisible = !IsInteracting;
                _layer.Opacity = IsInteracting ? 0.35 : 1;
                break;
            case "fileDrop":
                FileDropped?.Invoke(root.TryGetProperty("base64", out var b64) ? Convert.FromBase64String(b64.GetString()!) : null);
                break;
            case "closeRequest":
                CloseRequested?.Invoke(root.GetProperty("id").GetString()!);
                break;
            case "active":
                ActiveId = root.GetProperty("id").GetString();
                ActiveChanged?.Invoke(ActiveId);
                break;
            case "layout":
                LayoutChanged?.Invoke(root.GetProperty("layout").GetString()!);
                break;
            case "restored":
                var ids = root.GetProperty("ids").EnumerateArray().Select(x => x.GetString()!).ToList();
                foreach (var id in ids)
                    if (!_panes.ContainsKey(id)) EnsurePane(id, ContentFactory?.Invoke(id));
                Restored?.Invoke(root.GetProperty("ok").GetBoolean(), ids);
                break;
        }
    }

    private void Place(JsonElement panel)
    {
        if (!_panes.TryGetValue(panel.GetProperty("id").GetString()!, out var pane)) return;
        if (!panel.GetProperty("visible").GetBoolean()) { pane.Visibility = Visibility.Collapsed; return; }
        Canvas.SetLeft(pane, panel.GetProperty("x").GetDouble());
        Canvas.SetTop(pane, panel.GetProperty("y").GetDouble());
        pane.Width = panel.GetProperty("w").GetDouble();
        pane.Height = panel.GetProperty("h").GetDouble();
        pane.Visibility = Visibility.Visible;
    }
}
