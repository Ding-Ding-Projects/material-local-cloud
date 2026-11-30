using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.S3;

/// <summary>The S3 console: buckets, an object browser with uploads and previews, versions, properties, permissions and lifecycle management.</summary>
[Page("s3", 36, "s3.title", Icon = 0xe1db)]
public sealed partial class S3Page : ConsolePage
{
    private ListView<BucketInfo>? _buckets;
    private List<BucketInfo> _known = [];
    private string? _bucket;

    public override IReadOnlyDictionary<string, Str> Strings => S3Strings.All;
    protected override string DefaultSection => "buckets";
    protected override string ProductKey => "s3.title";
    private S3Ops Ops => new(Client ?? throw new InvalidOperationException(Loc.T("kit.stopped")));

    protected override IReadOnlyList<NavGroup> Groups()
    {
        var groups = new List<NavGroup> { new(Loc.T("s3.group.storage"), [new("buckets", Loc.T("s3.nav.buckets"), _known.Count == 0 ? null : _known.Count)]) };
        if (_bucket is not null)
            groups.Add(new(_bucket, [new("b.objects", Loc.T("s3.nav.objects")), new("b.versions", Loc.T("s3.nav.versions")), new("b.properties", Loc.T("s3.nav.properties")), new("b.permissions", Loc.T("s3.nav.permissions")), new("b.management", Loc.T("s3.nav.management"))]));
        return groups;
    }

    protected override FrameworkElement Section(string key)
    {
        if (key.StartsWith("b.", StringComparison.Ordinal) && _bucket is null) key = "buckets";
        return key switch
        {
            "b.objects" => ObjectsSection(),
            "b.versions" => VersionsSection(),
            "b.properties" => PropertiesSection(),
            "b.permissions" => PermissionsSection(),
            "b.management" => ManagementSection(),
            _ => BucketsSection(),
        };
    }

    private void Open(string bucket, string section = "b.objects") { _bucket = bucket; _prefix = ""; _items = []; _next = null; Go(section); }

    // ---- buckets --------------------------------------------------------------------------------------------

    private FrameworkElement BucketsSection()
    {
        Column<BucketInfo>[] columns =
        [
            new("name", Loc.T("s3.col.name"), b => b.Name, 0, IsLink: true), new("created", Loc.T("kit.created"), b => K.Time(b.Created), 190, Mono: true, Sort: b => b.Created),
            new("arn", Loc.T("kit.arn"), b => "arn:aws:s3:::" + b.Name, 0, Mono: true, Default: false),
        ];
        _buckets = new ListView<BucketInfo>(this, Loc.T("s3.nav.buckets"), columns, b => b.Name, "s3.buckets", Loc.T("s3.filter"), Loc.T("s3.empty"), () => Ops.BucketsAsync(), BucketDetails);
        _buckets.Loaded += list => { _known = list.ToList(); NavChanged?.Invoke(); };
        _buckets.Table.EmptyAction = (Loc.T("s3.create"), CreateBucket);
        var table = _buckets.Table;
        table.BulkActions.Add(new(Loc.T("s3.act.open"), s => Open(s[0].Name), Single: true));
        table.BulkActions.Add(new(Loc.T("s3.act.copyArn"), s => { Ui.CopyToClipboard("arn:aws:s3:::" + s[0].Name); Context.Notify(Loc.T("kit.copied", Loc.T("kit.arn")), "good"); }, Single: true));
        table.BulkActions.Add(new(Loc.T("s3.act.empty"), s => _ = EmptyBucket(s[0]), Single: true));
        table.BulkActions.Add(new(Loc.T("kit.delete"), s => _ = DeleteBuckets(s)));
        OnReload(() => _ = _buckets.ReloadAsync(true));
        _ = _buckets.ReloadAsync(false);
        var create = Ui.Action(Loc.T("s3.create"), CreateBucket, "Filled", 0xe145);
        return Frame(Loc.T("s3.nav.buckets"), Loc.T("s3.buckets.help"), _buckets.Split, null, () => Show(Loc.T("s3.title"), Ui.Text(Loc.T("s3.buckets.help"))), table.RefreshButton(), table.ActionsButton(), create);
    }

    private FrameworkElement BucketDetails(BucketInfo b)
    {
        var name = Ui.Heading(b.Name); name.Tag = "literal";
        var info = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        var versioning = Ui.Text("...", Tokens.Type.Body, "Tx"); versioning.Tag = "literal";
        var access = Ui.Text("...", Tokens.Type.Body, "Tx"); access.Tag = "literal";
        _ = Task.Run(async () =>
        {
            try
            {
                var ops = new S3Ops(Client!);
                var v = await ops.VersioningAsync(b.Name); var p = await ops.PublicAccessAsync(b.Name);
                await Application.Current.Dispatcher.InvokeAsync(() => { versioning.Text = v; versioning.Tag = null; access.Text = p.BlockAcls && p.IgnoreAcls && p.BlockPolicy && p.RestrictBuckets ? Loc.T("s3.blocked") : p.BlockAcls || p.IgnoreAcls || p.BlockPolicy || p.RestrictBuckets ? Loc.T("s3.partlyBlocked") : Loc.T("s3.notBlocked"); access.Tag = null; });
            }
            catch (Exception) { }
        });
        var open = Ui.Action(Loc.T("s3.act.open"), () => Open(b.Name), "Filled", 0xe2c8);
        var empty = Ui.Action(Loc.T("s3.act.empty"), () => _ = EmptyBucket(b), "Outlined", 0xe92e);
        var props = new Grid();
        props.ColumnDefinitions.Add(new ColumnDefinition()); props.ColumnDefinitions.Add(new ColumnDefinition()); props.ColumnDefinitions.Add(new ColumnDefinition());
        void Cell(int col, string label, UIElement value) { var s = new StackPanel { Margin = new Thickness(0, 0, 16, 8), Children = { Ui.Text(label, Tokens.Type.Label, "Mut", FontWeights.Medium, wrap: false), value } }; Grid.SetColumn(s, col); props.Children.Add(s); }
        Cell(0, Loc.T("kit.created"), Mono(K.Time(b.Created))); Cell(1, Loc.T("s3.versioning"), versioning); Cell(2, Loc.T("s3.publicAccess"), access);
        info.Children.Add(K.Copyable(Loc.T("kit.arn"), "arn:aws:s3:::" + b.Name, Context)); info.Children.Add(props); info.Children.Add(K.Buttons(open, empty));
        return Ui.Scroll(new StackPanel { Margin = new Thickness(16, 12, 48, 16), Children = { name, info } });
    }

    private static TextBlock Mono(string text) { var t = Ui.Text(text, Tokens.Type.Body, "Tx", mono: true); t.Tag = "literal"; return t; }

    private async Task DeleteBuckets(IReadOnlyList<BucketInfo> selected)
    {
        var title = Loc.T("s3.confirm.delete", selected.Count == 1 ? selected[0].Name : selected.Count.ToString(CultureInfo.InvariantCulture));
        var ok = await Destroy(title, Loc.T("s3.confirm.deleteWarn"), selected.Select(b => (Loc.T("s3.col.name"), b.Name)).ToList(), async () => { foreach (var b in selected) await Ops.DeleteBucketAsync(b.Name); });
        if (ok) { Say("good", Loc.T("s3.deleted", string.Join(", ", selected.Select(b => b.Name)))); if (selected.Any(b => b.Name == _bucket)) _bucket = null; await _buckets!.ReloadAsync(false); }
    }

    private async Task EmptyBucket(BucketInfo b)
    {
        var count = 0;
        try { count = (await Ops.VersionsAsync(b.Name, null, 1000)).Count; } catch (Exception e) when (e is not OperationCanceledException) { Say("bad", Describe(e)); return; }
        var ok = await Destroy(Loc.T("s3.confirm.empty", b.Name), Loc.T("s3.confirm.emptyWarn"), [(Loc.T("s3.col.name"), b.Name), (Loc.T("s3.confirm.entries"), count >= 1000 ? "1,000+" : K.Num(count))], async () => { await Ops.EmptyBucketAsync(b.Name); });
        if (ok) { Say("good", Loc.T("s3.emptied", b.Name)); if (_bucket == b.Name) { _items = []; _next = null; } }
    }

    private void CreateBucket()
    {
        var name = K.Line("", Loc.T("s3.col.name")); name.MinWidth = 320;
        var region = new Drop(Popups.Regions.Select(r => (r, r)).ToList(), Region, Loc.T("s3.region"), literal: true, minWidth: 200);
        var versioning = K.Check(Loc.T("s3.w.versioning"), false);
        var blocks = new[] { K.Check(Loc.T("s3.pab.acls"), true), K.Check(Loc.T("s3.pab.ignoreAcls"), true), K.Check(Loc.T("s3.pab.policy"), true), K.Check(Loc.T("s3.pab.buckets"), true) };
        var tags = new TagEditor(); var review = new StackPanel();
        FrameworkElement StepName() => new StackPanel { Children = { K.InfoCard(Loc.T("s3.w.name"), Loc.T("s3.w.nameInfo")), K.Field(Loc.T("s3.col.name"), name, Loc.T("s3.w.nameHint")), K.Field(Loc.T("s3.region"), region) } };
        string? ValidName() => !S3Ops.ValidBucketName(name.Text.Trim()) ? Loc.T("s3.w.nameBad") : _known.Any(b => b.Name == name.Text.Trim()) ? Loc.T("s3.w.nameUsed") : null;
        FrameworkElement StepSettings() => new StackPanel { Children = { K.InfoCard(Loc.T("s3.w.settings"), Loc.T("s3.w.settingsInfo")), versioning, K.Divider(), Ui.Text(Loc.T("s3.publicAccess"), Tokens.Type.Body, "Tx", FontWeights.Medium), blocks[0], blocks[1], blocks[2], blocks[3] } };
        FrameworkElement StepReview()
        {
            var host = new StackPanel();
            host.IsVisibleChanged += (_, _) =>
            {
                if (!host.IsVisible) return;
                review.Children.Clear();
                review.Children.Add(K.Props([(Loc.T("s3.col.name"), name.Text.Trim(), true), (Loc.T("s3.region"), region.Value, true), (Loc.T("s3.versioning"), versioning.IsChecked == true ? Loc.T("kit.on") : Loc.T("kit.off"), false), (Loc.T("s3.publicAccess"), blocks.All(b => b.IsChecked == true) ? Loc.T("s3.blocked") : blocks.Any(b => b.IsChecked == true) ? Loc.T("s3.partlyBlocked") : Loc.T("s3.notBlocked"), false)], 2));
            };
            host.Children.Add(K.InfoCard(Loc.T("kit.review"), Loc.T("kit.reviewHelp"))); host.Children.Add(review); host.Children.Add(K.Divider());
            host.Children.Add(Ui.Text(Loc.T("kit.tags"), Tokens.Type.Body, "Tx", FontWeights.Medium)); host.Children.Add(tags);
            return host;
        }
        Wizard(Loc.T("s3.create"), [new(Loc.T("s3.w.name"), StepName, ValidName), new(Loc.T("s3.w.settings"), StepSettings), new(Loc.T("kit.review"), StepReview)], Loc.T("s3.create"), async () =>
        {
            var n = name.Text.Trim();
            try
            {
                await Ops.CreateBucketAsync(n, region.Value);
                if (blocks.Any(b => b.IsChecked == true)) await Ops.SetPublicAccessAsync(n, new PublicAccess(blocks[0].IsChecked == true, blocks[1].IsChecked == true, blocks[2].IsChecked == true, blocks[3].IsChecked == true));
                if (versioning.IsChecked == true) await Ops.SetVersioningAsync(n, true);
                if (tags.Tags.Count > 0) await Ops.SetTagsAsync(n, null, tags.Tags.ToList());
                Say("good", Loc.T("s3.created", n));
                _ = ReloadAndSelect(n);
                return null;
            }
            catch (Exception e) when (e is not OperationCanceledException) { return Describe(e); }
        });
    }

    private async Task ReloadAndSelect(string name)
    {
        if (_buckets is null) { _known = await Ops.BucketsAsync(); return; }
        await _buckets.ReloadAsync(false);
        _buckets.Table.Activate(name);
    }
}
