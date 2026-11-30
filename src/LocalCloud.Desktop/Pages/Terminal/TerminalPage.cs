using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Terminal;

internal static class TerminalStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["term.title"] = new("Terminal and SDK setup", "終端機與 SDK 設定"),
        ["term.help"] = new("Settings that point the command line and SDKs at the local engine. Credentials are for local use only.", "讓命令列和 SDK 連到本機引擎的設定。憑證只供本機使用。"),
        ["term.stopped"] = new("Start the engine to see its connection settings.", "請先啟動引擎以查看連線設定。"),
        ["term.copy"] = new("Copy", "複製"), ["term.copyAll"] = new("Copy all as PowerShell", "全部複製(PowerShell)"),
        ["term.reveal"] = new("Reveal", "顯示"), ["term.hide"] = new("Hide", "隱藏"), ["term.copied"] = new("Copied {0}.", "已複製 {0}。"),
        ["term.note"] = new("The command line tool prints the same settings with: mlc env", "命令列工具可用 mlc env 印出相同設定。"),
    };
}

[Page("terminal", 40, "term.title", Icon = 0xeb8e, Group = "build")]
public sealed class TerminalPage : PageBase
{
    private readonly HashSet<string> _revealed = new();
    public override IReadOnlyDictionary<string, Str> Strings => TerminalStrings.All;

    public override FrameworkElement Build()
    {
        var c = Context.Engine.Connection;
        var body = new StackPanel();
        if (c is null) body.Children.Add(Ui.Muted(Loc.T("term.stopped")));
        else
        {
            var items = new (string Name, string Value, bool Secret)[]
            {
                ("AWS_ENDPOINT_URL", c.Endpoint, false), ("AWS_DEFAULT_REGION", c.Region, false), ("AWS_ACCESS_KEY_ID", c.AccessKeyId, false), ("AWS_SECRET_ACCESS_KEY", c.SecretAccessKey, true),
            };
            foreach (var (name, value, secret) in items)
            {
                var shown = !secret || _revealed.Contains(name);
                var n = Ui.Text(name, Tokens.Type.Label, "Mut", mono: true, wrap: false); n.Tag = "literal";
                var v = Ui.Text(shown ? value : new string('•', 24), Tokens.Type.Body, "Tx", mono: true, wrap: false); v.Tag = "literal";
                var row = new Grid { Margin = new Thickness(0, 0, 0, 10) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(n); Grid.SetColumn(v, 1); row.Children.Add(v);
                var actions = Ui.Row();
                var nm = name; var val = value;
                if (secret) actions.Children.Add(Ui.Action(shown ? Loc.T("term.hide") : Loc.T("term.reveal"), () => { if (!_revealed.Remove(nm)) _revealed.Add(nm); Context.Rebuild?.Invoke(); }, "Quiet"));
                actions.Children.Add(Ui.Action(Loc.T("term.copy"), () => { Ui.CopyToClipboard(val); Context.Notify(Loc.T("term.copied", nm), "good"); }, "Quiet", name: Loc.T("term.copy") + " " + name));
                Grid.SetColumn(actions, 2); row.Children.Add(actions);
                body.Children.Add(row);
            }
            var all = string.Join(Environment.NewLine, items.Select(i => "$env:" + i.Name + " = '" + i.Value + "'"));
            body.Children.Add(Ui.Action(Loc.T("term.copyAll"), () => { Ui.CopyToClipboard(all); Context.Notify(Loc.T("term.copied", "env"), "good"); }, "Tonal", 0xe14d));
            var note = Ui.Muted(Loc.T("term.note")); note.Margin = new Thickness(0, 12, 0, 0); body.Children.Add(note);
        }
        return Ui.PageFrame(Loc.T("term.title"), Loc.T("term.help"), Ui.Card(body));
    }
}
