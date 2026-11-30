using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.VirtualDisks;

[Page("virtual-disks", 83, "vd.title", Icon = 0xe14d, Group = "system")]
public sealed class VirtualDisksPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => VirtualDisksStrings.All;

    public override FrameworkElement Build()
    {
        var path = Ui.Input(Context.Settings.GetString("vd.path", ""), Loc.T("vd.path")); path.Tag = "literal"; path.Width = 520; path.HorizontalAlignment = HorizontalAlignment.Left;
        var info = FeatureUi.Area(Loc.T("vd.info"), "", 100, true); var status = FeatureUi.Status();
        DiskInfo? current = null;
        async Task Inspect()
        {
            var p = path.Text.Trim(); Context.Settings.Set("vd.path", p);
            if (p.Length == 0) { info.Text = ""; return; }
            current = Features.VirtualDisks.Inspect(p);
            var d = current;
            if (d.Error is not null) { info.Text = Loc.T("vd.error." + (d.Error is "missing" or "unrecognised" ? d.Error : "other"), d.Error); return; }
            var attached = await Features.VirtualDisks.IsAttachedAsync(p);
            info.Text = string.Join("\n", Loc.T("vd.kind", d.Kind), Loc.T("vd.file", Features.VirtualDisks.FormatBytes(d.FileBytes)), Loc.T("vd.virtual", Features.VirtualDisks.FormatBytes(d.VirtualBytes)), Loc.T("vd.detail", d.Detail), Loc.T("vd.attached", attached switch { true => Loc.T("vd.yes"), false => Loc.T("vd.no"), _ => Loc.T("vd.unknown") }));
        }
        var browse = Ui.Action(Loc.T("vd.browse"), async () => { var f = FeatureUi.PickOpen("Disk images|*.vhd;*.vhdx;*.iso|All files|*.*"); if (f is not null) { path.Text = f; await Inspect(); } }, "Outlined");
        var inspect = Ui.Action(Loc.T("vd.inspect"), async () => await Inspect(), "Tonal");

        async Task Elevated(bool attach, bool readOnly)
        {
            try
            {
                var script = Features.VirtualDisks.MountScript(path.Text.Trim(), attach, readOnly);
                status.Text = Loc.T("vd.waiting");
                var code = await Features.VirtualDisks.RunElevatedAsync(script);
                await Inspect();
                status.Text = code == -1 ? Loc.T("vd.cancelledPrompt") : code == 0 ? Loc.T(attach ? "vd.attachedOk" : "vd.detachedOk") : Loc.T("vd.failedCode", code);
            }
            catch (ArgumentException e) { status.Text = e.Message; }
        }
        var readOnly = Ui.Switch(Loc.T("vd.readOnly"), true, _ => { });
        var attachBtn = Ui.Action(Loc.T("vd.attach"), async () => await Elevated(true, ((System.Windows.Controls.Primitives.ToggleButton)readOnly).IsChecked == true), "Filled");
        var detachBtn = Ui.Action(Loc.T("vd.detach"), async () => await Elevated(false, true), "Outlined");

        var del = Ui.Action(Loc.T("vd.delete"), async () =>
        {
            var p = path.Text.Trim(); var d = Features.VirtualDisks.Inspect(p);
            if (d.Error is not null) { status.Text = Loc.T("vd.deleteRefused"); return; }
            if (await Features.VirtualDisks.IsAttachedAsync(p) != false) { status.Text = Loc.T("vd.deleteAttached"); return; }
            var ok = await SuperConfirmation.ShowAsync(Context, new SuperRequest(Loc.T("vd.deleteTitle", Path.GetFileName(p)), Loc.T("vd.deleteWarn"), [(Loc.T("vd.path"), p), (Loc.T("vd.file", ""), Features.VirtualDisks.FormatBytes(d.FileBytes)), (Loc.T("vd.virtual", ""), Features.VirtualDisks.FormatBytes(d.VirtualBytes))], () => { File.Delete(p); return Task.CompletedTask; }));
            status.Text = ok ? Loc.T("vd.deleted") : Loc.T("vd.kept"); if (ok) { info.Text = ""; }
        }, "Quiet");

        // create
        var newPath = Ui.Input(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "disk.vhdx"), Loc.T("vd.newPath")); newPath.Tag = "literal"; newPath.Width = 520; newPath.HorizontalAlignment = HorizontalAlignment.Left;
        var size = Ui.Input("10", Loc.T("vd.size")); size.Width = 100; size.Tag = "literal";
        var dynamic = Ui.Switch(Loc.T("vd.dynamic"), true, _ => { });
        var create = Ui.Action(Loc.T("vd.create"), () =>
        {
            if (!double.TryParse(size.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var gb) || gb <= 0) { status.Text = Loc.T("vd.badSize"); return; }
            var req = new DiskCreateRequest(newPath.Text.Trim(), Features.VirtualDisks.KindOf(newPath.Text), (long)(gb * 1024 * 1024 * 1024) / 512 * 512, ((System.Windows.Controls.Primitives.ToggleButton)dynamic).IsChecked == true);
            var problem = Features.VirtualDisks.ValidateCreate(req);
            if (problem is not null) { status.Text = Loc.T("vd.create." + problem); return; }
            try { Features.VirtualDisks.Create(req); status.Text = Loc.T("vd.created", req.Path); path.Text = req.Path; _ = Inspect(); }
            catch (System.ComponentModel.Win32Exception e) { status.Text = Loc.T("vd.createFailed", e.Message); }
        }, "Filled");

        var body = new StackPanel
        {
            Children =
            {
                Ui.Muted(Loc.T("vd.elevation")), FeatureUi.Field(Loc.T("vd.path"), path), FeatureUi.Buttons(browse, inspect), info, readOnly, FeatureUi.Buttons(attachBtn, detachBtn, del), status,
                Ui.Heading(Loc.T("vd.createTitle")), FeatureUi.Field(Loc.T("vd.newPath"), newPath), FeatureUi.Buttons(FeatureUi.Field(Loc.T("vd.size"), size), dynamic, create),
            },
        };
        return Ui.PageFrame(Loc.T("vd.title"), Loc.T("vd.help"), body);
    }
}
