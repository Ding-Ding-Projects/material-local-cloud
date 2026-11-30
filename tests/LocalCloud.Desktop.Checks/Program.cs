using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;

// Plain checks for the desktop rules that have no drawing in them. Exit code 1 when any check fails.
var failures = 0;
void Check(string name, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name); if (!ok) failures++; }

// Two-key confirmation.
{
    var ran = 0;
    SuperConfirmation New() => new(() => { ran++; return Task.CompletedTask; });
    var s = New();
    Check("untouched: idle, slider disabled", s.Phase == SuperPhase.Idle && !s.SliderEnabled);
    s.MoveSlider(1); await s.ReleaseSliderAsync();
    Check("slider ignored without keys, action did not run", ran == 0 && s.Slider == 0);
    s.TurnKeyA();
    Check("one key: slider still disabled", s.Phase == SuperPhase.OneKey && !s.SliderEnabled);
    s.MoveSlider(1); await s.ReleaseSliderAsync();
    Check("one key: full slider does not run the action", ran == 0);
    await s.ForceRunForTestAsync();
    Check("one key: forced run does not run the action", ran == 0);
    s.TurnKeyB();
    Check("both keys, any order: armed and slider enabled", s.Phase == SuperPhase.Armed && s.SliderEnabled);
    s.MoveSlider(0.6); Check("partial slider", s.Phase == SuperPhase.SliderPartial);
    await s.ReleaseSliderAsync();
    Check("releasing early resets the slider and runs nothing", s.Slider == 0 && s.Phase == SuperPhase.Armed && ran == 0);
    s.MoveSlider(1); Check("full slider is ready, not run", s.Phase == SuperPhase.SliderFull && ran == 0);
    await s.ReleaseSliderAsync();
    Check("full slider released: action ran once and succeeded", ran == 1 && s.Phase == SuperPhase.Succeeded);

    var b = New(); b.TurnKeyB(); b.TurnKeyA(); Check("keys in the other order arm too", b.SliderEnabled);
    var c = New(); c.TurnKeyA(); c.TurnKeyB(); c.Cancel(); c.MoveSlider(1); await c.ReleaseSliderAsync();
    Check("cancel: nothing runs afterwards", c.Phase == SuperPhase.Cancelled && ran == 1);
    var e = New(); e.TurnKeyA(); e.TurnKeyB(); e.MoveSlider(1); e.Escape(); await e.ReleaseSliderAsync();
    Check("escape with a full slider cancels and runs nothing", e.Phase == SuperPhase.Cancelled && ran == 1);
    var l = New(); l.TurnKeyA(); l.TurnKeyB(); l.MoveSlider(1); l.LoseContext(); await l.ReleaseSliderAsync();
    Check("losing the window cancels", l.Phase == SuperPhase.Cancelled && ran == 1);
    var f = new SuperConfirmation(() => throw new InvalidOperationException("boom"));
    f.TurnKeyA(); f.TurnKeyB(); f.MoveSlider(1); await f.ReleaseSliderAsync();
    Check("failing action is reported as failed with its error", f.Phase == SuperPhase.Failed && f.Failure?.Message == "boom");
}

// Personal wording rules.
{
    byte[] File(string json) => System.Text.Encoding.UTF8.GetBytes(json);
    Check("valid file accepted", Wording.Validate(File("{\"schemaVersion\":1,\"entries\":{\"bucket\":\"crate\"}}")).Error is null);
    Check("wrong schema refused", Wording.Validate(File("{\"schemaVersion\":2,\"entries\":{\"a\":\"b\"}}")).Error == "schema");
    Check("duplicate key refused", Wording.Validate(File("{\"schemaVersion\":1,\"entries\":{\"a\":\"b\",\"a\":\"c\"}}")).Error is not null);
    Check("case-only keys that disagree are refused", Wording.Validate(File("{\"schemaVersion\":1,\"entries\":{\"a\":\"b\",\"A\":\"c\"}}")).Error == "duplicate");
    Check("case-only keys that agree are accepted", Wording.Validate(File("{\"schemaVersion\":1,\"entries\":{\"abc\":\"zip\",\"ABC\":\"zip\",\"Abc\":\"Zip\"}}")).Error is null);
    Check("invalid UTF-8 refused", Wording.Validate([0xff, 0xfe, 0x7b]).Error == "not-utf8");
    Check("oversized refused", Wording.Validate(new byte[Wording.MaxBytes + 1]).Error == "too-large");
    Check("empty entries refused", Wording.Validate(File("{\"schemaVersion\":1,\"entries\":{}}")).Error == "empty");
    Check("long key refused", Wording.Validate(File("{\"schemaVersion\":1,\"entries\":{\"" + new string('k', 201) + "\":\"v\"}}")).Error == "length");
    Wording.Load(File("{\"schemaVersion\":1,\"entries\":{\"bucket\":\"crate\",\"buckets\":\"crates\",\"open bucket\":\"open crate\"}}"), null);
    Check("whole word, longest first", Wording.Apply("Open bucket and buckets, not bucketing") == "Open crate and crates, not bucketing");
    Check("first letter kept", Wording.Apply("Bucket") == "Crate");
    Check("no replacement inside a replacement", Wording.Apply("bucket") == "crate");
    Wording.Suspended = true; Check("suspended leaves text alone", Wording.Apply("bucket") == "bucket"); Wording.Suspended = false;
    Wording.Clear(null); Check("clear restores original wording", Wording.Apply("bucket") == "bucket");
    var many = new System.Text.StringBuilder("{\"schemaVersion\":1,\"entries\":{");
    for (var n = 0; n < Wording.MaxEntries; n++) many.Append(n == 0 ? "" : ",").Append("\"word").Append(n).Append("\":\"w").Append(n).Append('"');
    many.Append("}}");
    Wording.Load(File(many.ToString()), null);
    var clock = System.Diagnostics.Stopwatch.StartNew();
    var sample = string.Join(" ", Enumerable.Range(0, 400).Select(n => "word" + n + " and more text " + n));
    var replaced = Wording.Apply(sample);
    Check("5000 entries replace quickly and correctly", clock.ElapsedMilliseconds < 500 && replaced.StartsWith("w0 and more text 0 w1 and") && !Wording.HasReplaceablePhrase(replaced));
    Wording.Clear(null);
    Check("symbol key matches at a boundary", Wording.Load(File("{\"schemaVersion\":1,\"entries\":{\"c++\":\"cpp\",\"e-mail\":\"post\"}}"), null).Ok && Wording.Apply("use C++ or e-mail") == "use Cpp or post");
    Wording.Clear(null);
    var refused = Wording.Load(File("not json"), null);
    Check("refused file keeps nothing loaded", !refused.Ok && !Wording.Loaded);
}

// Feature seam.
{
    Check("shortcut Ctrl+Shift+L parses", Shortcut.TryParse("Ctrl+Shift+L", out var sc) && sc.Key == System.Windows.Input.Key.L && sc.Modifiers == (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift));
    Check("shortcut F5 parses", Shortcut.TryParse("F5", out var f5) && f5.Key == System.Windows.Input.Key.F5 && f5.Modifiers == System.Windows.Input.ModifierKeys.None);
    Check("shortcut with no key is refused", !Shortcut.TryParse("Ctrl+", out _));
    Check("shortcut with an unknown key is refused", !Shortcut.TryParse("Ctrl+Banana", out _));
    var types = FeatureHost.Discover();
    var ids = types.Select(t => ((FeatureAttribute)Attribute.GetCustomAttribute(t, typeof(FeatureAttribute))!).Id).ToList();
    Check("feature ids are unique", ids.Distinct(StringComparer.Ordinal).Count() == ids.Count);
    Check("every discovered feature implements IFeature", types.All(t => typeof(IFeature).IsAssignableFrom(t)));
}

Console.WriteLine(failures == 0 ? "all checks passed" : failures + " checks failed");
return failures == 0 ? 0 : 1;
