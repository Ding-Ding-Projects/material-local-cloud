using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages.Iam;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Simulator;

/// <summary>Asks the engine how it would decide actions for an identity, and draws the allow and deny trace for each one.</summary>
[Page("simulator", 34, "sim.title", Icon = 0xe8e9)]
public sealed class SimulatorPage : ConsolePage
{
    private List<(string Label, string Arn)> _principals = [];
    private string _principal = "";
    private string _actions = "s3:GetObject\nsqs:SendMessage\ndynamodb:PutItem";
    private string _resources = "*";
    private string _extra = "";
    private string _boundary = "";
    private List<Decision>? _results;

    public override IReadOnlyDictionary<string, Str> Strings => SimulatorStrings.All;
    protected override string DefaultSection => "run";
    protected override string ProductKey => "sim.title";
    protected override IReadOnlyList<NavGroup> Groups() => [new(Loc.T("iam.group.access"), [new("run", Loc.T("sim.title"))])];

    protected override FrameworkElement Section(string key)
    {
        if (_principals.Count == 0 && Client is not null) _ = LoadPrincipals();
        if (_principals.Count == 0) return Frame(Loc.T("sim.title"), Loc.T("sim.help"), K.Notice("info", Client is null ? Loc.T("kit.stopped") : Loc.T("sim.noPrincipals")));
        if (_principals.All(p => p.Arn != _principal)) _principal = _principals[0].Arn;

        var who = new Drop(_principals.Select(p => (p.Arn, p.Label)).ToList(), _principal, Loc.T("sim.principal"), literal: true, minWidth: 320);
        who.Changed += v => _principal = v;
        var actions = K.Code(_actions, Loc.T("sim.actions"), 110); actions.TextChanged += (_, _) => _actions = actions.Text;
        var resources = K.Code(_resources, Loc.T("sim.resources"), 70); resources.TextChanged += (_, _) => _resources = resources.Text;
        var extra = new PolicyEditor(Loc.T("sim.extra"), _extra, PolicyKind.Identity, [(Loc.T("sim.tplDeny"), "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Deny\",\"Action\":\"s3:*\",\"Resource\":\"*\"}]}"), (Loc.T("sim.tplAllow"), "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Action\":\"*\",\"Resource\":\"*\"}]}")], 130);
        extra.Edited += () => _extra = extra.Text;
        var boundary = new PolicyEditor(Loc.T("sim.boundary"), _boundary, PolicyKind.Identity, null, 110);
        boundary.Edited += () => _boundary = boundary.Text;
        var results = new Border { Child = ResultsView() };

        var run = Ui.Action(Loc.T("sim.run"), async () =>
        {
            var actionList = Lines(_actions); var resourceList = Lines(_resources);
            if (actionList.Count == 0) { Say("warn", Loc.T("sim.needAction")); return; }
            if (resourceList.Count == 0) resourceList = ["*"];
            if (_extra.Trim().Length > 0 && extra.Check() > 0) { Say("warn", Loc.T("sim.policyErrors")); return; }
            if (_boundary.Trim().Length > 0 && boundary.Check() > 0) { Say("warn", Loc.T("sim.policyErrors")); return; }
            List<Decision> got = [];
            if (!await Do(async () => got = await new IamOps(Client!).SimulateAsync(_principal, actionList, resourceList, _extra.Trim().Length == 0 ? null : K.Compact(_extra), _boundary.Trim().Length == 0 ? null : K.Compact(_boundary)))) return;
            _results = got; results.Child = ResultsView();
        }, "Filled", 0xe037);

        var form = Ui.Card(new StackPanel
        {
            Children =
            {
                K.Field(Loc.T("sim.principal"), who, Loc.T("sim.principalHint")), K.Field(Loc.T("sim.actions"), actions, Loc.T("sim.actionsHint")), K.Field(Loc.T("sim.resources"), resources, Loc.T("sim.resourcesHint")),
                Ui.Text(Loc.T("sim.whatIf"), Tokens.Type.Body, "Tx", FontWeights.Medium), Ui.Muted(Loc.T("sim.whatIfHint")), new Border { Height = 6 }, extra, new Border { Height = 10 },
                Ui.Text(Loc.T("sim.boundary"), Tokens.Type.Body, "Tx", FontWeights.Medium), Ui.Muted(Loc.T("sim.boundaryHint")), new Border { Height = 6 }, boundary, new Border { Height = 12 }, K.Buttons(run),
            },
        }, "S1", 20);
        return Frame(Loc.T("sim.title"), Loc.T("sim.help"), new StackPanel { Children = { form, new Border { Height = 16 }, results } });
    }

    private static List<string> Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();

    private async Task LoadPrincipals()
    {
        try
        {
            var ops = new IamOps(Client!);
            var all = new List<(string, string)>();
            all.AddRange((await ops.UsersAsync()).Select(u => (Loc.T("sim.kind.user") + "  ·  " + u.Name, u.Arn)));
            all.AddRange((await ops.RolesAsync()).Select(r => (Loc.T("sim.kind.role") + "  ·  " + r.Name, r.Arn)));
            all.AddRange((await ops.GroupsAsync()).Select(g => (Loc.T("sim.kind.group") + "  ·  " + g.Name, g.Arn)));
            if (all.Count == 0) return;
            _principals = all;
            if (CurrentSection == "run") Go("run");
        }
        catch (Exception e) when (e is not OperationCanceledException) { Say("bad", Describe(e)); }
    }

    // ---- the trace ------------------------------------------------------------------------------------------

    private FrameworkElement ResultsView()
    {
        var host = new StackPanel();
        if (_results is null) { host.Children.Add(Ui.Card(Ui.Muted(Loc.T("sim.hint")), "S1", 16)); return host; }
        var allowed = _results.Count(r => r.Result == "allowed");
        host.Children.Add(Ui.Text(Loc.T("sim.summary", allowed, _results.Count - allowed), Tokens.Type.Title, "Tx", FontWeights.Medium));
        host.Children.Add(new Border { Height = 8 });
        foreach (var r in _results) { host.Children.Add(Trace(r)); host.Children.Add(new Border { Height = 8 }); }
        return host;
    }

    /// <summary>One request drawn as a path: request, explicit deny check, allow check, result. Stages after a stop are dimmed.</summary>
    private static FrameworkElement Trace(Decision d)
    {
        var denied = d.Result == "explicitDeny"; var allow = d.Result == "allowed";
        var request = Node(Loc.T("sim.stage.request"), d.Action, d.Resource, "S2", "Tx", false, true);
        var denyNode = Node(Loc.T("sim.stage.deny"), denied ? Loc.T("sim.hit") : Loc.T("sim.noHit"), denied ? string.Join("\n", d.Matched) : "", denied ? "BadC" : "S2", denied ? "Bad" : "Tx", false, true);
        var allowNode = Node(Loc.T("sim.stage.allow"), denied ? Loc.T("sim.skipped") : allow ? Loc.T("sim.hit") : Loc.T("sim.noHit"), allow ? string.Join("\n", d.Matched) : "", allow ? "GoodC" : denied ? "S2" : "WarnC", allow ? "Good" : denied ? "Mut" : "Warn", denied, !denied);
        var (fill, fore, key) = allow ? ("GoodC", "Good", "sim.allowed") : denied ? ("BadC", "Bad", "sim.explicit") : ("WarnC", "Warn", "sim.implicit");
        var result = Node(Loc.T("sim.stage.result"), Loc.T(key), Loc.T(key + "Help"), fill, fore, false, true);
        var row = new Grid();
        for (var i = 0; i < 7; i++) row.ColumnDefinitions.Add(new ColumnDefinition { Width = i % 2 == 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        var parts = new FrameworkElement[] { request, Arrow(), denyNode, Arrow(denied), allowNode, Arrow(denied), result };
        for (var i = 0; i < parts.Length; i++) { Grid.SetColumn(parts[i], i); row.Children.Add(parts[i]); }
        return Ui.Card(row, "S1", 14);
    }

    private static FrameworkElement Arrow(bool dim = false)
    {
        var a = Ui.Icon(0xe5c8, 22, dim ? "Ln" : "Dim"); a.Margin = new Thickness(6, 0, 6, 0); a.VerticalAlignment = VerticalAlignment.Center;
        return a;
    }

    private static FrameworkElement Node(string stage, string headline, string detail, string fill, string fore, bool dim, bool strong)
    {
        var panel = new StackPanel();
        panel.Children.Add(Ui.Text(stage, Tokens.Type.Caption, "Mut", FontWeights.Medium, wrap: false));
        var h = Ui.Text(headline, Tokens.Type.Body, fore, strong ? FontWeights.SemiBold : FontWeights.Normal, mono: stage == Loc.T("sim.stage.request")); if (stage == Loc.T("sim.stage.request")) h.Tag = "literal";
        panel.Children.Add(h);
        if (detail.Length > 0) { var d = Ui.Text(detail, Tokens.Type.Caption, "Dim", mono: true); d.Tag = "literal"; panel.Children.Add(d); }
        var card = Ui.Card(panel, fill, 10, dim ? "Ln" : fore); card.CornerRadius = Tokens.Sm; card.Opacity = dim ? 0.55 : 1;
        return card;
    }
}
