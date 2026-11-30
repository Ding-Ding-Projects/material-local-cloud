using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.OfflineDocs;

[Page("docs", 77, "od.title", Icon = 0xe14d, Group = "system")]
public sealed class OfflineDocsPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => OfflineDocsStrings.All;

    private sealed record Article(string Path, string Rel, string Title, string Text, IReadOnlyList<MdBlock> Blocks);
    private static List<Article> _articles = [];
    private static string? _root;

    private static void Load(string folder)
    {
        _root = folder; _articles = [];
        foreach (var f in Directory.EnumerateFiles(folder, "*.md", SearchOption.AllDirectories).Take(500).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var info = new FileInfo(f); if (info.Length > MarkdownLite.MaxChars) continue;
                var blocks = MarkdownLite.Parse(File.ReadAllText(f));
                _articles.Add(new Article(f, Path.GetRelativePath(folder, f).Replace('\\', '/'), MarkdownLite.Title(blocks, Path.GetFileNameWithoutExtension(f)), string.Join("\n", blocks.Select(MarkdownLite.PlainText)), blocks));
            }
            catch (IOException) { }
        }
    }

    public static string? FindDocsFolder()
    {
        var baseDocs = Path.Combine(AppContext.BaseDirectory, "docs"); if (Directory.Exists(baseDocs)) return baseDocs;
        var checkout = ChangelogGit.FindCheckout(AppContext.BaseDirectory);
        var docs = checkout is null ? null : Path.Combine(checkout, "docs");
        return docs is not null && Directory.Exists(docs) ? docs : null;
    }

    public override FrameworkElement Build()
    {
        if (_root is null && FindDocsFolder() is { } found) Load(found);
        var search = new SearchBox(Loc.T("od.search"), Loc.T("od.searchHint"));
        var list = new StackPanel(); var status = FeatureUi.Status();
        var viewer = new FlowDocumentScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 420, IsToolBarVisible = false };
        System.Windows.Automation.AutomationProperties.SetName(viewer, Loc.T("od.reader"));
        Article? current = null;

        void Show(Article a)
        {
            current = a; viewer.Document = Render(a, link =>
            {
                var target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(a.Path)!, link.Split('#')[0].Replace('/', Path.DirectorySeparatorChar)));
                var next = _articles.FirstOrDefault(x => string.Equals(x.Path, target, StringComparison.OrdinalIgnoreCase));
                if (next is not null) Show(next); else Context.Notify(Loc.T("od.missing", link), "warn");
            });
        }
        void Refresh()
        {
            list.Children.Clear();
            var hits = _articles.Where(a => search.Matches(a.Title + "\n" + a.Rel + "\n" + a.Text)).ToList();
            status.Text = _articles.Count == 0 ? Loc.T("od.none") : Loc.T("od.count", hits.Count, _articles.Count);
            foreach (var a in hits)
            {
                var art = a; var row = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
                var l = Ui.Link(a.Title, () => Show(art), a.Title); l.Tag = "literal"; row.Children.Add(l);
                var rel = Ui.Muted(a.Rel); rel.Tag = "literal"; row.Children.Add(rel); list.Children.Add(row);
            }
            if (current is null && hits.Count > 0) Show(hits[0]);
        }
        search.Changed += Refresh;
        var open = Ui.Action(Loc.T("od.open"), () =>
        {
            var d = new Microsoft.Win32.OpenFolderDialog(); if (d.ShowDialog() == true) { Load(d.FolderName); current = null; Refresh(); }
        }, "Outlined");
        var grid = new Grid(); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) }); grid.ColumnDefinitions.Add(new ColumnDefinition());
        var left = Ui.Scroll(list); left.MaxHeight = 560; left.Margin = new Thickness(0, 0, 12, 0);
        Grid.SetColumn(viewer, 1); grid.Children.Add(left); grid.Children.Add(viewer);
        Refresh();
        return Ui.PageFrame(Loc.T("od.title"), Loc.T("od.help"), new StackPanel { Children = { RegexBuilderAttach.Wrap(search, "docs.search", Context), FeatureUi.Buttons(open), status, grid } });
    }

    private static FlowDocument Render(Article a, Action<string> follow)
    {
        var doc = new FlowDocument { PagePadding = new Thickness(8), FontFamily = Tokens.Sans, FontSize = Tokens.Type.Body };
        doc.SetResourceReference(FlowDocument.ForegroundProperty, "Tx"); doc.SetResourceReference(FlowDocument.BackgroundProperty, "Bg");
        void Fill(TextElement host, IEnumerable<MdInline> inlines, System.Windows.Documents.InlineCollection into)
        {
            foreach (var i in inlines)
            {
                switch (i.Kind)
                {
                    case InlineKind.Bold: into.Add(new Bold(new Run(i.Text))); break;
                    case InlineKind.Italic: into.Add(new Italic(new Run(i.Text))); break;
                    case InlineKind.Code: { var r = new Run(i.Text) { FontFamily = Tokens.Mono }; r.SetResourceReference(TextElement.BackgroundProperty, "S2"); into.Add(r); break; }
                    case InlineKind.Link:
                        {
                            var h = new Hyperlink(new Run(i.Text)); h.SetResourceReference(TextElement.ForegroundProperty, "Link"); var target = i.Target;
                            if (MarkdownLite.IsInternalLink(target)) h.Click += (_, _) => follow(target!); else h.ToolTip = target;
                            into.Add(h); break;
                        }
                    default: into.Add(new Run(i.Text)); break;
                }
            }
        }
        foreach (var b in a.Blocks)
        {
            switch (b)
            {
                case MdHeading h: doc.Blocks.Add(new Paragraph(new Run(h.Text)) { FontSize = h.Level switch { 1 => 26, 2 => 21, 3 => 17, _ => 15 }, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 6) }); break;
                case MdParagraph p: { var para = new Paragraph { Margin = new Thickness(0, 0, 0, 8) }; Fill(para, p.Inlines, para.Inlines); doc.Blocks.Add(para); break; }
                case MdQuote q: { var para = new Paragraph { Margin = new Thickness(16, 0, 0, 8), FontStyle = FontStyles.Italic }; Fill(para, q.Inlines, para.Inlines); doc.Blocks.Add(para); break; }
                case MdListItem l: { var para = new Paragraph { Margin = new Thickness(16 + l.Depth * 18, 0, 0, 2) }; para.Inlines.Add(new Run(l.Ordered ? l.Number + ". " : "• ")); Fill(para, l.Inlines, para.Inlines); doc.Blocks.Add(para); break; }
                case MdCode c: { var para = new Paragraph(new Run(c.Text)) { FontFamily = Tokens.Mono, FontSize = 12, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(8) }; para.SetResourceReference(TextElement.BackgroundProperty, "S2"); doc.Blocks.Add(para); break; }
                case MdRule: doc.Blocks.Add(new BlockUIContainer(new Separator())); break;
                case MdTable t:
                    {
                        var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 8) };
                        for (var c = 0; c < t.Header.Count; c++) table.Columns.Add(new TableColumn());
                        var group = new TableRowGroup(); table.RowGroups.Add(group);
                        void Row(IReadOnlyList<string> cells, bool head) { var r = new TableRow(); for (var c = 0; c < t.Header.Count; c++) r.Cells.Add(new TableCell(new Paragraph(new Run(c < cells.Count ? cells[c] : "")) { FontWeight = head ? FontWeights.SemiBold : FontWeights.Normal }) { Padding = new Thickness(6, 3, 6, 3), BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = System.Windows.Media.Brushes.Gray }); group.Rows.Add(r); }
                        Row(t.Header, true); foreach (var r in t.Rows) Row(r, false);
                        doc.Blocks.Add(table); break;
                    }
            }
        }
        return doc;
    }
}
