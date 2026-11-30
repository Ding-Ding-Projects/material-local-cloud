using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Features.A;

internal static class MotionChecks
{
    public static Task Run(Action<string, bool> check)
    {
        MotionStore.ResetAll();
        var baseline = MotionStore.Read(Motion.Get("page-entry"));
        MotionStore.ApplyProfile("Playful");
        var playful = MotionStore.Read(Motion.Get("page-entry"));
        check("motion: playful profile springs and moves further", playful.Easing == "spring" && playful.Distance > baseline.Distance);
        MotionStore.ApplyProfile("Calm");
        check("motion: calm profile is slower and gentler", MotionStore.Read(Motion.Get("page-entry")).DurationMs > baseline.DurationMs && MotionStore.Read(Motion.Get("page-entry")).Distance < baseline.Distance);
        MotionStore.ApplyProfile("Standard");
        check("motion: standard restores the defaults", MotionStore.Read(Motion.Get("page-entry")) == baseline);
        check("motion: unknown profile refused", Throws(() => MotionStore.ApplyProfile("Nope")));
        check("motion: validation limits", MotionStore.Validate(baseline) is null && MotionStore.Validate(baseline with { DurationMs = 9000 }) == "duration" && MotionStore.Validate(baseline with { Easing = "bounce" }) == "easing" && MotionStore.Validate(baseline with { Scale = double.NaN }) == "scale" && MotionStore.Validate(baseline with { Distance = -1 }) == "distance");
        // export / import round trip
        var k = Motion.Get("dialog"); k.DurationMs = 777; k.Easing = "linear"; Motion.Speed = 2; Motion.Master = false;
        var json = MotionStore.Export();
        MotionStore.ResetAll();
        check("motion: reset all restores defaults, master and speed", Motion.Get("dialog").DurationMs != 777 && Motion.Master && Motion.Speed == 1);
        check("motion: import applies a valid file", MotionStore.Import(json) is null && Motion.Get("dialog").DurationMs == 777 && Motion.Get("dialog").Easing == "linear" && Motion.Speed == 2 && !Motion.Master);
        MotionStore.ResetAll();
        check("motion: import refuses bad files and changes nothing", MotionStore.Import("nope") == "not-json" && MotionStore.Import("{\"schema\":\"x\"}") == "schema" && MotionStore.Import(json.Replace("\"durationMs\": 777", "\"durationMs\": 99999")) is { } r && r.StartsWith("duration") && Motion.Get("dialog").DurationMs != 777);
        check("motion: unknown kind refused", MotionStore.Import(json.Replace("\"dialog\"", "\"warp\"")) is { } u && u.StartsWith("unknown-kind"));
        check("motion: oversized file refused", MotionStore.Import(new string(' ', MotionStore.MaxBytes + 1)) == "too-large");
        // settings persistence
        var dir = Path.Combine(Path.GetTempPath(), "mlc-mo-" + Guid.NewGuid().ToString("N")); var s = new Settings(dir);
        Motion.Get("toast").DurationMs = 555; Motion.Get("toast").Easing = "spring"; Motion.Get("toast").DelayMs = 40; Motion.Speed = 1.5;
        MotionStore.Save(s); MotionStore.ResetAll();
        MotionStore.Load(new Settings(dir));
        var t = Motion.Get("toast");
        check("motion: values survive a restart through the settings file", t.DurationMs == 555 && t.Easing == "spring" && t.DelayMs == 40 && Motion.Speed == 1.5);
        s.Set("motion.kind.toast.ms", 99999); MotionStore.Load(new Settings(dir));
        check("motion: an out-of-range saved value falls back to the default for that kind", Motion.Get("toast").DurationMs == 200);
        MotionStore.ResetAll(); try { Directory.Delete(dir, true); } catch { }
        // reduced motion wins over every setting
        Motion.UserReduced = true; var enterMs = Motion.Time(Motion.Get("page-entry")).TimeSpan.TotalMilliseconds; Motion.UserReduced = false;
        check("motion: reduced motion zeroes the duration whatever is set", enterMs == 0);
        return Task.CompletedTask;
    }

    private static bool Throws(Action a) { try { a(); return false; } catch { return true; } }
}
