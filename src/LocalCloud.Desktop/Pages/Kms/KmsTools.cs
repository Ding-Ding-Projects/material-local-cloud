using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Kms;

public sealed partial class KmsPage
{
    private string? _toolKey;
    private string _toolOp = "encrypt";

    private FrameworkElement ToolsSection()
    {
        if (_known.Count == 0 && Client is not null) _ = LoadKnownThenRebuild();
        var usable = _known.Where(k => k.Key.Enabled).ToList();
        if (usable.Count == 0) return Frame(Loc.T("kms.nav.tools"), Loc.T("kms.tools.help"), K.Notice("info", Client is null ? Loc.T("kit.stopped") : Loc.T("kms.tools.noKeys"), Loc.T("kms.create"), CreateKey));
        if (usable.All(k => k.Key.Id != _toolKey)) _toolKey = (usable.FirstOrDefault(k => k.Key.Symmetric) ?? usable[0]).Key.Id;

        var keyDrop = new Drop(usable.Select(k => (k.Key.Id, k.Title + "  ·  " + k.Key.Spec)).ToList(), _toolKey!, Loc.T("kms.tools.key"), literal: true, minWidth: 320);
        var current = () => usable.First(k => k.Key.Id == _toolKey).Key;
        Action sync = () => { };
        var op = Ui.Segments([("encrypt", Loc.T("kms.tools.encrypt")), ("decrypt", Loc.T("kms.tools.decrypt")), ("generate", Loc.T("kms.tools.generate")), ("sign", Loc.T("kms.tools.sign")), ("verify", Loc.T("kms.tools.verify"))], _toolOp, v => { _toolOp = v; sync(); }, Loc.T("kms.tools.operation"));

        var input = K.Code("", Loc.T("kms.tools.input"), 120);
        var secondary = K.Code("", Loc.T("kms.tools.signature"), 90);
        var context = new TagEditor();
        var algorithm = new Drop([("", "-")], "", Loc.T("kms.tools.algorithm"), literal: true, minWidth: 220);
        var output = K.Code("", Loc.T("kms.tools.output"), 130, readOnly: true);
        var verdict = new Border();

        var inputField = K.Field(Loc.T("kms.tools.input"), input);
        var secondaryField = K.Field(Loc.T("kms.tools.signature"), secondary, Loc.T("kms.tools.base64"));
        var contextField = K.Field(Loc.T("kms.tools.context"), context, Loc.T("kms.tools.contextHint"));
        var algorithmField = K.Field(Loc.T("kms.tools.algorithm"), algorithm);

        void Sync()
        {
            var key = current();
            inputField.Visibility = _toolOp == "generate" ? Visibility.Collapsed : Visibility.Visible;
            ((TextBlock)((StackPanel)inputField).Children[0]).Text = _toolOp == "decrypt" ? Loc.T("kms.tools.ciphertext") : _toolOp is "sign" or "verify" ? Loc.T("kms.tools.message") : Loc.T("kms.tools.plaintext");
            secondaryField.Visibility = _toolOp == "verify" ? Visibility.Visible : Visibility.Collapsed;
            contextField.Visibility = _toolOp is "encrypt" or "decrypt" ? Visibility.Visible : Visibility.Collapsed;
            algorithmField.Visibility = _toolOp is "sign" or "verify" ? Visibility.Visible : Visibility.Collapsed;
            var algorithms = key.SigningAlgorithms;
            var next = algorithms.Count == 0 ? new Drop([("", "-")], "", Loc.T("kms.tools.algorithm"), literal: true, minWidth: 220) : new Drop(algorithms.Select(a => (a, a)).ToList(), algorithms[0], Loc.T("kms.tools.algorithm"), literal: true, minWidth: 220);
            var field = (StackPanel)algorithmField; field.Children.RemoveAt(field.Children.Count - 1); next.Margin = new Thickness(0, 4, 0, 0); field.Children.Add(next);
            algorithm = next;
            if (_toolOp is "sign" or "verify" && key.Symmetric) Result("warn", Loc.T("kms.tools.needSigning"));
            else if (_toolOp is "encrypt" or "decrypt" or "generate" && !key.Symmetric && key.Usage != "ENCRYPT_DECRYPT") Result("warn", Loc.T("kms.tools.needEncrypt"));
            else verdict.Child = null;
        }
        sync = Sync;
        void Result(string kind, string text) => verdict.Child = K.Notice(kind, text);
        keyDrop.Changed += v => { _toolKey = v; Sync(); };

        var run = Ui.Action(Loc.T("kms.tools.run"), async () =>
        {
            var key = current(); output.Text = ""; verdict.Child = null;
            try
            {
                switch (_toolOp)
                {
                    case "encrypt":
                        output.Text = await Ops.EncryptAsync(key.Id, input.Text, context.Tags); Result("good", Loc.T("kms.tools.encrypted")); break;
                    case "decrypt":
                        var d = await Ops.DecryptAsync(input.Text, context.Tags); output.Text = d.Text; Result("good", Loc.T("kms.tools.decryptedBy", d.KeyId)); break;
                    case "generate":
                        var g = await Ops.GenerateDataKeyAsync(key.Id); output.Text = "Plaintext: " + g.Plaintext + "\nCiphertextBlob: " + g.Ciphertext; Result("good", Loc.T("kms.tools.generated")); break;
                    case "sign":
                        output.Text = await Ops.SignAsync(key.Id, input.Text, algorithm.Value); Result("good", Loc.T("kms.tools.signed")); break;
                    default:
                        var valid = await Ops.VerifyAsync(key.Id, input.Text, secondary.Text, algorithm.Value); Result(valid ? "good" : "bad", Loc.T(valid ? "kms.tools.valid" : "kms.tools.invalid")); break;
                }
            }
            catch (Exception e) when (e is not OperationCanceledException) { Result("bad", Describe(e)); }
        }, "Filled", 0xe037);
        var copy = Ui.Action(Loc.T("kit.copy", Loc.T("kms.tools.output")), () => { Ui.CopyToClipboard(output.Text); Context.Notify(Loc.T("kit.copied", Loc.T("kms.tools.output")), "good"); }, "Outlined", 0xe14d);
        Sync();
        var body = new StackPanel { Children = { K.Field(Loc.T("kms.tools.key"), keyDrop), K.Field(Loc.T("kms.tools.operation"), op), inputField, secondaryField, contextField, algorithmField, K.Buttons(run), verdict, new Border { Height = 8 }, K.Field(Loc.T("kms.tools.output"), output), K.Buttons(copy) } };
        return Frame(Loc.T("kms.nav.tools"), Loc.T("kms.tools.help"), Ui.Card(body, "S1", 20));
    }

    private async Task LoadKnownThenRebuild()
    {
        try
        {
            var list = await LoadKeys();
            if (list.Count == 0) return;
            _known = list;
            if (CurrentSection == "tools") Go("tools");
        }
        catch (Exception e) when (e is not OperationCanceledException) { Say("bad", Describe(e)); }
    }
}
