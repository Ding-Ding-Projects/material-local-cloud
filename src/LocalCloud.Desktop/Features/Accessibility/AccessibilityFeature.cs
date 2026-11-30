using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

/// <summary>What the accessibility menu changes, as data. Every consumer reads these values from the settings store.</summary>
public static class AccessibilitySettings
{
    public const double BodySize = 13;
    public static readonly int[] Sizes = [12, 13, 14, 16, 18, 20, 22];
    public static readonly double[] LineHeights = [1.0, 1.25, 1.5, 1.75, 2.0];
    public static int FontSize(Settings s) => Math.Clamp(s.GetInt("acc.fontSize", 13), 12, 22);
    public static double Zoom(Settings s) => FontSize(s) / BodySize;
    public static bool Dyslexia(Settings s) => s.GetBool("acc.dyslexia", false);
    /// <summary>The line height factor in effect: the dyslexia setting never allows less than 1.5.</summary>
    public static double LineHeight(Settings s) => Math.Max(Math.Clamp(s.GetDouble("acc.lineHeight", 1.0), 1.0, 2.0), Dyslexia(s) ? 1.5 : 1.0);
    public static string Filter(Settings s) => ColorFilter.Names.Contains(s.GetString("acc.filter", "none")) ? s.GetString("acc.filter", "none") : "none";
    public static bool FocusRing(Settings s) => s.GetBool("acc.focus", false);
    public static int FocusWidth(Settings s) => Math.Clamp(s.GetInt("acc.focusWidth", 3), 2, 6);
    public const string DyslexiaFont = "Verdana, Microsoft JhengHei UI";
    public static readonly string[] Keys = ["acc.fontSize", "acc.lineHeight", "acc.dyslexia", "acc.filter", "acc.focus", "acc.focusWidth", "acc.button", "contrast", "ui.density"];
}

/// <summary>Text size, line spacing, a dyslexia-friendly font, colour filters, a strong focus ring and high contrast, applied to the running window.</summary>
[FeatureAttach(85)]
public static class AccessibilityFeature
{
    private static PageContext? _ctx;
    private static FocusRing? _ring;
    private static DispatcherTimer? _timer;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBlock, object> Touched = new();

    public static void Attach(PageContext context)
    {
        _ctx = context;
        var s = context.Settings;
        PaletteRegistry.Add("cmd.acc.menu", "acc.cmd.menu", "palette.group.command", 0xe8f4, () => ShowMenu(context), "Ctrl+Alt+A");
        PaletteRegistry.Add("cmd.acc.contrast", "acc.cmd.contrast", "palette.group.command", 0xe51c, () => s.Set("contrast", !s.GetBool("contrast", false)));
        PaletteRegistry.AddSetting(context, "accessibility", "acc.page", "accessibility");
        s.Changed += _ => Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, Apply);
        EventManager.RegisterClassHandler(typeof(UIElement), Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) => { if (AccessibilitySettings.FocusRing(s) && e.NewFocus is FrameworkElement f) (_ring ??= new FocusRing()).Show(f, AccessibilitySettings.FocusWidth(s)); }));
        EventManager.RegisterClassHandler(typeof(UIElement), Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, _) => _ring?.Hide()));
        if (FeatureRuntime.Layer is { } layer)
        {
            var button = new Button { Content = Ui.Icon(0x267F, 22, "OnAccent"), Width = 44, Height = 44, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Style = (Style)Application.Current.FindResource("Filled"), Padding = new Thickness(0), Tag = "acc-button" };
            System.Windows.Automation.AutomationProperties.SetName(button, Loc.T("acc.menu"));
            button.ToolTip = Loc.T("acc.menu"); button.Click += (_, _) => ShowMenu(context);
            layer.Children.Add(button);
            void Sync() { button.Visibility = s.GetBool("acc.button", true) ? Visibility.Visible : Visibility.Collapsed; System.Windows.Automation.AutomationProperties.SetName(button, Loc.T("acc.menu")); button.ToolTip = Loc.T("acc.menu"); }
            s.Changed += _ => Application.Current?.Dispatcher.BeginInvoke(Sync); Loc.Changed += () => Application.Current?.Dispatcher.BeginInvoke(Sync);
            Sync();
        }
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _timer.Tick += (_, _) => { if (AccessibilitySettings.LineHeight(s) > 1.0 || AccessibilitySettings.Dyslexia(s) || Touched.Any()) WalkText(s); };
        _timer.Start();
        Apply();
    }

    public static void Apply()
    {
        if (_ctx is null) return;
        var s = _ctx.Settings;
        if (FeatureRuntime.Window?.Content is FrameworkElement root)
        {
            var z = AccessibilitySettings.Zoom(s);
            root.LayoutTransform = Math.Abs(z - 1) < 0.001 ? Transform.Identity : new ScaleTransform(z, z);
        }
        ColorFilter.ApplyToResources(Application.Current.Resources, AccessibilitySettings.Filter(s));
        WalkText(s);
    }

    /// <summary>Sets line height and the friendly font on every text block, and puts them back when the setting is off. Literal and monospaced text keeps its font.</summary>
    public static void WalkText(Settings s)
    {
        if (FeatureRuntime.Window?.Content is not DependencyObject root) return;
        var factor = AccessibilitySettings.LineHeight(s); var dys = AccessibilitySettings.Dyslexia(s);
        void Walk(DependencyObject n)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(n); i++)
            {
                var c = VisualTreeHelper.GetChild(n, i);
                if (c is TextBlock t)
                {
                    var literal = t.Tag as string == "literal" || t.FontFamily.Source.Contains("Mono", StringComparison.OrdinalIgnoreCase) || t.FontFamily.Source.Contains("Consolas", StringComparison.OrdinalIgnoreCase) || t.FontFamily.Source.Contains("Symbols", StringComparison.OrdinalIgnoreCase) || t.FontFamily.Source.Contains("Segoe UI Symbol", StringComparison.OrdinalIgnoreCase);
                    if (!literal)
                    {
                        if (factor > 1.0) { t.LineStackingStrategy = LineStackingStrategy.BlockLineHeight; t.LineHeight = Math.Round(t.FontSize * factor * 1.2, 1); if (!Touched.TryGetValue(t, out _)) Touched.Add(t, new object()); }
                        else if (Touched.TryGetValue(t, out _)) { t.ClearValue(TextBlock.LineHeightProperty); t.ClearValue(TextBlock.LineStackingStrategyProperty); Touched.Remove(t); }
                        if (dys && t.FontFamily.Source != AccessibilitySettings.DyslexiaFont) t.FontFamily = new FontFamily(AccessibilitySettings.DyslexiaFont);
                        else if (!dys && t.FontFamily.Source == AccessibilitySettings.DyslexiaFont) t.FontFamily = Tokens.Sans;
                    }
                }
                Walk(c);
            }
        }
        Walk(root);
    }

    public static void ShowMenu(PageContext ctx)
    {
        var card = Ui.Card(Ui.Column(12, Ui.Heading(Loc.T("acc.page")), Ui.Scroll(AccessibilityPanel.Build(ctx)), Ui.Action(Loc.T("acc.close"), ctx.HideDialog, "Filled")), "S2", 20);
        card.Width = 560; card.MaxHeight = 700;
        ctx.ShowDialog(card);
    }
}

/// <summary>A strong, always visible keyboard focus ring drawn above the focused element.</summary>
public sealed class FocusRing
{
    private sealed class RingAdorner(UIElement target, int width) : Adorner(target)
    {
        protected override void OnRender(DrawingContext dc)
        {
            var brush = (Brush)Application.Current.FindResource("Accent");
            dc.DrawRoundedRectangle(null, new Pen(brush, width), new Rect(-width, -width, AdornedElement.RenderSize.Width + width * 2, AdornedElement.RenderSize.Height + width * 2), 6, 6);
            dc.DrawRoundedRectangle(null, new Pen(Brushes.White, 1), new Rect(-width - 1, -width - 1, AdornedElement.RenderSize.Width + width * 2 + 2, AdornedElement.RenderSize.Height + width * 2 + 2), 7, 7);
        }
    }

    private Adorner? _current; private AdornerLayer? _layer;

    public void Show(FrameworkElement target, int width)
    {
        Hide();
        _layer = AdornerLayer.GetAdornerLayer(target);
        if (_layer is null) return;
        _current = new RingAdorner(target, width) { IsHitTestVisible = false };
        _layer.Add(_current);
    }

    public void Hide() { if (_current is not null) _layer?.Remove(_current); _current = null; }
}
