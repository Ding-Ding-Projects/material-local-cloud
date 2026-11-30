using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Events;

/// <summary>
/// An event pattern editor beside a sample event, with the engine's own answer shown as you type: it matches, it does not, or what is wrong.
/// The check runs on the engine, so the answer is exactly what a rule would do.
/// </summary>
public sealed class PatternLab : StackPanel
{
    public static readonly (string Key, string Pattern)[] Examples =
    [
        ("ev.lab.ex.source", "{\n  \"source\": [\"shop.orders\"]\n}"),
        ("ev.lab.ex.numeric", "{\n  \"detail\": { \"amount\": [{ \"numeric\": [\">\", 40, \"<=\", 100] }] }\n}"),
        ("ev.lab.ex.prefix", "{\n  \"detail\": { \"customer\": { \"name\": [{ \"prefix\": \"A\" }] } }\n}"),
        ("ev.lab.ex.anythingBut", "{\n  \"detail\": { \"state\": [{ \"anything-but\": [\"Open\", \"Cancelled\"] }] }\n}"),
        ("ev.lab.ex.exists", "{\n  \"detail\": { \"tags\": [{ \"exists\": true }], \"refund\": [{ \"exists\": false }] }\n}"),
        ("ev.lab.ex.wildcard", "{\n  \"detail-type\": [{ \"wildcard\": \"Order *\" }]\n}"),
        ("ev.lab.ex.or", "{\n  \"$or\": [\n    { \"source\": [\"shop.orders\"] },\n    { \"detail-type\": [\"Refund\"] }\n  ]\n}"),
    ];

    private readonly Func<EventsOps?> _ops;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly TextBlock _result = Ui.Text("", Tokens.Type.Body, "Mut");
    private int _generation;

    public TextBox Pattern { get; }
    public TextBox Sample { get; }

    /// <summary>The last answer: true matches, false does not, null while unknown or invalid.</summary>
    public bool? Matches { get; private set; }
    public string? Problem { get; private set; }
    public event Action? Changed;

    public PatternLab(Func<EventsOps?> ops, string pattern, string sample, double height = 120)
    {
        _ops = ops;
        Pattern = K.Code(pattern, Loc.T("ev.lab.pattern"), height);
        Sample = K.Code(sample, Loc.T("ev.lab.sample"), height);
        _result.Tag = "literal"; _result.Margin = new Thickness(0, 4, 0, 0);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_result, System.Windows.Automation.AutomationLiveSetting.Polite);
        var examples = new Drop(Examples.Select(e => (e.Key, Loc.T(e.Key))).Prepend(("", Loc.T("ev.lab.examples"))).ToList(), "", Loc.T("ev.lab.examples"), minWidth: 260);
        examples.Changed += key => { if (Examples.FirstOrDefault(e => e.Key == key) is { Key: not null } hit) Pattern.Text = hit.Pattern; examples.Set(""); };
        Children.Add(K.Field(Loc.T("ev.lab.pattern"), new StackPanel { Children = { examples, new Border { Height = 6 }, Pattern }, }, Loc.T("ev.lab.patternHint")));
        Children.Add(K.Field(Loc.T("ev.lab.sample"), Sample, Loc.T("ev.lab.sampleHint")));
        Children.Add(_result);
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await TestAsync(); };
        Pattern.TextChanged += (_, _) => Restart();
        Sample.TextChanged += (_, _) => Restart();
        Loaded += (_, _) => Restart();
        Unloaded += (_, _) => _debounce.Stop();
    }

    private void Restart() { Matches = null; _debounce.Stop(); _debounce.Start(); }

    public async Task TestAsync()
    {
        var generation = ++_generation;
        var ops = _ops();
        if (ops is null) { Show("warn", Loc.T("kit.stopped")); return; }
        if (Pattern.Text.Trim().Length == 0) { Show("mut", Loc.T("ev.lab.empty")); return; }
        try
        {
            var result = await ops.TestAsync(Compact(Pattern.Text), Compact(Sample.Text));
            if (generation != _generation) return;
            Matches = result; Problem = null;
            Show(result ? "good" : "mut", Loc.T(result ? "ev.lab.match" : "ev.lab.nomatch"), false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            if (generation != _generation) return;
            Matches = null; Problem = ConsolePage.Describe(e);
            Show("bad", Problem);
        }
        Changed?.Invoke();
    }

    private static string Compact(string json) => K.Compact(json);

    private void Show(string kind, string text, bool literal = true)
    {
        _result.Text = text; _result.Tag = literal ? "literal" : null;
        Ui.Paint(_result, TextBlock.ForegroundProperty, kind switch { "good" => "Good", "bad" => "Bad", "warn" => "Warn", _ => "Mut" });
        Changed?.Invoke();
    }
}
