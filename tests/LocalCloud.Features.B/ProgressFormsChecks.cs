using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features.Checks;

public static class ProgressFormsChecks
{
    public static void Run(Checker c)
    {
        // Presets and reset share one source.
        var s = new Settings(Path.Combine(c.Scratch, "pf"));
        foreach (var editor in new[] { BlankEditorsFeature.Schedules, BlankEditorsFeature.Quiet })
        {
            c.Check($"presets: {editor.Id} defaults preset is built from the editor's defaults", editor.DefaultsPreset.Values.Count == editor.Defaults.Count && editor.DefaultsPreset.Values.All(v => Equals(editor.Defaults[v.Key], v.Value)));
            c.Check($"presets: {editor.Id} every preset states what it sets", editor.Presets().All(p => p.Lines.Count > 0 && p.Values.Count > 0));
        }
        PresetEngine.Apply(s, BlankEditorsFeature.Quiet, BlankEditorsFeature.Quiet.Presets()[0]);
        c.Check("presets: applying a preset sets its values", s.GetBool("notif.quiet.on", false) && s.GetString("notif.quiet.start", "") == "22:00");
        c.Check("presets: it can be undone and the key is back to unset", PresetEngine.CanUndo(BlankEditorsFeature.Quiet) && PresetEngine.UndoLast(s, BlankEditorsFeature.Quiet) && s.GetBool("notif.quiet.on", true) && s.GetString("notif.quiet.start", "x") == "x");
        PresetEngine.Apply(s, BlankEditorsFeature.Quiet, BlankEditorsFeature.Quiet.Presets()[1]);
        PresetEngine.Reset(s, BlankEditorsFeature.Quiet);
        c.Check("presets: reset to defaults equals the defaults preset exactly", s.GetBool("notif.quiet.on", true) == false && s.GetString("notif.quiet.start", "") == "22:00" && s.GetString("notif.quiet.end", "") == "07:00");
        PresetEngine.Apply(s, BlankEditorsFeature.Schedules, BlankEditorsFeature.Schedules.Presets()[0]);
        var rules = ScheduleFeature.Load(s);
        c.Check("presets: a schedule preset creates exactly the rule it describes and the rule is valid", rules.Count == 1 && rules[0].Setting == ScheduleSettings.Theme && ScheduleEvaluator.Validate(rules[0]) is null);
        PresetEngine.UndoLast(s, BlankEditorsFeature.Schedules);
        c.Check("presets: undoing a schedule preset leaves no rules", ScheduleFeature.Load(s).Count == 0);

        // Guided forms: one validator for the direct form and the wizard.
        var saved = new List<IReadOnlyDictionary<string, string>>();
        var spec = Pages.GuidedForms.GuidedFormsPage.Spec(s, () => { });
        var good = spec.Fields.ToDictionary(f => f.Key, f => f.Suggested);
        c.Check("forms: every suggested default is already valid", GuidedFormView.Check(spec, good).Count == 0);
        c.Check("forms: a bad value is caught with its field and error key", GuidedFormView.Check(spec, new Dictionary<string, string>(good) { ["minutes"] = "99999" }).TryGetValue("minutes", out var e) && e == "form.err.range");
        c.Check("forms: empty, non-number and missing folder are caught", FieldRules.Name()("  ") == "form.err.required" && FieldRules.Range(1, 5)("x") == "form.err.number" && FieldRules.ExistingFolder()(Path.Combine(c.Scratch, "nope")) == "form.err.missing" && FieldRules.ExistingFolder()("relative") == "form.err.path" && FieldRules.ExistingFolder()(c.Scratch) is null);
        c.Check("forms: submit refuses invalid values without running the action", GuidedFormView.Submit(spec, new Dictionary<string, string>(good) { ["name"] = "" }) == "invalid" && s.GetList("guided.folders").Count == 0);
        c.Check("forms: the wizard route submits through the same validators and action", GuidedFormView.Submit(spec, new Dictionary<string, string>(good) { ["folder"] = c.Scratch }) is null && s.GetList("guided.folders").Count == 1);
        c.Check("forms: a second save of the same name is refused with a reason", GuidedFormView.Submit(spec, new Dictionary<string, string>(good) { ["folder"] = c.Scratch }) == "gf.duplicate");

        // Operations.
        var folder = Path.Combine(c.Scratch, "ops"); Directory.CreateDirectory(folder);
        for (var i = 0; i < 6; i++) File.WriteAllText(Path.Combine(folder, $"f{i}.txt"), "file " + i);
        OperationTracker.Configure(folder);
        var op = OperationTracker.Begin("t1", "Test verify", resumable: true)!;
        c.Check("operations: a second start with the same key is refused while it runs", OperationTracker.Begin("t1", "again") is null && OperationTracker.IsRunning("t1"));
        OperationTracker.RunAsync(op, (o, ct) => ProfileVerify.Run(o, ct, folder, false)).GetAwaiter().GetResult();
        c.Check("operations: real progress reaches the end, every file is reported", op.Status == OperationStatus.Done && op.Progress == 1 && op.Lines.Count(l => l.Contains("f")) >= 6);
        c.Check("operations: after it ends the same key can start again and nothing is left to resume", !OperationTracker.IsRunning("t1") && !OperationTracker.Interrupted().Any(i => i.Key == "t1"));

        var cancelled = OperationTracker.Begin("t2", "Cancel me", resumable: true)!;
        cancelled.Cancel.Cancel();
        OperationTracker.RunAsync(cancelled, (o, ct) => ProfileVerify.Run(o, ct, folder, false)).GetAwaiter().GetResult();
        c.Check("operations: cancel stops it as cancelled", cancelled.Status == OperationStatus.Cancelled);
        c.Check("operations: a cancelled resumable operation is offered for resume with its checkpoint", OperationTracker.Interrupted().Any(i => i.Key == "t2"));
        var fromHalf = OperationTracker.Begin("t3", "Resume", resumable: true)!;
        OperationTracker.RunAsync(fromHalf, (o, ct) => ProfileVerify.Run(o, ct, folder, false, start: 4)).GetAwaiter().GetResult();
        c.Check("operations: resuming continues from the checkpoint instead of starting over", fromHalf.Lines.Count(l => l.EndsWith(".txt")) == 2);

        var failing = OperationTracker.Begin("t4", "Break", resumable: true)!;
        OperationTracker.RunAsync(failing, (o, ct) => ProfileVerify.Run(o, ct, folder, false, 0, failAt: true)).GetAwaiter().GetResult();
        c.Check("operations: a failure is reported with its error beside the operation", failing.Status == OperationStatus.Failed && failing.Error!.Contains("on purpose"));
        var hand = RecoveryHandOff.Build("Material Local Cloud", failing);
        c.Check("operations: the hand-off names the situation and forbids work-losing remedies", hand.Contains("Break") && hand.Contains("on purpose") && RecoveryHandOff.Forbidden.All(hand.Contains) && hand.Contains("force-pushing"));
        for (var i = 0; i < 700; i++) failing.Log("line " + i);
        c.Check("operations: output is bounded", failing.Lines.Count == Operation.MaxLines);
    }
}
