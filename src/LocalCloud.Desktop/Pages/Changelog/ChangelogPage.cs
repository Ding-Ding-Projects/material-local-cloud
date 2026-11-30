using System.IO;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Changelog;

[Page("changelog", 76, "cl.title", Icon = 0xe14d, Group = "system")]
public sealed class ChangelogPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => ChangelogStrings.All;
    private static ChangelogData? _data;

    public override FrameworkElement Build()
    {
        var list = new StackPanel(); var status = FeatureUi.Status();
        var search = new SearchBox(Loc.T("cl.search"), Loc.T("cl.searchHint"));
        var from = Ui.Input("", Loc.T("cl.from"), "yyyy-mm-dd"); from.Width = 130; from.Tag = "literal";
        var to = Ui.Input("", Loc.T("cl.to"), "yyyy-mm-dd"); to.Width = 130; to.Tag = "literal";
        IReadOnlyList<ChangelogGroup> shown = [];
        void Render()
        {
            list.Children.Clear();
            if (_data is null) { status.Text = Loc.T("cl.none"); return; }
            var err = ChangelogModel.ValidateRange(from.Text, to.Text, out var start, out var end);
            if (err.Length > 0) { status.Text = Loc.T("cl.badRange"); return; }
            shown = ChangelogModel.Filter(_data, search.Matches, start, end);
            status.Text = Loc.T("cl.shown", shown.Sum(g => g.Entries.Count), _data.EntryCount);
            foreach (var g in shown)
            {
                list.Children.Add(Ui.Heading(g.Version + (g.Date.Length > 0 ? " (" + g.Date + ")" : "")));
                foreach (var cat in ChangelogModel.ByCategory(g))
                {
                    var head = Ui.Muted(Loc.T("cl.cat." + cat.Key.ToLowerInvariant())); head.Margin = new Thickness(0, 6, 0, 2); list.Children.Add(head);
                    foreach (var e in cat)
                    {
                        var entry = e;
                        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2) };
                        var sha = Ui.Link(ChangelogModel.ShortSha(entry.Sha), () => Ui.CopyToClipboard(entry.Sha), Loc.T("cl.copySha") + " " + ChangelogModel.ShortSha(entry.Sha)); sha.Tag = "literal"; sha.Margin = new Thickness(0, 0, 8, 0);
                        var date = Ui.Muted(entry.Date); date.Margin = new Thickness(0, 0, 8, 0); date.Tag = "literal";
                        var subject = Ui.Text(entry.Subject); subject.Tag = "literal";
                        row.Children.Add(sha); row.Children.Add(date); row.Children.Add(subject); list.Children.Add(row);
                    }
                }
            }
        }
        search.Changed += Render; from.TextChanged += (_, _) => Render(); to.TextChanged += (_, _) => Render();
        var git = Ui.Action(Loc.T("cl.fromGit"), () =>
        {
            var folder = ChangelogGit.FindCheckout(AppContext.BaseDirectory);
            var d = folder is null ? null : ChangelogGit.FromCheckout(folder);
            if (d is null) { status.Text = Loc.T("cl.noGit"); return; }
            _data = d; Render();
        }, "Tonal");
        var open = Ui.Action(Loc.T("cl.open"), () =>
        {
            var f = FeatureUi.PickOpen("JSON|*.json"); if (f is null) return;
            try { _data = ChangelogModel.Parse(File.ReadAllText(f)); Render(); } catch (InvalidDataException e) { status.Text = e.Message; }
        }, "Outlined");
        var copy = Ui.Action(Loc.T("cl.copyMd"), () => { if (_data is not null) Ui.CopyToClipboard(ChangelogModel.ToMarkdown(_data, shown, from.Text + " " + to.Text, search.Text)); }, "Outlined");
        var save = Ui.Action(Loc.T("cl.saveMd"), () => { if (_data is null) return; var f = FeatureUi.PickSave("CHANGELOG.md", "Markdown|*.md"); if (f is not null) File.WriteAllText(f, ChangelogModel.ToMarkdown(_data, shown, from.Text + " " + to.Text, search.Text)); }, "Outlined");
        if (_data is null) { var folder = ChangelogGit.FindCheckout(AppContext.BaseDirectory); if (folder is not null) _data = ChangelogGit.FromCheckout(folder); }
        Render();
        var body = new StackPanel { Children = { RegexBuilderAttach.Wrap(search, "changelog.search", Context), FeatureUi.Buttons(from, to, git, open, copy, save), status, list } };
        return Ui.PageFrame(Loc.T("cl.title"), Loc.T("cl.help"), body);
    }
}
