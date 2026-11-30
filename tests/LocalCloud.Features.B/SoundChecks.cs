using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features.Checks;

public static class SoundChecks
{
    private static byte[] Wav16(params short[] samples)
    {
        using var ms = new MemoryStream(); using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + samples.Length * 2); w.Write("WAVE"u8); w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(8000); w.Write(16000); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(samples.Length * 2); foreach (var s in samples) w.Write(s);
        return ms.ToArray();
    }

    public static void Run(Checker c)
    {
        var wav = Wav16(1000, -1000, 20000, -32768);
        var half = WavScaler.Scale(wav, 0.5)!;
        c.Check("wav: half gain halves samples", BitConverter.ToInt16(half, 44) == 500 && BitConverter.ToInt16(half, 46) == -500 && BitConverter.ToInt16(half, 48) == 10000);
        c.Check("wav: zero gain is silence", BitConverter.ToInt16(WavScaler.Scale(wav, 0)!, 48) == 0);
        c.Check("wav: full gain is identical", WavScaler.Scale(wav, 1)!.SequenceEqual(wav));
        c.Check("wav: not a wav is refused", WavScaler.Scale(new byte[100], 0.5) is null);
        var bad = (byte[])wav.Clone(); bad[20] = 3; // float format
        c.Check("wav: non-PCM is refused", WavScaler.Scale(bad, 0.5) is null);
        c.Check("wav: NaN gain refused", WavScaler.Scale(wav, double.NaN) is null);

        var s = new Settings(Path.Combine(c.Scratch, "s"));
        NotificationHub.Init(s);
        var noon = new DateTime(2026, 11, 30, 12, 0, 0);
        c.Check("sounds: default plays at full volume", ActionSounds.Decide(s, "success", noon) is { Play: true, Volume: 100 });
        s.Set("sounds", false); c.Check("sounds: master switch off", !ActionSounds.Decide(s, "success", noon).Play);
        s.Set("sounds", true); s.Set("sounds.cue.error", false); c.Check("sounds: cue off", ActionSounds.Decide(s, "error", noon).Reason == "cue-off" && ActionSounds.Decide(s, "success", noon).Play);
        s.Set("sounds.volume", 0); c.Check("sounds: volume zero", ActionSounds.Decide(s, "success", noon).Reason == "volume-zero");
        s.Set("sounds.volume", 40); c.Check("sounds: volume carried", ActionSounds.Decide(s, "success", noon).Volume == 40);
        s.Set("motion.reduced", true); s.Set("sounds.lowStimulation", true); c.Check("sounds: low stimulation with reduced motion", ActionSounds.Decide(s, "success", noon).Reason == "low-stimulation");
        s.Set("motion.reduced", false);
        s.Set("notif.quiet.on", true); s.Set("notif.quiet.start", "22:00"); s.Set("notif.quiet.end", "07:00");
        c.Check("sounds: quiet hours silence", ActionSounds.Decide(s, "success", new DateTime(2026, 11, 30, 23, 0, 0)).Reason == "quiet-hours");
        s.Set("sounds.quiet", false); c.Check("sounds: quiet hours can be ignored", ActionSounds.Decide(s, "success", new DateTime(2026, 11, 30, 23, 0, 0)).Play);
        c.Check("sounds: notice kinds map to cues", ActionSounds.CueForNotice("bad") == "error" && ActionSounds.CueForNotice("info") == "");
        ActionSounds.Silent = true; var before = ActionSounds.PlayedCount; ActionSounds.Play(s, "success"); c.Check("sounds: silent mode never plays", ActionSounds.PlayedCount == before);

        c.Check("narrator: language by script", Narrator.LanguageFor("Queue created") == "en" && Narrator.LanguageFor("已建立佇列") == "yue");
        c.Check("narrator: markup escapes", Narrator.Markup("a<b & c", 2).Contains("a&lt;b &amp; c"));
        Narrator.ResetForCheck(); var now = DateTime.Now;
        c.Check("narrator: first admitted, repeat dropped", Narrator.Admit("hello", now) && !Narrator.Admit("hello", now.AddSeconds(1)) && Narrator.Admit("hello", now.AddSeconds(5)));
        Narrator.ResetForCheck(); for (var i = 0; i < 10; i++) Narrator.Admit("m" + i, now);
        c.Check("narrator: queue is bounded", Narrator.QueueLength == Narrator.MaxPending);
        c.Check("narrator: blank not admitted", !Narrator.Admit("  ", now));
        c.Check("narrator: errors and warnings by default", Narrator.KindEnabled(s, "bad") && Narrator.KindEnabled(s, "warn") && !Narrator.KindEnabled(s, "info"));
        s.Set("narr.kinds", ["good"]); c.Check("narrator: chosen kinds win", Narrator.KindEnabled(s, "good") && !Narrator.KindEnabled(s, "bad"));
        c.Check("narrator: Chinese voice ids", Narrator.IsChinese("C04") && Narrator.IsChinese("409;804") && !Narrator.IsChinese("409"));
        Narrator.Silent = true; Narrator.ResetForCheck(); var spoken = Narrator.SpokenCount; s.Set("narr.on", false); Narrator.Speak(s, "x");
        c.Check("narrator: off speaks nothing", Narrator.SpokenCount == spoken);
    }
}
