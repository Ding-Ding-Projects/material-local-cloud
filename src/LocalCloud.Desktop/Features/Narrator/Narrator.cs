using System.Security;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features;

public sealed record VoiceInfo(string Name, string Language);

/// <summary>
/// Spoken narration through the Windows speech engine (SAPI, late bound so no package is needed). Off by default.
/// Notices are queued, repeats within a few seconds are dropped and the queue is bounded, so a burst never talks for a minute.
/// </summary>
public static class Narrator
{
    private static dynamic? _voice;
    private static DateTime _lastAt = DateTime.MinValue;
    private static string _lastText = "";
    private static readonly Queue<string> Pending = new();
    public const int MaxPending = 4;
    public static string? Unavailable { get; private set; }
    public static bool Silent { get; set; } = Environment.GetCommandLineArgs().Any(a => a is "--probe" or "--shots");
    public static int SpokenCount { get; private set; }

    /// <summary>"yue" when the text holds Chinese characters, otherwise "en". Picks the voice.</summary>
    public static string LanguageFor(string text) => text.Any(c => c is >= '一' and <= '鿿') ? "yue" : "en";

    /// <summary>Escapes text for the speech engine's markup, and wraps it with the requested pitch.</summary>
    public static string Markup(string text, int pitch) => $"<pitch absmiddle=\"{Math.Clamp(pitch, -10, 10)}\">{SecurityElement.Escape(text)}</pitch>";

    /// <summary>Drops repeats and caps the queue. Returns false when the text is not to be spoken.</summary>
    public static bool Admit(string text, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (text == _lastText && now - _lastAt < TimeSpan.FromSeconds(3)) return false;
        if (Pending.Count >= MaxPending) Pending.Dequeue();
        _lastText = text; _lastAt = now;
        Pending.Enqueue(text);
        return true;
    }

    public static void ResetForCheck() { Pending.Clear(); _lastText = ""; _lastAt = DateTime.MinValue; }
    public static int QueueLength => Pending.Count;

    public static bool KindEnabled(Settings s, string kind) => s.GetList("narr.kinds") is { Count: > 0 } k ? k.Contains(kind) : kind is "bad" or "warn";

    private static dynamic? Engine()
    {
        if (_voice is not null) return _voice;
        try
        {
            var t = Type.GetTypeFromProgID("SAPI.SpVoice");
            if (t is null) { Unavailable = "no speech engine"; return null; }
            _voice = Activator.CreateInstance(t);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or NotSupportedException or TypeLoadException) { Unavailable = e.Message; }
        return _voice;
    }

    public static IReadOnlyList<VoiceInfo> Voices()
    {
        var list = new List<VoiceInfo>();
        try
        {
            var engine = Engine(); if (engine is null) return list;
            dynamic tokens = engine.GetVoices();
            for (var i = 0; i < (int)tokens.Count; i++)
            {
                dynamic token = tokens.Item(i);
                string name = token.GetDescription();
                string lang = ""; try { lang = (string)token.GetAttribute("Language"); } catch (System.Runtime.InteropServices.COMException) { }
                list.Add(new VoiceInfo(name, lang));
            }
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { Unavailable = e.Message; }
        return list;
    }

    /// <summary>True when a SAPI language id (hex text such as "409" or "C04;804") is Chinese.</summary>
    public static bool IsChinese(string lang) => lang.Split(';').Any(p => int.TryParse(p, System.Globalization.NumberStyles.HexNumber, null, out var id) && (id & 0xFF) == 0x04);

    public static void Speak(Settings s, string text, bool force = false)
    {
        if (!force && (!s.GetBool("narr.on", false) || !Admit(text, DateTime.Now))) return;
        if (Silent) { SpokenCount++; if (Pending.Count > 0) Pending.Dequeue(); return; }
        try
        {
            var engine = Engine(); if (engine is null) return;
            var lang = LanguageFor(text);
            var wanted = s.GetString("narr.voice." + lang, "");
            if (wanted.Length > 0)
            {
                dynamic tokens = engine.GetVoices();
                for (var i = 0; i < (int)tokens.Count; i++) { dynamic tk = tokens.Item(i); if ((string)tk.GetDescription() == wanted) { engine.Voice = tk; break; } }
            }
            engine.Rate = Math.Clamp(s.GetInt("narr.rate", 0), -10, 10);
            engine.Volume = Math.Clamp(s.GetInt("narr.volume", 100), 0, 100);
            SpokenCount++;
            if (Pending.Count > 0) Pending.Dequeue();
            engine.Speak(Markup(text, s.GetInt("narr.pitch", 0)), 1 | 8); // async, markup
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { Unavailable = e.Message; }
    }

    public static void Stop()
    {
        Pending.Clear();
        try { if (!Silent) Engine()?.Speak("", 2); } catch (Exception e) when (e is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
    }
}

[FeatureAttach(41)]
public static class NarratorFeature
{
    public static void Attach(PageContext context)
    {
        var s = context.Settings;
        NotificationHub.Posted += (n, _) => { if (s.GetBool("narr.on", false) && Narrator.KindEnabled(s, n.Kind)) Narrator.Speak(s, n.Text); };
        PaletteRegistry.Add("cmd.narrator", "narr.toggle", "palette.group.command", 0xe050, () => s.Set("narr.on", !s.GetBool("narr.on", false)));
        PaletteRegistry.Add("cmd.narrator.stop", "narr.stop", "palette.group.command", 0xe047, Narrator.Stop);
        PaletteRegistry.AddSetting(context, "narr.on", "narr.on", "narrator");
        PaletteRegistry.AddSetting(context, "narr.rate", "narr.rate", "narrator");
    }
}
