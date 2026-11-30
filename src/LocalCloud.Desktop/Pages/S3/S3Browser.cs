using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.S3;

/// <summary>One file waiting to go up, going up, or finished.</summary>
public sealed class UploadJob(string name, string key, string path, long total)
{
    public string Name { get; } = name;
    public string Key { get; } = key;
    public string Path { get; } = path;
    public long Total { get; } = total;
    public long Sent { get; set; }
    public string Status { get; set; } = "queued";
    public string Error { get; set; } = "";
    public string Bucket { get; init; } = "";
    public event Action? Changed;
    public void Raise() => Changed?.Invoke();
}

public sealed partial class S3Page
{
    private string _prefix = "";
    private List<S3Item> _items = [];
    private string? _next;
    private readonly List<UploadJob> _uploads = [];
    private bool _uploading;
    private ResourceTable<S3Item>? _table;
    private Button? _more;

    // ---- the object browser ---------------------------------------------------------------------------------

    private FrameworkElement ObjectsSection()
    {
        var bucket = _bucket!;
        Column<S3Item>[] columns =
        [
            new("name", Loc.T("s3.col.name"), i => i.Folder ? i.Name + "/" : i.Name, 0, IsLink: true),
            new("type", Loc.T("kit.type"), i => i.Folder ? Loc.T("s3.folder") : Path.GetExtension(i.Key).TrimStart('.').ToUpperInvariant(), 100, LiteralText: false),
            new("size", Loc.T("s3.col.size"), i => i.Folder ? "-" : K.Bytes(i.Size), 110, Mono: true, Sort: i => i.Size),
            new("modified", Loc.T("s3.col.modified"), i => K.Time(i.Modified), 180, Mono: true, Sort: i => i.Modified ?? default),
            new("class", Loc.T("s3.col.class"), i => i.StorageClass, 130, Mono: true, Default: false),
            new("etag", "ETag", i => i.ETag, 0, Mono: true, Default: false),
        ];
        var table = _table = new ResourceTable<S3Item>(Loc.T("s3.nav.objects"), columns, i => i.Key, Context.Settings, "s3.objects", Loc.T("s3.objects.filter")) { EmptyText = Loc.T("s3.objects.empty"), OnRefresh = () => _ = LoadObjects(false) };
        table.ActiveChanged += i =>
        {
            if (i is null) return;
            if (i.Folder) { _prefix = i.Key; _items = []; _next = null; Go("b.objects"); }
            else InspectObject(i);
        };
        table.BulkActions.Add(new(Loc.T("s3.act.properties"), s => InspectObject(s[0]), Single: true));
        table.BulkActions.Add(new(Loc.T("s3.act.download"), s => _ = DownloadAsync(s)));
        table.BulkActions.Add(new(Loc.T("s3.act.copyUri"), s => { Ui.CopyToClipboard($"s3://{bucket}/{s[0].Key}"); Context.Notify(Loc.T("kit.copied", "S3 URI"), "good"); }, Single: true));
        table.BulkActions.Add(new(Loc.T("s3.act.copyUrl"), s => { Ui.CopyToClipboard((Context.Engine.Connection?.Endpoint ?? "") + S3Ops.ObjectPath(bucket, s[0].Key)); Context.Notify(Loc.T("kit.copied", Loc.T("kit.url")), "good"); }, Single: true));
        table.BulkActions.Add(new(Loc.T("kit.delete"), s => _ = DeleteObjects(s)));
        table.SetItems(_items);
        OnReload(() => { if (_next is null) _ = LoadObjects(false, quiet: true); });
        _ = LoadObjects(false, quiet: _items.Count > 0);

        var more = _more = Ui.Action(Loc.T("s3.objects.more"), () => _ = LoadObjects(true), "Outlined", 0xe5db); more.Visibility = _next is null ? Visibility.Collapsed : Visibility.Visible; more.HorizontalAlignment = HorizontalAlignment.Left;
        var upload = Ui.Action(Loc.T("s3.upload"), UploadFiles, "Filled", 0xe2c6);
        var uploadFolder = Ui.Action(Loc.T("s3.uploadFolder"), UploadFolder, "Outlined", 0xe2cc);
        var create = Ui.Action(Loc.T("s3.createFolder"), CreateFolder, "Outlined", 0xe2cc);

        var crumbs = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        crumbs.Children.Add(Ui.Link(bucket, () => { _prefix = ""; _items = []; _next = null; Go("b.objects"); }));
        var path = "";
        foreach (var part in _prefix.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            path += part + "/"; var target = path;
            crumbs.Children.Add(Ui.Icon(0xe5cc, 16, "Mut"));
            crumbs.Children.Add(Ui.Link(part, () => { _prefix = target; _items = []; _next = null; Go("b.objects"); }));
        }
        foreach (var l in crumbs.Children.OfType<Button>()) if (l.Content is TextBlock t) t.Tag = "literal";

        var root = new StackPanel { AllowDrop = true, Children = { crumbs, table, more, new Border { Height = 12 }, UploadsView() } };
        root.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        root.Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
            Enqueue(paths.SelectMany(p => Directory.Exists(p) ? FilesOf(p, _prefix + Path.GetFileName(p) + "/") : [(p, _prefix + Path.GetFileName(p))]));
        };
        return Frame(Loc.T("s3.nav.objects"), Loc.T("s3.objects.help"), root, null, null, table.RefreshButton(), table.ActionsButton(), create, uploadFolder, upload);
    }

    private async Task LoadObjects(bool append, bool quiet = false)
    {
        var bucket = _bucket; var prefix = _prefix;
        if (bucket is null || Client is null) { _table?.SetItems([]); return; }
        if (!quiet && !append) _table?.SetLoading();
        try
        {
            var page = await Ops.ListAsync(bucket, prefix, append ? _next : null);
            if (bucket != _bucket || prefix != _prefix) return;
            var items = append ? _items.Concat(page.Items).ToList() : page.Items.ToList();
            var same = !append && quiet && items.Count == _items.Count && items.Zip(_items).All(p => p.First.ToString() == p.Second.ToString());
            _items = items; _next = page.Next;
            if (_more is not null) _more.Visibility = _next is null ? Visibility.Collapsed : Visibility.Visible;
            if (!same) _table?.SetItems(_items);
        }
        catch (Exception e) when (e is not OperationCanceledException) { _table?.SetError(Describe(e)); }
    }

    private void CreateFolder()
    {
        var name = K.Line("", Loc.T("s3.folderName")); name.MinWidth = 320;
        Form(Loc.T("s3.createFolder"), K.Field(Loc.T("s3.folderName"), name, Loc.T("s3.folderHint")), Loc.T("kit.create"), async () =>
        {
            var n = name.Text.Trim().Trim('/');
            if (n.Length == 0 || n.Contains("//", StringComparison.Ordinal)) return Loc.T("s3.folderBad");
            await Ops.CreateFolderAsync(_bucket!, _prefix + n);
            Say("good", Loc.T("s3.folderCreated", n));
            return null;
        }, () => _ = LoadObjects(false));
    }

    // ---- upload queue ---------------------------------------------------------------------------------------

    private void UploadFiles()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true };
        if (dialog.ShowDialog() != true) return;
        Enqueue(dialog.FileNames.Select(p => (p, _prefix + Path.GetFileName(p))));
    }

    private void UploadFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog();
        if (dialog.ShowDialog() != true) return;
        Enqueue(FilesOf(dialog.FolderName, _prefix + Path.GetFileName(dialog.FolderName.TrimEnd('\\', '/')) + "/"));
    }

    private static IEnumerable<(string Path, string Key)> FilesOf(string folder, string prefix) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => (f, prefix + Path.GetRelativePath(folder, f).Replace('\\', '/')));

    /// <summary>Adds files to the upload queue and starts the worker when it is idle.</summary>
    public void Enqueue(IEnumerable<(string Path, string Key)> files)
    {
        var bucket = _bucket; if (bucket is null) return;
        var added = 0;
        foreach (var (path, key) in files)
        {
            try { _uploads.Add(new UploadJob(Path.GetFileName(path), key, path, new FileInfo(path).Length) { Bucket = bucket }); added++; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("warn", Path.GetFileName(path) + ": " + e.Message); }
        }
        if (added == 0) return;
        Go("b.objects");
        if (!_uploading) _ = RunUploads();
    }

    private async Task RunUploads()
    {
        _uploading = true;
        var done = 0; var failed = 0;
        try
        {
            while (_uploads.FirstOrDefault(j => j.Status == "queued") is { } job)
            {
                job.Status = "uploading"; job.Raise();
                try
                {
                    if (Client is null) throw new InvalidOperationException(Loc.T("kit.stopped"));
                    await Ops.UploadAsync(job.Bucket, job.Key, job.Path, S3Ops.ContentTypeOf(job.Name), sent => { job.Sent = sent; Application.Current.Dispatcher.InvokeAsync(job.Raise); });
                    job.Sent = job.Total; job.Status = "done"; done++;
                }
                catch (Exception e) when (e is not OperationCanceledException) { job.Status = "failed"; job.Error = Describe(e); failed++; }
                job.Raise();
            }
        }
        finally { _uploading = false; }
        if (done > 0) Say("good", Loc.T("s3.uploaded", done));
        if (failed > 0) Say("bad", Loc.T("s3.uploadFailed", failed));
        if (CurrentSection == "b.objects") await LoadObjects(false);
    }

    private FrameworkElement UploadsView()
    {
        var host = new StackPanel();
        var handlers = new List<(UploadJob Job, Action Handler)>();
        void Render()
        {
            host.Children.Clear();
            foreach (var (j, h) in handlers) j.Changed -= h;
            handlers.Clear();
            if (_uploads.Count == 0) { host.Children.Add(Ui.Muted(Loc.T("s3.uploads.none"))); return; }
            foreach (var job in _uploads.TakeLast(30))
            {
                var name = Ui.Text(job.Key, Tokens.Type.Body, "Tx", mono: true, wrap: false); name.Tag = "literal";
                var bar = K.Bar(job.Sent, job.Total, Loc.T("s3.uploads.progress", job.Name), job.Status == "failed" ? "Bad" : job.Status == "done" ? "Good" : "Accent");
                var status = Ui.Text(StatusText(job), Tokens.Type.Label, job.Status == "failed" ? "Bad" : "Mut", wrap: false);
                if (job.Status == "failed") status.Tag = "literal";
                var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
                bar.Margin = new Thickness(12, 0, 12, 0); bar.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(bar, 1); Grid.SetColumn(status, 2);
                grid.Children.Add(name); grid.Children.Add(bar); grid.Children.Add(status);
                host.Children.Add(grid);
                void Update() { bar.Value = Math.Min(job.Sent, Math.Max(1, job.Total)); status.Text = StatusText(job); }
                job.Changed += Update; handlers.Add((job, Update));
            }
        }
        Render();
        var clear = Ui.Action(Loc.T("s3.uploads.clear"), () => { _uploads.RemoveAll(j => j.Status is "done" or "failed"); Render(); }, "Quiet", 0xe872);
        var card = Container.Create(Loc.T("s3.uploads"), host, Loc.T("s3.uploads.help"), clear);
        card.Unloaded += (_, _) => { foreach (var (j, h) in handlers) j.Changed -= h; handlers.Clear(); };
        return card;
    }

    private static string StatusText(UploadJob j) => j.Status switch
    {
        "queued" => Loc.T("s3.uploads.queued"),
        "uploading" => Loc.T("s3.uploads.uploading", K.Bytes(j.Sent), K.Bytes(j.Total)),
        "done" => Loc.T("s3.uploads.done", K.Bytes(j.Total)),
        _ => j.Error,
    };

    // ---- download, delete, preview --------------------------------------------------------------------------

    private async Task DownloadAsync(IReadOnlyList<S3Item> selected)
    {
        var bucket = _bucket!;
        try
        {
            if (selected.Count == 1 && !selected[0].Folder)
            {
                var dialog = new Microsoft.Win32.SaveFileDialog { FileName = selected[0].Name };
                if (dialog.ShowDialog() != true) return;
                var data = await Ops.GetAsync(bucket, selected[0].Key);
                await File.WriteAllBytesAsync(dialog.FileName, data.Bytes);
                Say("good", Loc.T("s3.downloaded", 1, Path.GetDirectoryName(dialog.FileName) ?? ""));
                return;
            }
            var folder = new Microsoft.Win32.OpenFolderDialog();
            if (folder.ShowDialog() != true) return;
            var count = 0;
            foreach (var item in selected)
            {
                var keys = item.Folder ? (await Ops.AllUnderAsync(bucket, item.Key)).Select(i => i.Key).ToList() : [item.Key];
                foreach (var key in keys)
                {
                    var relative = _prefix.Length > 0 && key.StartsWith(_prefix, StringComparison.Ordinal) ? key[_prefix.Length..] : key;
                    var target = Path.GetFullPath(Path.Combine(folder.FolderName, relative.Replace('/', Path.DirectorySeparatorChar)));
                    if (!target.StartsWith(Path.GetFullPath(folder.FolderName), StringComparison.OrdinalIgnoreCase)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await File.WriteAllBytesAsync(target, (await Ops.GetAsync(bucket, key)).Bytes);
                    count++;
                }
            }
            Say("good", Loc.T("s3.downloaded", count, folder.FolderName));
        }
        catch (Exception e) when (e is not OperationCanceledException) { Say("bad", e is IOException or UnauthorizedAccessException ? e.Message : Describe(e)); }
    }

    private async Task DeleteObjects(IReadOnlyList<S3Item> selected)
    {
        var bucket = _bucket!;
        var facts = new List<(string, string)> { (Loc.T("s3.col.name"), bucket), (Loc.T("s3.objects.count"), K.Num(selected.Count)) };
        facts.AddRange(selected.Take(3).Select(i => (Loc.T("s3.object"), i.Key)));
        var ok = await Destroy(Loc.T("s3.confirm.deleteObjects", selected.Count), Loc.T(selected.Any(i => i.Folder) ? "s3.confirm.deleteFolderWarn" : "s3.confirm.deleteObjectsWarn"), facts, async () =>
        {
            foreach (var i in selected) { if (i.Folder) await Ops.DeleteFolderAsync(bucket, i.Key); else await Ops.DeleteAsync(bucket, i.Key); }
        });
        if (ok) { Say("good", Loc.T("s3.objects.deleted", selected.Count)); await LoadObjects(false); }
    }

    private void InspectObject(S3Item item)
    {
        var bucket = _bucket!;
        var panel = new StackPanel();
        var name = Ui.Heading(item.Name); name.Tag = "literal";
        panel.Children.Add(name);
        panel.Children.Add(new Border { Height = 8 });
        panel.Children.Add(K.Copyable("S3 URI", $"s3://{bucket}/{item.Key}", Context));
        panel.Children.Add(K.Props([(Loc.T("s3.col.size"), K.Bytes(item.Size), true), (Loc.T("s3.col.modified"), K.Time(item.Modified), true), ("ETag", item.ETag, true), (Loc.T("s3.col.class"), item.StorageClass, true)], 2));
        panel.Children.Add(K.Buttons(Ui.Action(Loc.T("s3.act.download"), () => _ = DownloadAsync([item]), "Filled", 0xf090)));
        var preview = new StackPanel { Children = { Ui.Muted(Loc.T("tbl.loading")) } };
        var tagHost = new StackPanel();
        panel.Children.Add(Ui.Text(Loc.T("s3.preview"), Tokens.Type.Body, "Tx", FontWeights.Medium)); panel.Children.Add(preview);
        panel.Children.Add(K.Divider()); panel.Children.Add(Ui.Text(Loc.T("kit.tags"), Tokens.Type.Body, "Tx", FontWeights.Medium)); panel.Children.Add(tagHost);
        Context.Inspect(panel);
        _ = Task.Run(async () =>
        {
            try
            {
                var ops = new S3Ops(Client!);
                var tags = await ops.TagsAsync(bucket, item.Key);
                ObjectData? data = item.Size <= 4 * 1024 * 1024 ? await ops.GetAsync(bucket, item.Key) : null;
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    preview.Children.Clear();
                    if (data is null) preview.Children.Add(Ui.Muted(Loc.T("s3.preview.large")));
                    else if (S3Ops.IsImage(data.ContentType))
                    {
                        try
                        {
                            var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = new MemoryStream(data.Bytes); image.EndInit();
                            preview.Children.Add(new Image { Source = image, MaxHeight = 260, Stretch = System.Windows.Media.Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left });
                        }
                        catch (Exception) { preview.Children.Add(Ui.Muted(Loc.T("s3.preview.none"))); }
                    }
                    else if (S3Ops.IsText(data.ContentType, data.Bytes)) preview.Children.Add(K.Code(Encoding.UTF8.GetString(data.Bytes, 0, Math.Min(data.Bytes.Length, 65536)), Loc.T("s3.preview"), 160, readOnly: true));
                    else preview.Children.Add(Ui.Muted(Loc.T("s3.preview.none")));
                    if (data is not null && data.Metadata.Count > 0) preview.Children.Add(K.Props(data.Metadata.Select(m => ("x-amz-meta-" + m.Key, m.Value, true)), 1));
                    var editor = new TagEditor(tags.Select(t => (t.Key, t.Value)));
                    tagHost.Children.Add(editor); tagHost.Children.Add(new Border { Height = 8 });
                    tagHost.Children.Add(Ui.Action(Loc.T("kit.saveTags"), async () => await Do(() => Ops.SetTagsAsync(bucket, item.Key, editor.Tags.ToList()), Loc.T("kit.tagsSaved")), "Outlined", 0xe161));
                });
            }
            catch (Exception e) when (e is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => { preview.Children.Clear(); preview.Children.Add(Ui.Muted(e is LocalCloud.Client.EngineException ? Describe(e) : e.Message)); }); }
        });
    }
}
