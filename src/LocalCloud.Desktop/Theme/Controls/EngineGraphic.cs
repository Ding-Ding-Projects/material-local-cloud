using System.Windows;
using System.Windows.Media;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Theme.Controls;

/// <summary>
/// The engine drawn as a cloud with services around it. The state is the engine's real state: waking lights the services one by
/// one, running sends a packet along a line for every call the engine really answered, stopping puts them out. With reduced
/// motion or the engine switch off it is drawn once, still. It subscribes to the frame clock only while it can be seen.
/// </summary>
public sealed class EngineGraphic : FrameworkElement
{
    private const int Nodes = 8;
    private static readonly Geometry Cloud = Geometry.Parse("M7 18a4 4 0 0 1-.5-8 5.5 5.5 0 0 1 10.7 1A3.5 3.5 0 0 1 17 18z");
    private readonly List<(int Node, double Start)> _packets = new();
    private IDisposable? _clock;
    private double _level;          // 0 stopped .. 1 fully running
    private double _lastTime;
    private EngineState _state = EngineState.Stopped;
    private double _stateSince;
    private readonly string[] _names = new string[Nodes];

    public EngineGraphic()
    {
        Height = 190; MinWidth = 220;
        SnapsToDevicePixels = true;
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        IsVisibleChanged += (_, _) => { if (IsVisible) Attach(); else Detach(); };
        for (var i = 0; i < Nodes; i++) _names[i] = "";
    }

    public EngineState State
    {
        get => _state;
        set
        {
            if (_state == value) return;
            _state = value; _stateSince = FrameClock.Now;
            if (Motion.Reduced || !Motion.Get("engine").On) { _level = TargetLevel(); InvalidateVisual(); }
        }
    }

    /// <summary>Service names for the nodes, as the engine reports them. Shown to assistive technology.</summary>
    public void SetServices(IReadOnlyList<string> names)
    {
        for (var i = 0; i < Nodes; i++) _names[i] = i < names.Count ? names[i] : "";
        System.Windows.Automation.AutomationProperties.SetHelpText(this, string.Join(", ", names));
    }

    /// <summary>One call the engine answered. Draws a packet from a node to the cloud.</summary>
    public void Pulse(int seed)
    {
        if (Motion.Reduced || !Motion.Get("engine").On || _state != EngineState.Running || _packets.Count > 14) return;
        _packets.Add((Math.Abs(seed) % Nodes, FrameClock.Now));
    }

    /// <summary>Frames drawn since the graphic was created, for a check that drawing stops while hidden.</summary>
    public long FramesDrawn { get; private set; }
    public bool Ticking => _clock is not null;

    private double TargetLevel() => _state switch { EngineState.Running => 1, EngineState.Starting => 0.55, EngineState.Stopping => 0.2, EngineState.Failed => 0, _ => 0 };

    private void Attach()
    {
        if (_clock is not null || Motion.Reduced || !Motion.Get("engine").On) { _level = TargetLevel(); InvalidateVisual(); return; }
        _lastTime = FrameClock.Now;
        _clock = FrameClock.Subscribe(Tick);
    }

    private void Detach() { _clock?.Dispose(); _clock = null; }

    private void Tick(double now)
    {
        if (!IsVisible) return;
        var dt = Math.Clamp(now - _lastTime, 0, 0.1); _lastTime = now;
        var target = TargetLevel();
        var rate = _state == EngineState.Stopping ? 1.6 : 1.1;
        _level += Math.Sign(target - _level) * Math.Min(Math.Abs(target - _level), rate * dt);
        _packets.RemoveAll(p => now - p.Start > 0.9);
        FramesDrawn++;
        InvalidateVisual();
    }

    private static Color Res(string key) => Application.Current.TryFindResource(key + "Color") is Color c ? c : Colors.Gray;

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w < 40 || h < 40) return;
        var animate = _clock is not null;
        var now = animate ? FrameClock.Now : 0;
        var centre = new Point(w * 0.52, h * 0.5);
        var rx = w * 0.42; var ry = h * 0.4;
        var stage = Res("StageDim");
        var good = Res("StageGood"); var bad = Res("StageBad"); var warn = Res("StageWarn"); var accent = Res("Accent");
        var tone = _state switch { EngineState.Failed => bad, EngineState.Starting => warn, EngineState.Stopping => warn, EngineState.Running => accent, _ => stage };
        var lit = Math.Clamp(_level, 0, 1);

        var litNodes = _state == EngineState.Starting && animate ? 1 + (int)(((now - _stateSince) * 3) % (Nodes + 1)) : (int)Math.Round(lit * Nodes);
        for (var i = 0; i < Nodes; i++)
        {
            var angle = -Math.PI / 2 + i * 2 * Math.PI / Nodes;
            var p = new Point(centre.X + Math.Cos(angle) * rx, centre.Y + Math.Sin(angle) * ry);
            var on = i < litNodes && _state != EngineState.Failed;
            var nodeColor = _state == EngineState.Failed ? bad : on ? (_state == EngineState.Running ? good : warn) : stage;
            // The dashed line flows toward the cloud while running and away from it while stopping.
            var flow = !animate ? 0 : _state == EngineState.Stopping ? now * 14 : -now * 18;
            var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(on ? 150 : 70), nodeColor.R, nodeColor.G, nodeColor.B)), 1.5) { DashStyle = new DashStyle([2, 4], flow) };
            var dir = new Vector(centre.X - p.X, centre.Y - p.Y); var len = dir.Length; dir.Normalize();
            dc.DrawLine(pen, p + dir * 9, centre - dir * 38);
            if (on && _state == EngineState.Running && animate)
            {
                var pulse = 0.5 + 0.5 * Math.Sin(now * 2.2 + i);
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(40 + 50 * pulse), good.R, good.G, good.B)), null, p, 11 + 3 * pulse, 11 + 3 * pulse);
            }
            dc.DrawEllipse(on ? new SolidColorBrush(nodeColor) : null, new Pen(new SolidColorBrush(nodeColor), 2), p, 6, 6);
            _ = len;
        }

        // Packets: one per real call, from its node to the cloud.
        foreach (var (node, start) in _packets)
        {
            var t = Math.Clamp((now - start) / 0.8, 0, 1);
            var angle = -Math.PI / 2 + node * 2 * Math.PI / Nodes;
            var from = new Point(centre.X + Math.Cos(angle) * rx, centre.Y + Math.Sin(angle) * ry);
            var at = new Point(from.X + (centre.X - 24 * Math.Cos(angle) - from.X) * t, from.Y + (centre.Y - 18 * Math.Sin(angle) - from.Y) * t);
            dc.DrawEllipse(new SolidColorBrush(accent), null, at, 4, 4);
            if (t > 0.9) dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(120, accent.R, accent.G, accent.B)), 2), centre, 30 + (t - 0.9) * 120, 22 + (t - 0.9) * 90);
        }

        // The cloud, scaled from its 24 by 24 drawing.
        var scale = Math.Min(w, h) / 24 * 0.34;
        var breathe = _state == EngineState.Starting && animate ? 1 + 0.04 * Math.Sin(now * 5) : 1;
        dc.PushTransform(new TransformGroup { Children = { new ScaleTransform(scale * breathe, scale * breathe), new TranslateTransform(centre.X - 12 * scale * breathe, centre.Y - 12.5 * scale * breathe) } });
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb((byte)(40 + 40 * lit), tone.R, tone.G, tone.B)), new Pen(new SolidColorBrush(tone), 1.4 / (scale * 0.2 + 0.6)) { LineJoin = PenLineJoin.Round }, Cloud);
        dc.Pop();
        var arrow = new Pen(new SolidColorBrush(tone), 2.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        if (_state is EngineState.Running or EngineState.Starting)
        {
            var bob = animate && _state == EngineState.Running ? Math.Sin(now * 3) * 2 : 0;
            dc.DrawLine(arrow, new Point(centre.X, centre.Y + 8 + bob), new Point(centre.X, centre.Y - 6 + bob));
            dc.DrawLine(arrow, new Point(centre.X - 5, centre.Y - 1 + bob), new Point(centre.X, centre.Y - 6 + bob));
            dc.DrawLine(arrow, new Point(centre.X + 5, centre.Y - 1 + bob), new Point(centre.X, centre.Y - 6 + bob));
        }
        else if (_state == EngineState.Failed)
        {
            dc.DrawLine(arrow, new Point(centre.X - 6, centre.Y - 6), new Point(centre.X + 6, centre.Y + 6));
            dc.DrawLine(arrow, new Point(centre.X + 6, centre.Y - 6), new Point(centre.X - 6, centre.Y + 6));
        }
    }
}
