using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Updates;

[Page("updates", 81, "up.title", Icon = 0xe14d, Group = "system")]
public sealed class UpdatesPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => UpdatesStrings.All;
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };

    public override FrameworkElement Build()
    {
        var s = Context.Settings;
        var running = UpdateFeed.CleanRunningVersion(typeof(UpdatesPage).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0");
        var feed = Ui.Input(s.GetString("updates.feed", ""), Loc.T("up.feed"), Loc.T("up.feedHint")); feed.Tag = "literal"; feed.Width = 520; feed.HorizontalAlignment = HorizontalAlignment.Left;
        var package = Ui.Input(s.GetString("updates.package", "MaterialLocalCloud"), Loc.T("up.package")); package.Tag = "literal"; package.Width = 240; package.HorizontalAlignment = HorizontalAlignment.Left;
        var network = Ui.Switch(Loc.T("up.network"), s.GetBool("updates.network", false), v => s.Set("updates.network", v));
        var result = FeatureUi.Status(); var list = FeatureUi.Area(Loc.T("up.releases"), "", 100, true);
        var check = Ui.Action(Loc.T("up.check"), async () =>
        {
            s.Set("updates.feed", feed.Text); s.Set("updates.package", package.Text);
            try
            {
                string text; var src = feed.Text.Trim();
                if (src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    if (!s.GetBool("updates.network", false)) { result.Text = Loc.T("up.networkOff"); return; }
                    var uri = new Uri(src.TrimEnd('/') + (src.EndsWith("RELEASES", StringComparison.Ordinal) ? "" : "/RELEASES"));
                    using var r = await Http.GetAsync(uri); r.EnsureSuccessStatusCode(); text = await r.Content.ReadAsStringAsync();
                }
                else
                {
                    var path = Directory.Exists(src) ? Path.Combine(src, "RELEASES") : src;
                    if (!File.Exists(path) || new FileInfo(path).Length > UpdateFeed.MaxFeedChars) { result.Text = Loc.T("up.noFeed"); return; }
                    text = await File.ReadAllTextAsync(path);
                }
                var releases = UpdateFeed.ParseReleases(text); var d = UpdateFeed.Decide(running, package.Text.Trim(), releases);
                list.Text = string.Join("\n", releases.Select(r => r.Version + (r.IsDelta ? "  delta  " : "  full   ") + OllamaClient.FormatSize(r.Size) + (r.RolloutPercent is { } p ? "  " + p + "%" : "")));
                result.Text = d.UpdateAvailable ? Loc.T("up.available", d.NewestVersion) : Loc.T("up.current", running);
            }
            catch (Exception e) when (e is InvalidDataException or HttpRequestException or UriFormatException or IOException or TaskCanceledException) { result.Text = Loc.T("up.failed", e.Message); }
        }, "Filled");

        // update coming soon
        var repo = Ui.Input(s.GetString("updates.repo", "Ding-Ding-Projects/material-local-cloud"), Loc.T("up.repo")); repo.Tag = "literal"; repo.Width = 320; repo.HorizontalAlignment = HorizontalAlignment.Left;
        var workflow = Ui.Input(s.GetString("updates.workflow", "release.yml"), Loc.T("up.workflow")); workflow.Tag = "literal"; workflow.Width = 200; workflow.HorizontalAlignment = HorizontalAlignment.Left;
        var soonOn = Ui.Switch(Loc.T("up.soon"), s.GetBool("updates.soon", false), v => s.Set("updates.soon", v));
        var soon = new StackPanel(); var soonStatus = FeatureUi.Status();
        var refresh = Ui.Action(Loc.T("up.soonRefresh"), async () =>
        {
            soon.Children.Clear();
            if (!s.GetBool("updates.soon", false)) { soonStatus.Text = Loc.T("up.soonOff"); return; }
            var uri = UpdateComingSoon.FeedUri(repo.Text.Trim(), workflow.Text.Trim());
            if (uri is null || !UpdateComingSoon.IsAllowed(uri)) { soonStatus.Text = Loc.T("up.soonBad"); return; }
            s.Set("updates.repo", repo.Text.Trim()); s.Set("updates.workflow", workflow.Text.Trim());
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, uri); req.Headers.UserAgent.ParseAdd("MaterialLocalCloud"); req.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var r = await Http.SendAsync(req); r.EnsureSuccessStatusCode();
                var d = UpdateComingSoon.Describe(UpdateComingSoon.ParseRuns(await r.Content.ReadAsStringAsync()), DateTimeOffset.Now);
                if (d is null) { soonStatus.Text = Loc.T("up.soonNone"); return; }
                soonStatus.Text = "";
                soon.Children.Add(Ui.Heading(Loc.T("up.soonTitle")));
                soon.Children.Add(Ui.Text(Loc.T("up.soonBuild", d.Run.Number, d.Run.Sha.Length >= 7 ? d.Run.Sha[..7] : d.Run.Sha)));
                soon.Children.Add(Ui.Text(Loc.T("up.soonState", d.Run.Status)));
                soon.Children.Add(Ui.Text(Loc.T("up.soonStarted", d.StartedText, d.ElapsedText)));
                soon.Children.Add(Ui.Muted(d.EstimateText is null ? Loc.T("up.soonNoEstimate") : Loc.T("up.soonEstimate", d.EstimateText)));
            }
            catch (Exception e) when (e is InvalidDataException or HttpRequestException or TaskCanceledException) { soonStatus.Text = Loc.T("up.failed", e.Message); }
        }, "Tonal");

        var previewOk = Ui.Action(Loc.T("up.previewOk"), () => UpdateTakeover.Show(Context, new InstallOutcome(true, "MaterialLocalCloud " + running, "Preview only, nothing was installed", 0, TimeSpan.FromSeconds(42), "Update.exe --update", ""), () => Context.Notify(Loc.T("up.previewNote"), "info")), "Outlined");
        var previewBad = Ui.Action(Loc.T("up.previewBad"), () => UpdateTakeover.Show(Context, new InstallOutcome(false, "MaterialLocalCloud 9.9.9", "Preview only, nothing was installed", 1603, TimeSpan.FromSeconds(7), "Update.exe --update https://user:pa55word@example.invalid/feed --token ghp_abcdefghijklmnopqrstuvwxyz0123456789", "Downloading 100%\nApplying delta\nerror: the package signature could not be verified\npassword=hunter2"), null), "Outlined");

        var body = new StackPanel
        {
            Children =
            {
                Ui.Text(Loc.T("up.running", running)), Ui.Heading(Loc.T("up.feedTitle")), FeatureUi.Field(Loc.T("up.feed"), feed), FeatureUi.Field(Loc.T("up.package"), package), network, Ui.Muted(Loc.T("up.networkNotice")), FeatureUi.Buttons(check), result, list,
                Ui.Heading(Loc.T("up.soonTitle")), Ui.Muted(Loc.T("up.soonNotice")), soonOn, FeatureUi.Buttons(FeatureUi.Field(Loc.T("up.repo"), repo), FeatureUi.Field(Loc.T("up.workflow"), workflow), refresh), soonStatus, soon,
                Ui.Heading(Loc.T("up.previews")), Ui.Muted(Loc.T("up.previewHelp")), FeatureUi.Buttons(previewOk, previewBad),
            },
        };
        return Ui.PageFrame(Loc.T("up.title"), Loc.T("up.help"), body);
    }
}
