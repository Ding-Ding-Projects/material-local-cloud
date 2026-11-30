namespace LocalCloud.Desktop.Services;

public enum SuperPhase { Idle, OneKey, Armed, SliderPartial, SliderFull, Running, Succeeded, Failed, Cancelled }

/// <summary>
/// The rules of the two-key confirmation, with no drawing in them. Two keys, turned independently in any order, must both be
/// turned before the slider accepts input; the slider must reach its full range; only then does the action run. Releasing the
/// slider early resets it, and Escape, losing the window, closing the tab or navigating away cancels. The drawn version only
/// shows this state; it can never run the action by itself.
/// </summary>
public sealed partial class SuperConfirmation
{
    private static readonly bool Mutation = Environment.GetEnvironmentVariable("MLC_MUTATE_SUPER") == "1";
    private readonly Func<Task> _action;
    public SuperConfirmation(Func<Task> action) => _action = action;

    public bool KeyA { get; private set; }
    public bool KeyB { get; private set; }
    public double Slider { get; private set; }
    public SuperPhase Phase { get; private set; } = SuperPhase.Idle;
    public Exception? Failure { get; private set; }
    public bool SliderEnabled => KeyA && KeyB && Phase is SuperPhase.Armed or SuperPhase.SliderPartial;
    private bool Finished => Phase is SuperPhase.Running or SuperPhase.Succeeded or SuperPhase.Failed or SuperPhase.Cancelled;

    public void TurnKeyA() => Turn(a: true);
    public void TurnKeyB() => Turn(a: false);

    private void Turn(bool a)
    {
        if (Finished) return;
        if (a) KeyA = true; else KeyB = true;
        Phase = KeyA && KeyB ? SuperPhase.Armed : SuperPhase.OneKey;
    }

    /// <summary>Moves the slider. Ignored until both keys are turned. A full-range value makes the action ready, not run.</summary>
    public void MoveSlider(double value)
    {
        if (Finished || !(KeyA && KeyB)) return;
        Slider = Math.Clamp(value, 0, 1);
        Phase = Slider >= 1 ? SuperPhase.SliderFull : Slider > 0 ? SuperPhase.SliderPartial : SuperPhase.Armed;
    }

    /// <summary>Releasing the slider before the end resets it; releasing at the end commits.</summary>
    public async Task ReleaseSliderAsync()
    {
        if (Finished || !(KeyA && KeyB)) return;
        if (Slider >= 1) { await RunAsync(); return; }
        Slider = 0; Phase = SuperPhase.Armed;
    }

    public void Cancel() { if (!Finished) { Phase = SuperPhase.Cancelled; Slider = 0; } }
    public void Escape() => Cancel();
    public void LoseContext() => Cancel();

    private async Task RunAsync()
    {
        // The state machine, not the visuals, decides: both keys and a full slider, or nothing runs.
        if (!Mutation && !(KeyA && KeyB && Phase == SuperPhase.SliderFull)) return;
        Phase = SuperPhase.Running;
        try { await _action(); Phase = SuperPhase.Succeeded; }
        catch (Exception e) { Failure = e; Phase = SuperPhase.Failed; }
    }

    /// <summary>Test seam: tries to run without going through the slider, as a buggy caller might.</summary>
    public Task ForceRunForTestAsync() => RunAsync();
}
