using System.IO;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Base64;

[Page("base64", 72, "b64.title", Icon = 0xe86f, Group = "system")]
public sealed class Base64Page : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => Base64Strings.All;
    private static readonly string[] Variants = ["Standard", "UrlSafe", "Mime"];
    private CancellationTokenSource? _cts;

    public override FrameworkElement Build() => Ui.PageFrame(Loc.T("b64.title"), Loc.T("b64.help"), FeatureUi.Tabs(Loc.T("b64.tabs"), (Loc.T("b64.text"), TextTab), (Loc.T("b64.file"), FileTab), (Loc.T("b64.url"), UrlTab)));

    private static (ComboBox Variant, ComboBox Enc, CheckBox Padding, CheckBox Strict) Options()
    {
        var v = FeatureUi.Combo(Loc.T("b64.variant"), Variants, "Standard"); var e = FeatureUi.Combo(Loc.T("b64.encoding"), Enum.GetNames<TextEncodingKind>(), "Utf8");
        var p = new CheckBox { Content = Loc.T("b64.padding"), IsChecked = true, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        var s = new CheckBox { Content = Loc.T("b64.strict"), IsChecked = false, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(p, Loc.T("b64.padding")); System.Windows.Automation.AutomationProperties.SetName(s, Loc.T("b64.strict"));
        return (v, e, p, s);
    }

    private FrameworkElement TextTab()
    {
        var (v, e, p, s) = Options();
        var input = FeatureUi.Area(Loc.T("b64.input"), "", 120); var output = FeatureUi.Area(Loc.T("b64.output"), "", 120, true); var status = FeatureUi.Status();
        Base64Variant Var() => Enum.Parse<Base64Variant>((string)v.SelectedItem); TextEncodingKind Enc() => Enum.Parse<TextEncodingKind>((string)e.SelectedItem);
        byte[] last = [];
        var encode = Ui.Action(Loc.T("b64.encode"), () =>
        {
            var b = Base64Tools.GetBytes(input.Text, Enc());
            if (!b.Success) { status.Text = b.Error ?? ""; return; }
            output.Text = Base64Tools.Encode(b.Bytes, Var(), p.IsChecked == true); last = b.Bytes;
            status.Text = Loc.T("b64.ok", b.Bytes.Length, Base64Tools.Sha256Hex(b.Bytes));
        });
        var decode = Ui.Action(Loc.T("b64.decode"), () =>
        {
            var r = Base64Tools.Decode(input.Text, Var(), s.IsChecked == true, p.IsChecked == true);
            if (!r.Success) { status.Text = Loc.T("b64.fail", r.Error ?? "", r.ErrorOffset); return; }
            last = r.Bytes; var text = Base64Tools.TryGetString(r.Bytes, Enc(), out _);
            output.Text = text ?? ""; status.Text = text is null ? Loc.T("b64.notText") : Loc.T("b64.ok", r.Bytes.Length, Base64Tools.Sha256Hex(r.Bytes));
        }, "Tonal");
        var swap = Ui.Action(Loc.T("b64.swap"), () => input.Text = output.Text, "Outlined");
        var copy = Ui.Action(Loc.T("b64.copy"), () => Ui.CopyToClipboard(output.Text), "Outlined");
        var save = Ui.Action(Loc.T("b64.saveBytes"), () => { var f = FeatureUi.PickSave("decoded.bin"); if (f is not null) File.WriteAllBytes(f, last); }, "Outlined");
        return new StackPanel { Children = { FeatureUi.Buttons(v, e, p, s), FeatureUi.Field(Loc.T("b64.input"), input), FeatureUi.Buttons(encode, decode, swap, copy, save), status, FeatureUi.Field(Loc.T("b64.output"), output) } };
    }

    private FrameworkElement FileTab()
    {
        var (v, _, p, s) = Options(); var status = FeatureUi.Status(); var bar = new ProgressBar { Height = 6, Minimum = 0, Maximum = 1 };
        System.Windows.Automation.AutomationProperties.SetName(bar, Loc.T("b64.file"));
        Base64Variant Var() => Enum.Parse<Base64Variant>((string)v.SelectedItem);
        var cancel = Ui.Action(Loc.T("b64.cancel"), () => _cts?.Cancel(), "Quiet");
        var enc = Ui.Action(Loc.T("b64.encodeFile"), async () =>
        {
            var src = FeatureUi.PickOpen(); if (src is null) return; var dst = FeatureUi.PickSave(Path.GetFileName(src) + ".b64.txt"); if (dst is null) return;
            _cts = new CancellationTokenSource(); var len = Math.Max(1, new FileInfo(src).Length);
            try
            {
                await using var i = File.OpenRead(src); await using var o = File.CreateText(dst);
                var hash = await Base64Tools.EncodeStreamAsync(i, o, Var(), p.IsChecked == true, new Progress<long>(x => bar.Value = x / (double)len), _cts.Token);
                status.Text = Loc.T("b64.fileDone", dst, len, hash);
            }
            catch (OperationCanceledException) { status.Text = Loc.T("b64.cancelled"); try { File.Delete(dst); } catch (IOException) { } }
        });
        var dec = Ui.Action(Loc.T("b64.decodeFile"), async () =>
        {
            var src = FeatureUi.PickOpen(); if (src is null) return; var dst = FeatureUi.PickSave("decoded.bin"); if (dst is null) return;
            _cts = new CancellationTokenSource(); var token = _cts.Token;
            try
            {
                var text = await File.ReadAllTextAsync(src, token); var variant = Var(); var strict = s.IsChecked == true; var pad = p.IsChecked == true;
                var r = await Task.Run(() => Base64Tools.Decode(text, variant, strict, pad, x => Application.Current.Dispatcher.BeginInvoke(() => bar.Value = x), token), token);
                if (!r.Success) { status.Text = Loc.T("b64.fail", r.Error ?? "", r.ErrorOffset); return; }
                await File.WriteAllBytesAsync(dst, r.Bytes, token); status.Text = Loc.T("b64.fileDone", dst, r.Bytes.Length, Base64Tools.Sha256Hex(r.Bytes));
            }
            catch (OperationCanceledException) { status.Text = Loc.T("b64.cancelled"); }
        }, "Tonal");
        return new StackPanel { Children = { FeatureUi.Buttons(v, p, s), FeatureUi.Buttons(enc, dec, cancel), bar, status } };
    }

    private FrameworkElement UrlTab()
    {
        var mime = Ui.Input("application/octet-stream", Loc.T("b64.mime")); mime.Tag = "literal"; mime.Width = 280; mime.HorizontalAlignment = HorizontalAlignment.Left;
        var url = FeatureUi.Area(Loc.T("b64.dataUrl"), "", 120); var status = FeatureUi.Status(); byte[] parsed = [];
        var build = Ui.Action(Loc.T("b64.build"), () => { var f = FeatureUi.PickOpen(); if (f is null) return; var b = File.ReadAllBytes(f); url.Text = Base64Tools.BuildDataUrl(mime.Text, b); status.Text = Loc.T("b64.ok", b.Length, Base64Tools.Sha256Hex(b)); });
        var parse = Ui.Action(Loc.T("b64.parse"), () =>
        {
            if (!Base64Tools.TryParseDataUrl(url.Text, out var d, out var err) || d is null) { status.Text = err ?? ""; return; }
            parsed = d.Bytes; mime.Text = d.MimeType; status.Text = Loc.T("b64.ok", d.Bytes.Length, Base64Tools.Sha256Hex(d.Bytes));
        }, "Tonal");
        var save = Ui.Action(Loc.T("b64.saveBytes"), () => { var f = FeatureUi.PickSave("data.bin"); if (f is not null) File.WriteAllBytes(f, parsed); }, "Outlined");
        return new StackPanel { Children = { FeatureUi.Field(Loc.T("b64.mime"), mime), FeatureUi.Buttons(build, parse, save), FeatureUi.Field(Loc.T("b64.dataUrl"), url), status } };
    }
}
