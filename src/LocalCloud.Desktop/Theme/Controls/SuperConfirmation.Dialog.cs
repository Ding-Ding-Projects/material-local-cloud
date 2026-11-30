using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Services;

/// <summary>What the two-key dialog asks about: a title, a warning, the facts that identify the target and the action to run.</summary>
public sealed record SuperRequest(string Title, string Warning, IReadOnlyList<(string Label, string Value)> Facts, Func<Task> Action);

/// <summary>
/// The drawn two-key confirmation. It only shows and drives the <see cref="SuperConfirmation"/> state machine; it holds no rule of its own,
/// so it can never run the action by itself.
/// </summary>
public sealed partial class SuperConfirmation
{
    /// <summary>Shows the dialog. The result is true only when the action ran and succeeded.</summary>
    public static Task<bool> ShowAsync(PageContext context, SuperRequest request)
    {
        var tcs = new TaskCompletionSource<bool>();
        var view = new SuperView(context, request);
        var prior = Keyboard.FocusedElement;
        context.ShowDialog(view.Card, () =>
        {
            view.Cancel();
            tcs.TrySetResult(view.Succeeded);
            if (prior is UIElement e) e.Dispatcher.BeginInvoke(() => e.Focus());
        }, () => view.CanClose);
        view.Closer = context.HideDialog;
        view.Watch();
        return tcs.Task;
    }

    internal sealed class SuperView
    {
        public static SuperView? Current { get; private set; }
        internal void ProbeKeyA() { _state.TurnKeyA(); Draw(); }
        internal void ProbeKeyB() { _state.TurnKeyB(); Draw(); }
        internal void ProbeSlide(double v) { _state.MoveSlider(v); Draw(); }
        internal Task ProbeRelease() => ReleaseAsync();
        internal SuperPhase ProbePhase => _state.Phase;
        internal void ProbeClose() => Closer?.Invoke();
        private readonly PageContext _ctx;
        private readonly SuperRequest _req;
        private SuperConfirmation _state;
        private readonly Border _card = new();
        private readonly Grid _stage = new() { Height = 290 };
        private readonly Border _sliderHost = new() { Height = 56 };
        private readonly StackPanel _footer = new() { Orientation = Orientation.Horizontal };
        private readonly TextBlock _count = Ui.Text("", Tokens.Type.Label, "Mut", wrap: false);
        private Window? _window;
        private Border? _track, _fill, _thumb;
        private TextBlock? _hint;
        private bool _dragging;
        private double _angleA, _angleB;
        public Action? Closer { get; set; }
        public FrameworkElement Card => _card;
        public bool CanClose => _state.Phase != SuperPhase.Running;
        public bool Succeeded => _state.Phase == SuperPhase.Succeeded;

        public SuperView(PageContext ctx, SuperRequest req)
        {
            _ctx = ctx; _req = req;
            _state = new SuperConfirmation(req.Action);
            Current = this;
            _card.Width = 880; _card.CornerRadius = Tokens.Lg; _card.BorderThickness = new Thickness(2); _card.ClipToBounds = true;
            Ui.Paint(_card, Border.BackgroundProperty, "S1"); Ui.Paint(_card, Border.BorderBrushProperty, "Bad");
            AutomationProperties.SetName(_card, req.Title);
            var rows = new StackPanel();
            rows.Children.Add(Header());
            var facts = Ui.Paint(new Border { Child = KeyValueSummary.Create(req.Facts.Select(f => (f.Label, f.Value, true))), Padding = new Thickness(20, 10, 20, 12), BorderThickness = new Thickness(0, 1, 0, 1) }, Border.BorderBrushProperty, "Ln");
            rows.Children.Add(facts);
            var stageHost = Ui.Paint(new Border { Child = _stage }, Border.BackgroundProperty, "Gb");
            rows.Children.Add(stageHost);
            _sliderHost.Margin = new Thickness(20, 16, 20, 8);
            rows.Children.Add(_sliderHost);
            var foot = new Grid { Margin = new Thickness(20, 4, 20, 16) };
            foot.ColumnDefinitions.Add(new ColumnDefinition()); foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            foot.Children.Add(_count);
            Grid.SetColumn(_footer, 1); foot.Children.Add(_footer);
            rows.Children.Add(foot);
            _card.Child = rows;
            Draw();
        }

        public void Cancel() { _state.LoseContext(); StopWatching(); if (Current == this) Current = null; }

        /// <summary>Leaving the window cancels, as does leaving the tab (the shell closes the dialog then).</summary>
        public void Watch()
        {
            _window = Window.GetWindow(_card) ?? Application.Current.MainWindow;
            if (_window is not null) _window.Deactivated += OnDeactivated;
        }

        private void StopWatching() { if (_window is not null) _window.Deactivated -= OnDeactivated; _window = null; }

        private void OnDeactivated(object? sender, EventArgs e)
        {
            if (_state.Phase is SuperPhase.Running or SuperPhase.Succeeded or SuperPhase.Failed) return;
            Closer?.Invoke();
        }

        private FrameworkElement Header()
        {
            var grid = new Grid { Margin = new Thickness(20, 16, 20, 14) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = Ui.Icon(0x26A0, 30, "Bad"); icon.Margin = new Thickness(0, 0, 14, 0); icon.VerticalAlignment = VerticalAlignment.Top;
            grid.Children.Add(icon);
            var titles = new StackPanel { Children = { Ui.Text(_req.Title, Tokens.Type.Title, "Tx", FontWeights.Bold), Ui.Text(_req.Warning, Tokens.Type.Body, "Dim") } };
            Grid.SetColumn(titles, 1); grid.Children.Add(titles);
            var esc = Ui.Row(Ui.Text(Loc.T("super.emergency"), Tokens.Type.Body, "Bad", FontWeights.Medium, wrap: false), Ui.Paint(new Border { CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(5, 0, 5, 0), Child = Ui.Text("Esc", Tokens.Type.Caption, "Bad", mono: true, wrap: false) }, Border.BorderBrushProperty, "Bad"));
            var exit = new Button { Content = esc, Style = (Style)Application.Current.FindResource("Danger"), VerticalAlignment = VerticalAlignment.Top };
            AutomationProperties.SetName(exit, Loc.T("super.emergency"));
            exit.Click += (_, _) => Closer?.Invoke();
            Grid.SetColumn(exit, 2); grid.Children.Add(exit);
            return grid;
        }

        // ---- drawing ---------------------------------------------------------------------------------------

        private void Draw()
        {
            DrawStage(); DrawSlider(); DrawFooter();
        }

        private void DrawStage()
        {
            _stage.Children.Clear(); _stage.ColumnDefinitions.Clear();
            for (var i = 0; i < 3; i++) _stage.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 1 ? new GridLength(1, GridUnitType.Star) : new GridLength(210) });
            var a = KeyCard(true); Grid.SetColumn(a, 0); _stage.Children.Add(a);
            var vault = Vault(); Grid.SetColumn(vault, 1); _stage.Children.Add(vault);
            var b = KeyCard(false); Grid.SetColumn(b, 2); _stage.Children.Add(b);
        }

        private FrameworkElement KeyCard(bool isA)
        {
            var turned = isA ? _state.KeyA : _state.KeyB;
            var locked = _state.Phase is SuperPhase.Running or SuperPhase.Succeeded or SuperPhase.Failed or SuperPhase.Cancelled;
            var name = Loc.T(isA ? "super.keyA" : "super.keyB");
            var canvas = new Canvas { Width = 110, Height = 110 };
            var ring = new Ellipse { Width = 96, Height = 96, StrokeThickness = 3 };
            Ui.Paint(ring, Shape.StrokeProperty, "Ln2"); Ui.Paint(ring, Shape.FillProperty, "Gb");
            Canvas.SetLeft(ring, 7); Canvas.SetTop(ring, 7); canvas.Children.Add(ring);
            var slot = new Rectangle { Width = 10, Height = 46, RadiusX = 5, RadiusY = 5 };
            Ui.Paint(slot, Shape.FillProperty, "S0"); slot.Opacity = 0.9;
            Canvas.SetLeft(slot, 50); Canvas.SetTop(slot, 32); canvas.Children.Add(slot);
            // The key: a head, a shaft and two teeth, drawn pointing down and turned a quarter to lie flat.
            var key = new Canvas { Width = 40, Height = 100, Opacity = 1 };
            var colour = isA ? "Warn" : "Info";
            var head = new Ellipse { Width = 28, Height = 28, StrokeThickness = 5 }; Ui.Paint(head, Shape.StrokeProperty, colour); head.Fill = Brushes.Transparent;
            Canvas.SetLeft(head, 6); Canvas.SetTop(head, 0); key.Children.Add(head);
            var shaft = new Rectangle { Width = 6, Height = 60, RadiusX = 3, RadiusY = 3 }; Ui.Paint(shaft, Shape.FillProperty, colour);
            Canvas.SetLeft(shaft, 17); Canvas.SetTop(shaft, 28); key.Children.Add(shaft);
            foreach (var y in new[] { 70.0, 82.0 }) { var tooth = new Rectangle { Width = 12, Height = 5, RadiusX = 2, RadiusY = 2 }; Ui.Paint(tooth, Shape.FillProperty, colour); Canvas.SetLeft(tooth, 23); Canvas.SetTop(tooth, y); key.Children.Add(tooth); }
            var rotate = new RotateTransform(0, 20, 22);
            key.RenderTransform = rotate;
            Canvas.SetLeft(key, 35); Canvas.SetTop(key, 30); canvas.Children.Add(key);
            var target = turned ? -90.0 : 0.0;
            ref var last = ref (isA ? ref _angleA : ref _angleB);
            if (Motion.Reduced || Math.Abs(last - target) < 0.1) rotate.Angle = target;
            else rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(last, target, Motion.Time(Motion.Get("dialog"))) { EasingFunction = Motion.Ease("spring") });
            last = target;

            var dot = new Ellipse { Width = 9, Height = 9 }; Ui.Paint(dot, Shape.FillProperty, turned ? "Good" : "Ln2");
            Canvas.SetLeft(dot, 50); Canvas.SetTop(dot, -2); canvas.Children.Add(dot);

            var label = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
            var l1 = Ui.Text(name, Tokens.Type.Body, "GbTx", FontWeights.Bold, wrap: false); l1.HorizontalAlignment = HorizontalAlignment.Center;
            var l2 = Ui.Text(Loc.T(turned ? "super.turned" : "super.turn"), Tokens.Type.Label, "GbDim", wrap: false); l2.HorizontalAlignment = HorizontalAlignment.Center;
            label.Children.Add(l1); label.Children.Add(l2);
            var inner = new StackPanel { Children = { canvas, label }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var frame = new Border { Width = 150, Height = 210, CornerRadius = Tokens.Md, BorderThickness = new Thickness(2), Child = inner };
            Ui.Paint(frame, Border.BackgroundProperty, "GbHover"); Ui.Paint(frame, Border.BorderBrushProperty, turned ? "Good" : "Ln2");
            var button = new Button { Content = frame, Style = (Style)Application.Current.FindResource("Quiet"), Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsEnabled = !locked, Opacity = 1 };
            AutomationProperties.SetName(button, name + ", " + Loc.T(turned ? "super.turned" : "super.turn"));
            button.Click += (_, _) => { if (turned) return; if (isA) _state.TurnKeyA(); else _state.TurnKeyB(); Draw(); };
            return button;
        }

        private FrameworkElement Vault()
        {
            var root = new Grid { Width = 250, Height = 250, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var tone = _state.Phase == SuperPhase.Succeeded ? "Good" : _state.Phase == SuperPhase.Failed ? "Bad" : "Ln2";
            var outer = new Ellipse { Width = 244, Height = 244, StrokeThickness = 12 }; Ui.Paint(outer, Shape.StrokeProperty, tone); Ui.Paint(outer, Shape.FillProperty, "GbHover");
            root.Children.Add(outer);
            var mid = new Ellipse { Width = 168, Height = 168, StrokeThickness = 4 }; Ui.Paint(mid, Shape.StrokeProperty, "Ln2"); root.Children.Add(mid);
            var wheel = new Canvas { Width = 250, Height = 250, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(_state.Slider * 180 + (_state.Phase == SuperPhase.Succeeded ? 180 : 0)) };
            for (var i = 0; i < 6; i++)
            {
                var spoke = new Rectangle { Width = 8, Height = 70, RadiusX = 4, RadiusY = 4, RenderTransformOrigin = new Point(0.5, 0), RenderTransform = new RotateTransform(i * 60) };
                Ui.Paint(spoke, Shape.FillProperty, "Ln2");
                Canvas.SetLeft(spoke, 121); Canvas.SetTop(spoke, 125);
                wheel.Children.Add(spoke);
                var knob = new Ellipse { Width = 20, Height = 20, RenderTransformOrigin = new Point(0.5, 0.5) };
                Ui.Paint(knob, Shape.FillProperty, "Ln2");
                var angle = (i * 60 + 180) * Math.PI / 180;
                Canvas.SetLeft(knob, 125 + Math.Sin(-angle) * 76 - 10); Canvas.SetTop(knob, 125 + Math.Cos(angle) * 76 - 10);
                wheel.Children.Add(knob);
            }
            root.Children.Add(wheel);
            var hub = new Ellipse { Width = 58, Height = 58, StrokeThickness = 3 }; Ui.Paint(hub, Shape.FillProperty, "GbHover"); Ui.Paint(hub, Shape.StrokeProperty, tone);
            root.Children.Add(hub);
            foreach (var (x, y) in new[] { (0.0, -134.0), (0.0, 134.0), (-134.0, 0.0), (134.0, 0.0) })
            {
                var bolt = new Border { Width = x == 0 ? 28 : 36, Height = x == 0 ? 36 : 28, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransform = new TranslateTransform(x, y) };
                Ui.Paint(bolt, Border.BackgroundProperty, "GbHover"); Ui.Paint(bolt, Border.BorderBrushProperty, "Ln2");
                root.Children.Add(bolt);
            }
            if (_state.Phase == SuperPhase.Succeeded && !Motion.Reduced)
            {
                var burst = new Ellipse { Width = 244, Height = 244, StrokeThickness = 4, IsHitTestVisible = false, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1) };
                Ui.Paint(burst, Shape.StrokeProperty, "Good");
                root.Children.Add(burst);
                var d = new Duration(TimeSpan.FromMilliseconds(900));
                ((ScaleTransform)burst.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 1.5, d));
                ((ScaleTransform)burst.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 1.5, d));
                burst.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0, d));
            }
            return root;
        }

        private void DrawSlider()
        {
            var phase = _state.Phase;
            if (phase is SuperPhase.Running or SuperPhase.Succeeded or SuperPhase.Failed)
            {
                var kind = phase == SuperPhase.Running ? "Info" : phase == SuperPhase.Succeeded ? "Good" : "Bad";
                var text = phase == SuperPhase.Running ? Loc.T("super.running") : phase == SuperPhase.Succeeded ? Loc.T("super.done") : Loc.T("super.failed") + (_state.Failure is { } f ? ": " + f.Message : "");
                var message = Ui.Text(text, Tokens.Type.Body, kind, FontWeights.Bold); message.HorizontalAlignment = HorizontalAlignment.Center; message.TextAlignment = TextAlignment.Center;
                if (phase == SuperPhase.Failed) message.Tag = "literal";
                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                stack.Children.Add(message);
                if (phase == SuperPhase.Running)
                {
                    var bar = new ProgressBar { IsIndeterminate = true, Height = 5, Margin = new Thickness(0, 8, 0, 0) };
                    AutomationProperties.SetName(bar, text);
                    Ui.Paint(bar, System.Windows.Controls.Primitives.RangeBase.ForegroundProperty, "Accent"); Ui.Paint(bar, ProgressBar.BackgroundProperty, "S3");
                    stack.Children.Add(bar);
                }
                AutomationProperties.SetLiveSetting(stack, AutomationLiveSetting.Assertive);
                var box = new Border { CornerRadius = new CornerRadius(28), Child = stack, Padding = new Thickness(16, 6, 16, 6), MinHeight = 56 };
                Ui.Paint(box, Border.BackgroundProperty, "S3");
                _sliderHost.Height = double.NaN; _sliderHost.MinHeight = 56; _sliderHost.Child = box;
                return;
            }
            var enabled = _state.KeyA && _state.KeyB;
            var track = new Border { CornerRadius = new CornerRadius(28), Height = 56 };
            Ui.Paint(track, Border.BackgroundProperty, "S3"); _track = track;
            var grid = new Grid();
            var fill = new Border { CornerRadius = new CornerRadius(28), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 }; Ui.Paint(fill, Border.BackgroundProperty, "Sel"); _fill = fill;
            _hint = Ui.Text(Loc.T(!enabled ? "super.hintLocked" : _state.Slider >= 1 ? "super.hintRelease" : "super.hintReady"), Tokens.Type.Body, "Tx", FontWeights.Bold, wrap: false);
            _hint.HorizontalAlignment = HorizontalAlignment.Center; _hint.IsHitTestVisible = false;
            var thumb = new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(24), Margin = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Left, BorderThickness = new Thickness(2), Focusable = true, Cursor = enabled ? Cursors.Hand : Cursors.Arrow, Child = Ui.Icon(0xe5cc, 24, enabled ? "OnAccent" : "Mut") };
            Ui.Paint(thumb, Border.BackgroundProperty, enabled ? "Accent" : "S4"); Ui.Paint(thumb, Border.BorderBrushProperty, enabled ? "Accent" : "Ln2");
            thumb.RenderTransform = new TranslateTransform(0, 0); _thumb = thumb;
            AutomationProperties.SetName(thumb, Loc.T("super.sliderName"));
            AutomationProperties.SetHelpText(thumb, Loc.T("super.sliderHelp"));
            AutomationProperties.SetItemStatus(thumb, enabled ? Math.Round(_state.Slider * 100) + "%" : Loc.T("super.hintLocked"));
            thumb.MouseLeftButtonDown += (_, e) => { if (!(_state.KeyA && _state.KeyB)) return; _dragging = true; thumb.CaptureMouse(); thumb.Focus(); e.Handled = true; };
            thumb.MouseMove += (_, _) => { if (_dragging) { Move(Fraction()); } };
            thumb.MouseLeftButtonUp += async (_, _) => { if (!_dragging) return; _dragging = false; thumb.ReleaseMouseCapture(); await ReleaseAsync(); };
            thumb.LostMouseCapture += (_, _) => { _dragging = false; };
            thumb.KeyDown += async (_, e) =>
            {
                if (!(_state.KeyA && _state.KeyB)) return;
                switch (e.Key)
                {
                    case Key.Right or Key.Up: Move(Math.Min(1, _state.Slider + 0.1)); e.Handled = true; break;
                    case Key.Left or Key.Down: Move(Math.Max(0, _state.Slider - 0.1)); e.Handled = true; break;
                    case Key.End: Move(1); e.Handled = true; break;
                    case Key.Home: Move(0); await ReleaseAsync(); e.Handled = true; break;
                    case Key.Enter or Key.Space: e.Handled = true; await ReleaseAsync(); break;
                }
            };
            grid.Children.Add(fill); grid.Children.Add(_hint); grid.Children.Add(thumb);
            track.Child = grid;
            track.SizeChanged += (_, _) => Layout();
            _sliderHost.Height = 56; _sliderHost.MinHeight = 56; _sliderHost.Child = track;
            Layout();
        }

        private double Fraction()
        {
            if (_track is null) return 0;
            var usable = Math.Max(1, _track.ActualWidth - 56);
            return Math.Clamp((Mouse.GetPosition(_track).X - 28) / usable, 0, 1);
        }

        private void Layout()
        {
            if (_track is null || _thumb is null || _fill is null) return;
            var usable = Math.Max(0, _track.ActualWidth - 56);
            ((TranslateTransform)_thumb.RenderTransform).X = usable * _state.Slider;
            _fill.Width = 56 + usable * _state.Slider;
        }

        private void Move(double value)
        {
            _state.MoveSlider(value);
            Layout();
            if (_hint is not null) _hint.Text = Loc.T(_state.Slider >= 1 ? "super.hintRelease" : "super.hintReady");
            if (_stage.Children.Count > 1) { var wheel = FindWheel(); if (wheel is not null) ((RotateTransform)wheel.RenderTransform).Angle = _state.Slider * 180; }
        }

        private Canvas? FindWheel() => (_stage.Children.OfType<Grid>().FirstOrDefault()?.Children.OfType<Canvas>().FirstOrDefault());

        private async Task ReleaseAsync()
        {
            var wasFull = _state.Slider >= 1;
            var task = _state.ReleaseSliderAsync();
            Draw();
            await task;
            Draw();
            if (wasFull)
            {
                var ok = _state.Phase == SuperPhase.Succeeded;
                Sounds.Play(_ctx.Settings, ok ? "success" : "invalid");
                _ctx.Notify(ok ? Loc.T("super.done") : Loc.T("super.failed") + ": " + _state.Failure?.Message, ok ? "good" : "bad");
            }
        }

        private void DrawFooter()
        {
            _footer.Children.Clear();
            var finished = _state.Phase is SuperPhase.Succeeded or SuperPhase.Failed;
            var turned = (_state.KeyA ? 1 : 0) + (_state.KeyB ? 1 : 0);
            _count.Text = finished ? "" : Loc.T("super.keysCount", turned);
            if (finished) _footer.Children.Add(Ui.Action(Loc.T("super.close"), () => Closer?.Invoke(), "Filled"));
            else if (_state.Phase != SuperPhase.Running)
            {
                var again = Ui.Action(Loc.T("super.startOver"), () => { _state = new SuperConfirmation(_req.Action); _angleA = 0; _angleB = 0; Draw(); }, "Outlined");
                again.IsEnabled = turned > 0 || _state.Slider > 0;
                _footer.Children.Add(again);
            }
        }
    }
}
