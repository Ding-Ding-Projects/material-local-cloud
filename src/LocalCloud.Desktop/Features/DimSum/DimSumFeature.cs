using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

/// <summary>
/// The startup dim sum surprise: a ten percent draw, once per launch, never in the way. No photo is bundled or generated. The names
/// come from a small local list; a picture is shown only when the person allows fetching it from the public catalogue, and a missing
/// picture is reported, never filled in.
/// </summary>
[FeatureAttach(110)]
public static class DimSumFeature
{
    private static bool _shownThisLaunch;
    private static Border? _card;
    private static PageContext? _ctx;
    public static string? LastState { get; private set; }

    public static SurpriseContext Context(Settings s) => new(
        SetupComplete: !s.IsFirstRun,
        SchoolMode: SchoolModeFeature.Active,
        Busy: OperationTracker.All.Any(o => o.Status == OperationStatus.Running),
        FirstRun: s.IsFirstRun,
        ErrorShown: NotificationHub.History.Any(n => n.Kind == "bad" && DateTime.Now - n.At < TimeSpan.FromMinutes(2)),
        UpdatePending: false,
        QuietHours: NotificationHub.InQuietHours(DateTime.Now),
        Capture: Environment.GetCommandLineArgs().Any(a => a is "--probe" or "--shots"),
        AlreadyShownThisLaunch: _shownThisLaunch);

    public static void Attach(PageContext context)
    {
        _ctx = context;
        if (FeatureRuntime.Layer is { } layer)
        {
            _card = new Border { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 16, 40), Visibility = Visibility.Collapsed };
            layer.Children.Add(_card);
        }
        PaletteRegistry.AddSetting(context, "dimsum", "dim.page", "dim-sum");
        // One fresh draw per launch, a few seconds after start, so it never holds up the window.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (DimSumRules.MayAppear(Context(context.Settings)) && DimSumRules.Wins(Random.Shared.NextDouble())) Show(context.Settings, false);
        };
        timer.Start();
    }

    public static DimSumDish PickOffline(Random random) => Pick(DimSumRules.OfflineNames, random);
    private static DimSumDish Pick(IReadOnlyList<DishName> names, Random random) { var n = names[random.Next(names.Count)]; return new DimSumDish(n.Id, n.English, n.Cantonese, "", "", ""); }

    public static string LanguageName() => Loc.Language switch { Language.Cantonese => "Cantonese", Language.Both => "Bilingual", _ => "English" };

    /// <summary>Shows one dish. <paramref name="demo"/> is a person asking to see one, which skips the draw and the polite checks.</summary>
    public static void Show(Settings s, bool demo)
    {
        if (_card is null) return;
        if (!demo) _shownThisLaunch = true;
        var dish = PickOffline(Random.Shared);
        var caption = DimSumRules.Caption(dish, LanguageName());
        var image = new Image { Width = 72, Height = 72, Stretch = System.Windows.Media.Stretch.UniformToFill, Visibility = Visibility.Collapsed };
        var state = Ui.Muted(s.GetBool("dimsum.fetch", false) ? Loc.T("dim.loading") : Loc.T("dim.noPhoto"));
        var title = Ui.Text(Loc.T("dim.title"), Tokens.Type.Label, "Mut", FontWeights.Medium);
        var name = Ui.Text(caption, Tokens.Type.Title, "Tx", FontWeights.SemiBold); name.Tag = "literal"; name.MaxWidth = 260;
        var link = Ui.Link(Loc.T("dim.catalogue"), () => OpenCatalogue());
        var text = Ui.Column(2, title, name, state, link);
        var row = Ui.Row(image, new Border { Width = 10 }, text);
        var card = Ui.Card(row, "S1", 12); card.CornerRadius = Tokens.Md; card.Focusable = false;
        AutomationProperties.SetName(card, Loc.T("dim.alt", DimSumRules.Alt(dish, LanguageName()).Length > 0 ? DimSumRules.Alt(dish, LanguageName()) : caption));
        AutomationProperties.SetLiveSetting(card, AutomationLiveSetting.Polite);
        _card.Child = card; _card.Visibility = Visibility.Visible;
        Motion.Enter(card, "toast");
        LastState = s.GetBool("dimsum.fetch", false) ? "loading" : "no-photo";
        if (s.GetBool("dimsum.fetch", false)) _ = LoadImageAsync(dish, image, state, name, card);
        var hide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(DimSumRules.ToastSeconds) };
        hide.Tick += (_, _) => { if (card.IsMouseOver) return; hide.Stop(); _card.Visibility = Visibility.Collapsed; };
        hide.Start();
    }

    public static void OpenCatalogue()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://github.com/Ding-Ding-Projects/dim-sum-photos") { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { _ctx?.Notify(Loc.T("dim.openFail"), "warn"); }
    }

    /// <summary>Fetches the picture from the public catalogue release assets. A failure leaves an explicit unavailable state.</summary>
    private static async Task LoadImageAsync(DimSumDish dish, Image image, TextBlock state, TextBlock name, Border card)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            var catalogue = DimSumRules.ParseCatalog(await http.GetStringAsync(DimSumRules.CatalogUrl));
            if (catalogue.Count == 0) { Set(state, "dim.unavailable"); return; }
            var real = DimSumRules.Pick(catalogue, Random.Shared);
            foreach (var url in DimSumRules.ImageUrls(real))
            {
                try
                {
                    var bytes = await http.GetByteArrayAsync(url);
                    if (bytes.Length > DimSumRules.MaxImageBytes || !DimSumRules.LooksLikePng(bytes)) continue;
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        var bmp = new BitmapImage(); bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.StreamSource = new MemoryStream(bytes); bmp.EndInit(); bmp.Freeze();
                        image.Source = bmp; image.Visibility = Visibility.Visible; name.Text = DimSumRules.Caption(real, LanguageName()); state.Text = Loc.T("dim.photoFrom"); AutomationProperties.SetName(card, Loc.T("dim.alt", DimSumRules.Alt(real, LanguageName())));
                    });
                    LastState = "photo"; return;
                }
                catch (HttpRequestException) { }
            }
            Set(state, "dim.unavailable");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException) { Set(state, "dim.unavailable"); }
    }

    private static void Set(TextBlock state, string key) { LastState = "unavailable"; Application.Current?.Dispatcher.BeginInvoke(() => state.Text = Loc.T(key)); }
}
