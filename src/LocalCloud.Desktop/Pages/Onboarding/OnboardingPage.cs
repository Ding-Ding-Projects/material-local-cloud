using System.IO;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Client;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Onboarding;

internal static class OnboardingStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["ob.title"] = new("Set up", "首次設定"),
        ["ob.help"] = new("Five short steps. Your progress is saved, so you can leave and come back.", "五個簡短步驟。進度會自動儲存,可以隨時離開再回來。"),
        ["ob.step"] = new("Step {0} of {1}", "第 {0} 步,共 {1} 步"),
        ["ob.s0"] = new("Welcome", "歡迎"), ["ob.s1"] = new("Data folder", "資料夾"), ["ob.s2"] = new("Port and access", "連接埠與存取"),
        ["ob.s3"] = new("Start the engine", "啟動引擎"), ["ob.s4"] = new("Check the connection", "檢查連線"),
        ["ob.welcome"] = new("Material Local Cloud runs a local, AWS-compatible API on this computer. It never connects to AWS and is not affiliated with Amazon. This short setup picks where data lives, starts the engine and proves it answers a signed call.", "Material Local Cloud 在此電腦上運行本機、相容 AWS 的 API。它不會連接 AWS,也與 Amazon 無關。此設定會選擇資料位置、啟動引擎並以簽署呼叫驗證。"),
        ["ob.folder"] = new("Where should the engine keep its data?", "引擎應把資料存放在哪裡?"),
        ["ob.folderBad"] = new("That folder cannot be created or written to.", "無法建立該資料夾或無法寫入。"),
        ["ob.browse"] = new("Browse", "瀏覽"),
        ["ob.port"] = new("Port (1024 to 65535)", "連接埠(1024 至 65535)"), ["ob.portBad"] = new("Enter a number from 1024 to 65535.", "請輸入 1024 至 65535 的數字。"),
        ["ob.iam"] = new("Permission mode", "權限模式"), ["ob.enforce"] = new("Enforce policies", "強制執行政策"), ["ob.open"] = new("Allow everything", "全部允許"),
        ["ob.iamHelp"] = new("Enforce checks every call against policies, like a real account. Allow everything is easier while exploring.", "強制執行會像真實帳戶一樣檢查每個呼叫。探索時可選全部允許。"),
        ["ob.startHelp"] = new("The engine listens on this computer only.", "引擎只會在此電腦上監聽。"),
        ["ob.start"] = new("Start the engine", "啟動引擎"), ["ob.started"] = new("The engine is running on port {0}.", "引擎已在連接埠 {0} 運行。"),
        ["ob.verify"] = new("Run a signed test call", "執行簽署測試呼叫"), ["ob.verified"] = new("The engine answered as {0}.", "引擎以 {0} 回應。"),
        ["ob.verifyHelp"] = new("This asks the engine who you are with a properly signed request.", "這會以正確簽署的請求詢問引擎你是誰。"),
        ["ob.sample"] = new("Sample data is not available yet because no data service is built.", "尚未有資料服務,因此未能提供範例資料。"),
        ["ob.back"] = new("Back", "上一步"), ["ob.next"] = new("Next", "下一步"), ["ob.skip"] = new("Skip", "略過"), ["ob.finish"] = new("Finish and open Home", "完成並開啟主頁"),
        ["ob.failed"] = new("Failed: {0}", "失敗:{0}"), ["ob.done"] = new("Setup finished.", "設定完成。"),
    };
}

[Page("onboarding", 5, "ob.title", Icon = 0xe6b1, OpenByDefault = true)]
public sealed class OnboardingPage : PageBase
{
    private const int Steps = 5;
    private int _step;
    private string _status = "";
    private bool _statusBad;
    public override IReadOnlyDictionary<string, Str> Strings => OnboardingStrings.All;

    public override FrameworkElement Build()
    {
        var s = Context.Settings;
        _step = Math.Clamp(s.GetInt("onboarding.step", 0), 0, Steps - 1);
        var content = new StackPanel();
        var dots = Ui.Row();
        for (var i = 0; i < Steps; i++)
        {
            var d = new Border { Width = i == _step ? 28 : 10, Height = 10, CornerRadius = Tokens.Pill, Margin = new Thickness(0, 0, 6, 0) };
            Ui.Paint(d, Border.BackgroundProperty, i <= _step ? "Accent" : "S4");
            dots.Children.Add(d);
        }
        content.Children.Add(dots);
        var count = Ui.Muted(Loc.T("ob.step", _step + 1, Steps)); count.Margin = new Thickness(0, 10, 0, 0); content.Children.Add(count);
        var h = Ui.Heading(Loc.T("ob.s" + _step)); h.Margin = new Thickness(0, 4, 0, 12); content.Children.Add(h);

        var nextEnabled = true;
        switch (_step)
        {
            case 0: content.Children.Add(Ui.Text(Loc.T("ob.welcome"))); break;
            case 1:
                {
                    content.Children.Add(Ui.Text(Loc.T("ob.folder")));
                    var box = Ui.Input(Context.Engine.DataFolder, Loc.T("ob.s1")); box.FontFamily = Tokens.Mono; box.Tag = "literal"; box.Margin = new Thickness(0, 8, 0, 4);
                    var err = Ui.Text("", Tokens.Type.Caption, "Bad");
                    box.TextChanged += (_, _) => { var ok = FolderOk(box.Text); err.Text = ok ? "" : Loc.T("ob.folderBad"); if (ok) s.Set("engine.data", box.Text); };
                    content.Children.Add(box); content.Children.Add(err);
                    content.Children.Add(Ui.Action(Loc.T("ob.browse"), () => { var dlg = new Microsoft.Win32.OpenFolderDialog(); if (dlg.ShowDialog() == true) box.Text = dlg.FolderName; }, "Tonal", 0xe1db));
                    nextEnabled = FolderOk(box.Text);
                    break;
                }
            case 2:
                {
                    content.Children.Add(Ui.Text(Loc.T("ob.port")));
                    var port = Ui.Input(Context.Engine.Port.ToString(), Loc.T("ob.port")); port.Width = 120; port.HorizontalAlignment = HorizontalAlignment.Left; port.Tag = "literal"; port.Margin = new Thickness(0, 8, 0, 4);
                    var err = Ui.Text("", Tokens.Type.Caption, "Bad");
                    port.TextChanged += (_, _) => { var ok = int.TryParse(port.Text, out var p) && p is >= 1024 and <= 65535; err.Text = ok ? "" : Loc.T("ob.portBad"); if (ok) s.Set("engine.port", int.Parse(port.Text)); };
                    content.Children.Add(port); content.Children.Add(err);
                    var m = Ui.Text(Loc.T("ob.iam"), Tokens.Type.Label, "Mut"); m.Margin = new Thickness(0, 12, 0, 4); content.Children.Add(m);
                    content.Children.Add(Ui.Segments([("Enforce", Loc.T("ob.enforce")), ("Open", Loc.T("ob.open"))], Context.Engine.IamMode, v => s.Set("engine.iam", v), Loc.T("ob.iam")));
                    content.Children.Add(Ui.Muted(Loc.T("ob.iamHelp")));
                    break;
                }
            case 3:
                {
                    content.Children.Add(Ui.Text(Loc.T("ob.startHelp")));
                    var running = Context.Engine.State == EngineState.Running;
                    var b = Ui.Action(Loc.T("ob.start"), async () => { _status = ""; await Context.Engine.StartAsync(); if (Context.Engine.State == EngineState.Running) { _status = Loc.T("ob.started", Context.Engine.Port); _statusBad = false; } else { _status = Loc.T("ob.failed", Context.Engine.Error ?? ""); _statusBad = true; } Context.Rebuild?.Invoke(); }, "Filled", 0xe037);
                    b.Margin = new Thickness(0, 12, 0, 0); b.IsEnabled = !running; b.HorizontalAlignment = HorizontalAlignment.Left;
                    content.Children.Add(b);
                    if (running && _status.Length == 0) { _status = Loc.T("ob.started", Context.Engine.Connection?.Endpoint.Split(':').Last().TrimEnd('/') ?? ""); _statusBad = false; }
                    nextEnabled = running;
                    break;
                }
            default:
                {
                    content.Children.Add(Ui.Text(Loc.T("ob.verifyHelp")));
                    var b = Ui.Action(Loc.T("ob.verify"), async () =>
                    {
                        try { var who = await Context.Engine.VerifyAsync(); _status = Loc.T("ob.verified", who); _statusBad = false; s.Set("onboarding.verified", true); }
                        catch (Exception e) { _status = Loc.T("ob.failed", e.Message); _statusBad = true; }
                        Context.Rebuild?.Invoke();
                    }, "Filled", 0xe668);
                    b.Margin = new Thickness(0, 12, 0, 8); b.HorizontalAlignment = HorizontalAlignment.Left;
                    content.Children.Add(b);
                    content.Children.Add(Ui.Muted(Loc.T("ob.sample")));
                    nextEnabled = s.GetBool("onboarding.verified", false);
                    break;
                }
        }
        if (_status.Length > 0) { var st = Ui.Text(_status, Tokens.Type.Body, _statusBad ? "Bad" : "Good"); st.Margin = new Thickness(0, 12, 0, 0); st.Tag = "literal"; content.Children.Add(st); System.Windows.Automation.AutomationProperties.SetLiveSetting(st, System.Windows.Automation.AutomationLiveSetting.Polite); }

        var back = Ui.Action(Loc.T("ob.back"), () => { s.Set("onboarding.step", _step - 1); _status = ""; Context.Rebuild?.Invoke(); }, "Quiet");
        back.IsEnabled = _step > 0;
        var last = _step == Steps - 1;
        var next = Ui.Action(last ? Loc.T("ob.finish") : Loc.T("ob.next"), () =>
        {
            if (last) { s.Set("onboarded", true); s.Remove("onboarding.step"); Context.Notify(Loc.T("ob.done"), "good"); Context.Open("home"); return; }
            s.Set("onboarding.step", _step + 1); _status = ""; Context.Rebuild?.Invoke();
        }, "Filled");
        next.IsEnabled = nextEnabled;
        var nav = Ui.Row(back, new Border { Width = 8 }, next); nav.Margin = new Thickness(0, 24, 0, 0);
        content.Children.Add(nav);
        return Ui.PageFrame(Loc.T("ob.title"), Loc.T("ob.help"), Ui.Card(content, "S1", 24));
    }

    private static bool FolderOk(string path)
    {
        try { if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false; Directory.CreateDirectory(path); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }
}
