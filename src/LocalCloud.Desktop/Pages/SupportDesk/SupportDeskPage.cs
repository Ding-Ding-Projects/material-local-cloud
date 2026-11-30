using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.SupportDesk;

[Page("support-desk", 310, "support.page", Icon = 0xe887, Group = "system")]
public sealed class SupportDeskPage : PageBase
{
    private TicketCategory _category = TicketCategory.ForgotPassword;
    private TicketSeverity _severity = TicketSeverity.High;
    private readonly HashSet<string> _selected = [];
    public override IReadOnlyDictionary<string, Str> Strings => SupportDeskStrings.All;

    /// <summary>The disclosure line: same facts at every funny level, in the language mode chosen.</summary>
    public static string Disclosure() => Loc.T("support.disclosure");

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var store = SupportDeskFeature.Store;
        var search = new SearchBox(Loc.T("support.search"), Loc.T("support.search"));
        var list = new StackPanel(); var count = Ui.Muted("");
        var folder = SupportDeskFeature.FolderToOpen;
        var path = Ui.Text(Loc.T("support.folder", folder), Tokens.Type.Label, "Tx", mono: true); path.Tag = "literal";

        void Render()
        {
            list.Children.Clear();
            var tickets = store.Filter(search.IsRegex ? search.Matches : t => t.Contains(search.Text, StringComparison.OrdinalIgnoreCase));
            count.Text = Loc.T("support.count", tickets.Count);
            if (tickets.Count == 0) list.Children.Add(Ui.Muted(Loc.T("support.empty")));
            foreach (var t in tickets)
            {
                var ticket = t;
                var check = new CheckBox { IsChecked = _selected.Contains(t.Number), Content = t.Number, Margin = new Thickness(0, 0, 10, 0) };
                System.Windows.Automation.AutomationProperties.SetName(check, t.Number);
                check.Click += (_, _) => { if (check.IsChecked == true) _selected.Add(ticket.Number); else _selected.Remove(ticket.Number); };
                var title = Ui.Text(Loc.T("support.cat." + t.Category) + " · " + Loc.T("support.sev." + t.Severity) + " · " + Loc.T("support.st." + t.Status), Tokens.Type.Body, "Tx", FontWeights.Medium);
                var when = Ui.Muted(DateTimeOffset.FromUnixTimeSeconds(t.CreatedUnix).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)); when.Tag = "literal";
                var body = new StackPanel { Children = { Ui.Row(check, title), when } };
                if (t.Description.Length > 0) { var d = Ui.Text(t.Description, Tokens.Type.Body, "Dim"); d.Tag = "literal"; body.Children.Add(d); }
                foreach (var m in t.Messages)
                {
                    var lead = Loc.FunnyLevel >= 1 && Loc.Has("support.lead." + m.Code) ? Loc.T("support.lead." + m.Code) + " " : "";
                    body.Children.Add(Ui.Text(lead + Loc.T("support.msg." + m.Code), Tokens.Type.Body, "Tx"));
                }
                var buttons = Ui.Row(Ui.Action(Loc.T("support.advance"), () => { store.Advance(ticket.Number); Render(); }, "Tonal"), new Border { Width = 8 }, Ui.Action(Loc.T("support.resolveNow"), () => { store.ResolveNow(ticket.Number); Render(); }, "Quiet"));
                body.Children.Add(buttons);
                if (t.Status == TicketStatus.Resolved)
                    body.Children.Add(Ui.Row(Ui.Action(Loc.T("support.openFolder"), () => Context.Notify(SupportDeskFeature.OpenFolder(folder) ? Loc.T("support.opened") : Loc.T("support.openFail", folder), "info"), "Filled", 0xe2c8), new Border { Width = 8 }, Ui.Action(Loc.T("support.copyPath"), () => Ui.CopyToClipboard(folder), "Tonal", 0xe14d)));
                var card = Ui.Card(body, "S2", 12); card.Margin = new Thickness(0, 8, 0, 0);
                list.Children.Add(card);
            }
        }
        search.Changed += Render;

        var desc = Ui.Input("", Loc.T("support.description")); desc.MaxLength = SupportTicketStore.MaxDescription; desc.AcceptsReturn = true; desc.MinHeight = 64; desc.TextWrapping = TextWrapping.Wrap; desc.Tag = "literal";
        var cats = Ui.Segments(Enum.GetValues<TicketCategory>().Select(c => (c.ToString(), Loc.T("support.cat." + c))).ToList(), _category.ToString(), v => _category = Enum.Parse<TicketCategory>(v), Loc.T("support.category"));
        var sevs = Ui.Segments(Enum.GetValues<TicketSeverity>().Select(c => (c.ToString(), Loc.T("support.sev." + c))).ToList(), _severity.ToString(), v => _severity = Enum.Parse<TicketSeverity>(v), Loc.T("support.severity"));
        var disclosure = Ui.Text(Disclosure(), Tokens.Type.Body, "Warn", FontWeights.Medium);
        var form = SettingKit.Section(Loc.T("support.new"), disclosure, Ui.Muted(Loc.T("support.category")), cats, Ui.Muted(Loc.T("support.severity")), sevs, Ui.Muted(Loc.T("support.severityNote")), desc,
            Ui.Action(Loc.T("support.create"), () => { var t = store.Create(_category, _severity, desc.Text, null); desc.Text = ""; Context.Notify(Loc.T("support.created", t.Number), "info"); Render(); }, "Filled", 0xe145), path);
        var actions = Ui.Row(
            Ui.Action(Loc.T("support.export"), () =>
            {
                var file = Path.Combine(FeaturePaths.DataDirectory, "tickets-export-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".json");
                try { File.WriteAllText(file, SupportDeskFeature.Export(store.Tickets)); Context.Notify(Loc.T("support.exported", file), "good"); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Context.Notify(e.Message, "bad"); }
            }, "Tonal", 0xe161), new Border { Width = 8 },
            Ui.Action(Loc.T("support.remove"), () => { store.RemoveMany(_selected); _selected.Clear(); Render(); }, "Quiet", 0xe92e));
        Render();
        var body = Ui.Column(0, form, SettingKit.Section(Loc.T("support.page"), search, count, actions, list));
        return Ui.PageFrame(Loc.T("support.page"), Loc.T("support.help"), body);
    }
}
