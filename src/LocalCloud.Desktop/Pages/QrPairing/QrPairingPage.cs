using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.QrPairing;

[Page("qr-pairing", 340, "qr.page", Icon = 0xe3b4, Group = "system")]
public sealed class QrPairingPage : PageBase
{
    private byte[]? _secret;
    private bool _reveal;
    public override IReadOnlyDictionary<string, Str> Strings => QrPairingStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var issuer = Ui.Input("Material Local Cloud", Loc.T("qr.issuer")); var account = Ui.Input("local", Loc.T("qr.account")); issuer.Tag = account.Tag = "literal";
        var pairing = new StackPanel();
        var message = Ui.Text("", Tokens.Type.Body, "Tx"); AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);

        void Show()
        {
            pairing.Children.Clear();
            if (_secret is null) { pairing.Children.Add(Ui.Muted(Loc.T("qr.none"))); return; }
            var label = issuer.Text + " · " + account.Text;
            var uri = Totp.Uri(issuer.Text, account.Text, _secret);
            var qr = new QrView(uri, 200); AutomationProperties.SetName(qr, Loc.T("qr.alt", label));
            pairing.Children.Add(qr);
            pairing.Children.Add(Ui.Muted(Loc.T("qr.scanQuiet")));
            pairing.Children.Add(Ui.Muted(Loc.T("qr.params", Totp.DefaultAlgorithm, Totp.DefaultDigits, Totp.DefaultPeriod)));
            var secretText = Ui.Text(_reveal ? Base32.Group(Base32.Encode(_secret)) : "•••• •••• •••• ••••", Tokens.Type.Title, "Tx", mono: true); secretText.Tag = "literal";
            AutomationProperties.SetName(secretText, Loc.T("qr.secret"));
            pairing.Children.Add(Ui.Muted(Loc.T("qr.secret"))); pairing.Children.Add(secretText);
            pairing.Children.Add(Ui.Row(Ui.Action(_reveal ? Loc.T("qr.hide") : Loc.T("qr.reveal"), () => { _reveal = !_reveal; Show(); }, "Tonal", 0xe8f4), new Border { Width = 8 },
                Ui.Action(Loc.T("qr.copySecret"), () => { Ui.CopyToClipboard(Base32.Encode(_secret)); message.Text = Loc.T("qr.copied"); }, "Tonal", 0xe14d)));
            var code = Ui.Input("", Loc.T("qr.confirm")); code.MaxLength = 8; code.Width = 160; code.HorizontalAlignment = HorizontalAlignment.Left; code.Tag = "literal"; code.FontFamily = Tokens.Mono;
            pairing.Children.Add(Ui.Muted(Loc.T("qr.confirm"))); pairing.Children.Add(code);
            pairing.Children.Add(Ui.Row(Ui.Action(Loc.T("qr.confirmBtn"), () =>
            {
                if (Totp.Verify(_secret, code.Text, DateTimeOffset.UtcNow) < 0) { message.Text = Loc.T("qr.wrong"); Ui.Paint(message, TextBlock.ForegroundProperty, "Bad"); return; }
                var acc = new OtpAccount { Issuer = issuer.Text.Trim(), Name = account.Text.Trim(), SecretBase32 = Base32.Encode(_secret) };
                var err = AuthenticatorFeature.Vault.Add(acc);
                if (err is not null) { message.Text = err; Ui.Paint(message, TextBlock.ForegroundProperty, "Bad"); return; }
                message.Text = Loc.T("qr.saved", acc.Label); Ui.Paint(message, TextBlock.ForegroundProperty, "Good");
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(_secret); _secret = null; _reveal = false; Show();
                AuthenticatorFeature.Raise();
            }, "Filled", 0xe877), new Border { Width = 8 }, Ui.Action(Loc.T("qr.open"), () => Context.Open("authenticator"), "Quiet")));
        }

        var make = Ui.Action(Loc.T("qr.generate"), () => { _secret = Totp.NewSecret(); _reveal = false; message.Text = Loc.T("qr.generated"); Ui.Paint(message, TextBlock.ForegroundProperty, "Tx"); Show(); }, "Filled", 0xe3b4);
        Show();
        var body = Ui.Column(0, SettingKit.Section(Loc.T("qr.page"), Ui.Muted(Loc.T("qr.issuer")), issuer, Ui.Muted(Loc.T("qr.account")), account, Ui.Row(make), message, pairing));
        return Ui.PageFrame(Loc.T("qr.page"), Loc.T("qr.help"), body);
    }
}
