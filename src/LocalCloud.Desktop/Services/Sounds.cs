using System.IO;
using System.Media;

namespace LocalCloud.Desktop.Services;

/// <summary>Short action sounds. One switch turns them off; playback never blocks and a failure is ignored.</summary>
public static class Sounds
{
    public static void Play(Settings settings, string kind, bool silent = false)
    {
        if (silent || !settings.GetBool("sounds", true)) return;
        try
        {
            if (kind == "success")
            {
                var tada = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", "tada.wav");
                if (File.Exists(tada)) { using var p = new SoundPlayer(tada); p.Play(); return; }
                SystemSounds.Asterisk.Play();
            }
            else SystemSounds.Hand.Play();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { }
    }
}
