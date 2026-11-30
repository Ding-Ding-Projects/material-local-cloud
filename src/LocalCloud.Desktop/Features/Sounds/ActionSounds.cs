using System.Media;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features;

/// <summary>Scales a PCM WAV file so a cue can play at the chosen volume. Pure byte work; anything that is not plain PCM is refused with null.</summary>
public static class WavScaler
{
    public const int MaxBytes = 4 * 1024 * 1024;

    public static byte[]? Scale(byte[] wav, double gain)
    {
        if (wav is null || wav.Length < 44 || wav.Length > MaxBytes || !double.IsFinite(gain)) return null;
        gain = Math.Clamp(gain, 0, 1);
        if (!Tag(wav, 0, "RIFF") || !Tag(wav, 8, "WAVE")) return null;
        int bits = 0, format = 0, dataStart = -1, dataLength = 0;
        var position = 12;
        while (position + 8 <= wav.Length)
        {
            var size = (long)BitConverter.ToUInt32(wav, position + 4);
            var body = position + 8;
            if (Tag(wav, position, "fmt "))
            {
                if (size < 16 || body + 16 > wav.Length) return null;
                format = BitConverter.ToUInt16(wav, body); bits = BitConverter.ToUInt16(wav, body + 14);
            }
            else if (Tag(wav, position, "data")) { dataStart = body; dataLength = (int)Math.Min(size, wav.Length - body); break; }
            var next = body + size + (size & 1);
            if (next > wav.Length) return null;
            position = (int)next;
        }
        if (format != 1 || dataStart < 0 || bits is not (8 or 16 or 24)) return null;
        var bytes = bits / 8;
        dataLength -= dataLength % bytes;
        var copy = (byte[])wav.Clone();
        if (gain >= 1) return copy;
        for (var i = dataStart; i + bytes <= dataStart + dataLength; i += bytes)
        {
            switch (bits)
            {
                case 8: copy[i] = (byte)Math.Clamp((int)Math.Round((wav[i] - 128) * gain) + 128, 0, 255); break;
                case 16:
                    var s16 = (short)(wav[i] | (wav[i + 1] << 8));
                    var v16 = (short)Math.Clamp((int)Math.Round(s16 * gain), short.MinValue, short.MaxValue);
                    copy[i] = (byte)(v16 & 0xFF); copy[i + 1] = (byte)((v16 >> 8) & 0xFF); break;
                default:
                    var s24 = wav[i] | (wav[i + 1] << 8) | (wav[i + 2] << 16);
                    if ((s24 & 0x800000) != 0) s24 |= unchecked((int)0xFF000000);
                    var v24 = (int)Math.Clamp(Math.Round(s24 * gain), -8388608, 8388607);
                    copy[i] = (byte)(v24 & 0xFF); copy[i + 1] = (byte)((v24 >> 8) & 0xFF); copy[i + 2] = (byte)((v24 >> 16) & 0xFF); break;
            }
        }
        return copy;
    }

    private static bool Tag(byte[] d, int o, string t) => o + 4 <= d.Length && d[o] == t[0] && d[o + 1] == t[1] && d[o + 2] == t[2] && d[o + 3] == t[3];
}

public sealed record SoundDecision(bool Play, int Volume, string Reason);

/// <summary>The single playback path for action sounds. A cue never blocks the action and a playback problem is swallowed.</summary>
public static class ActionSounds
{
    public static readonly string[] Cues = ["success", "error", "warning", "copy", "removal", "done"];
    /// <summary>Set by checks and capture runs: nothing is ever played.</summary>
    public static bool Silent { get; set; } = Environment.GetCommandLineArgs().Any(a => a is "--probe" or "--shots");
    public static int PlayedCount { get; private set; }

    /// <summary>Whether a cue may play: master switch, per-cue switch, volume, low stimulation and quiet hours. Pure.</summary>
    public static SoundDecision Decide(Settings s, string cue, DateTime now)
    {
        if (!s.GetBool("sounds", true)) return new(false, 0, "off");
        if (!s.GetBool("sounds.cue." + cue, true)) return new(false, 0, "cue-off");
        var volume = Math.Clamp(s.GetInt("sounds.volume", 100), 0, 100);
        if (volume == 0) return new(false, 0, "volume-zero");
        if (s.GetBool("adhd.low", false)) return new(false, 0, "low-stimulation");
        if (s.GetBool("motion.reduced", false) && s.GetBool("sounds.lowStimulation", false)) return new(false, 0, "low-stimulation");
        if (s.GetBool("sounds.quiet", true) && NotificationHub.InQuietHours(now)) return new(false, 0, "quiet-hours");
        return new(true, volume, "ok");
    }

    public static string CueForNotice(string kind) => kind switch { "good" => "success", "bad" => "error", "warn" => "warning", _ => "" };

    public static void Play(Settings s, string cue, bool force = false)
    {
        var d = force ? new SoundDecision(true, Math.Clamp(s.GetInt("sounds.volume", 100), 1, 100), "test") : Decide(s, cue, DateTime.Now);
        if (!d.Play || Silent) return;
        PlayedCount++;
        _ = Task.Run(() =>
        {
            try
            {
                var path = FileFor(cue);
                if (d.Volume < 100)
                {
                    var scaled = path is null ? null : WavScaler.Scale(File.ReadAllBytes(path), d.Volume / 100.0);
                    if (scaled is null) return; // silent rather than too loud
                    using var ms = new MemoryStream(scaled, false); using var quiet = new SoundPlayer(ms); quiet.PlaySync(); return;
                }
                switch (cue)
                {
                    case "error": SystemSounds.Hand.Play(); break;
                    case "warning": SystemSounds.Exclamation.Play(); break;
                    case "removal": SystemSounds.Question.Play(); break;
                    case "copy": SystemSounds.Beep.Play(); break;
                    case "done": if (path is not null) { using var p = new SoundPlayer(path); p.PlaySync(); } else SystemSounds.Asterisk.Play(); break;
                    default: SystemSounds.Asterisk.Play(); break;
                }
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException or NotSupportedException or TimeoutException) { }
        });
    }

    /// <summary>The WAV file Windows plays for a cue, or null.</summary>
    public static string? FileFor(string cue)
    {
        var media = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media");
        var name = cue switch { "error" => "Windows Critical Stop.wav", "warning" => "Windows Exclamation.wav", "removal" => "Windows Question.wav", "copy" => "Windows Default.wav", "done" => "tada.wav", _ => "Windows Background.wav" };
        var file = Path.Combine(media, name);
        return File.Exists(file) ? file : null;
    }
}

/// <summary>Plays a cue for every notice, whether or not its toast was shown.</summary>
[FeatureAttach(40)]
public static class SoundsFeature
{
    public static void Attach(PageContext context)
    {
        var s = context.Settings;
        NotificationHub.Posted += (n, _) => { var cue = ActionSounds.CueForNotice(n.Kind); if (cue.Length > 0) ActionSounds.Play(s, cue); };
        PaletteRegistry.Add("cmd.sounds", "snd.toggle", "palette.group.command", 0xe050, () => s.Set("sounds", !s.GetBool("sounds", true)));
        PaletteRegistry.AddSetting(context, "sounds", "snd.master", "sounds");
        PaletteRegistry.AddSetting(context, "sounds.volume", "snd.volume", "sounds");
    }
}
