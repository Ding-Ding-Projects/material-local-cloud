using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.MotionEditor;

[Page("motion-editor", 75, "mo.title", Icon = 0xe14d, Group = "customise")]
public sealed class MotionEditorPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => MotionEditorStrings.All;

    public override FrameworkElement Build()
    {
        MotionStore.Load(Context.Settings);
        var kinds = new StackPanel();
        void Persist() => MotionStore.Save(Context.Settings);
        void Rebuild() => Context.Rebuild?.Invoke();

        var master = Ui.Switch(Loc.T("mo.master"), Motion.Master, v => { Motion.Master = v; Persist(); });
        var speed = new Slider { Minimum = 0.25, Maximum = 4, Value = Motion.Speed, Width = 260, TickFrequency = 0.25 };
        AutomationProperties.SetName(speed, Loc.T("mo.speed"));
        var speedLabel = Ui.Text(Motion.Speed.ToString("0.00", CultureInfo.InvariantCulture) + "x", wrap: false); speedLabel.Tag = "literal";
        speed.ValueChanged += (_, _) => { Motion.Speed = Math.Round(speed.Value, 2); speedLabel.Text = Motion.Speed.ToString("0.00", CultureInfo.InvariantCulture) + "x"; Persist(); };
        var reduced = Ui.Text(Motion.OsReduced ? Loc.T("mo.osReduced") : Loc.T("mo.osFull"), Tokens.Type.Label, "Mut");

        var profiles = new WrapPanel();
        foreach (var p in MotionStore.Profiles)
        {
            var profile = p;
            profiles.Children.Add(Ui.Action(Loc.T("mo.profile." + p.ToLowerInvariant()), () => { MotionStore.ApplyProfile(profile); Persist(); Context.Notify(Loc.T("mo.applied", Loc.T("mo.profile." + profile.ToLowerInvariant())), "info"); Rebuild(); }, "Tonal"));
        }
        var status = FeatureUi.Status();
        var export = Ui.Action(Loc.T("mo.export"), () => { var f = FeatureUi.PickSave("motion.json", "JSON|*.json"); if (f is not null) System.IO.File.WriteAllText(f, MotionStore.Export()); }, "Outlined");
        var import = Ui.Action(Loc.T("mo.import"), () =>
        {
            var f = FeatureUi.PickOpen("JSON|*.json"); if (f is null) return;
            var reason = MotionStore.Import(System.IO.File.ReadAllText(f));
            if (reason is null) { Persist(); status.Text = Loc.T("mo.imported"); Rebuild(); } else status.Text = Loc.T("mo.refused", reason);
        }, "Outlined");
        var resetAll = Ui.Action(Loc.T("mo.resetAll"), () => { MotionStore.ResetAll(); Persist(); Rebuild(); }, "Quiet");

        foreach (var id in Motion.KindIds) kinds.Children.Add(Card(id, Persist));

        var top = Ui.Card(Ui.Column(8, Ui.Heading(Loc.T("mo.global")), master, FeatureUi.Buttons(speed, speedLabel), reduced, Ui.Heading(Loc.T("mo.profiles")), profiles, FeatureUi.Buttons(export, import, resetAll), status));
        top.Margin = new Thickness(0, 0, 0, 16);
        return Ui.PageFrame(Loc.T("mo.title"), Loc.T("mo.help"), new StackPanel { Children = { top, kinds } });
    }

    private FrameworkElement Card(string id, Action persist)
    {
        var kind = Motion.Get(id);
        var preview = new Border { Width = 120, Height = 56, CornerRadius = Tokens.Sm, Margin = new Thickness(8) };
        Ui.Paint(preview, Border.BackgroundProperty, "Accent");
        AutomationProperties.SetName(preview, Loc.T("mo.preview") + ": " + Loc.T("motion." + id));
        var stage = new Border { Child = preview, Width = 200, Height = 80, ClipToBounds = true, CornerRadius = Tokens.Sm, HorizontalAlignment = HorizontalAlignment.Left };
        Ui.Paint(stage, Border.BackgroundProperty, "S2");
        var curve = new Polyline { Stroke = Brushes.Gray, StrokeThickness = 2, Width = 80, Height = 60, Stretch = Stretch.Fill, Margin = new Thickness(12, 0, 0, 0) };
        Ui.Paint(curve, Shape.StrokeProperty, "Accent");
        void DrawCurve()
        {
            var e = Motion.Ease(kind.Easing); curve.Points.Clear();
            for (var i = 0; i <= 24; i++) curve.Points.Add(new Point(i / 24.0 * 80, 60 - Math.Clamp(e.Ease(i / 24.0), -0.2, 1.3) * 52));
        }
        void Play() { DrawCurve(); Motion.Enter(preview, id, 0); }
        void Change(Action apply) { apply(); persist(); Play(); }

        var on = Ui.Switch(Loc.T("set.motionOn"), kind.On, v => Change(() => kind.On = v));
        TextBox Num(string key, double value, Action<double> set, double min, double max)
        {
            var t = Ui.Input(value.ToString("0.##", CultureInfo.InvariantCulture), Loc.T("motion." + id) + " " + Loc.T(key)); t.Width = 108; t.Tag = "literal";
            t.TextChanged += (_, _) => { if (double.TryParse(t.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= min && v <= max) Change(() => set(v)); };
            return t;
        }
        var dur = Num("mo.duration", kind.DurationMs, v => kind.DurationMs = (int)v, 0, 5000);
        var delay = Num("mo.delay", kind.DelayMs, v => kind.DelayMs = (int)v, 0, 2000);
        var stagger = Num("mo.stagger", kind.StaggerMs, v => kind.StaggerMs = (int)v, 0, 500);
        var dist = Num("mo.distance", kind.Distance, v => kind.Distance = v, 0, 200);
        var scale = Num("mo.scale", kind.Scale, v => kind.Scale = v, 0.5, 1.5);
        var ease = Ui.Segments(MotionStore.Easings.Select(e => (e, e)).ToList(), kind.Easing, v => Change(() => kind.Easing = v), Loc.T("motion." + id) + " " + Loc.T("mo.easing"));
        var play = Ui.Action(Loc.T("mo.play"), Play, "Tonal", name: Loc.T("mo.play") + " " + Loc.T("motion." + id));
        var reset = Ui.Action(Loc.T("mo.reset"), () => { MotionStore.ResetKind(id); persist(); Context.Rebuild?.Invoke(); }, "Quiet", name: Loc.T("mo.reset") + " " + Loc.T("motion." + id));

        Grid Labeled(string key, FrameworkElement c) { var g = new StackPanel { Margin = new Thickness(0, 0, 12, 0) }; g.Children.Add(Ui.Muted(Loc.T(key))); g.Children.Add(c); return new Grid { Children = { g } }; }
        var fields = new WrapPanel { Children = { Labeled("mo.duration", dur), Labeled("mo.delay", delay), Labeled("mo.stagger", stagger), Labeled("mo.distance", dist), Labeled("mo.scale", scale) } };
        DrawCurve();
        var card = Ui.Card(Ui.Column(8, Ui.Row(Ui.Heading(Loc.T("motion." + id))), on, fields, ease, Ui.Row(stage, curve), FeatureUi.Buttons(play, reset)));
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }
}
