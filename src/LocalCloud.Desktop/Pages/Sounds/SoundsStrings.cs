using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Sounds;

internal static class SoundsStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["snd.page"] = new("Action sounds", "操作聲音", "Action sounds (tiny beeps with opinions)"),
        ["snd.help"] = new("Short sounds for successes, warnings and errors. They never block anything and never replace the visible message.", "成功、警告和錯誤時播放的短聲音。不會阻擋任何操作,也不會取代畫面上的訊息。"),
        ["snd.master"] = new("Play action sounds", "播放操作聲音"),
        ["snd.master.help"] = new("One switch for every cue. Off means silence everywhere in this app.", "所有提示音的總開關。關閉後本應用程式完全靜音。"),
        ["snd.volume"] = new("Volume (0 to 100)", "音量(0 至 100)"),
        ["snd.volume.help"] = new("Cues play at this share of their normal level. At 0 nothing plays. Windows volume is not changed.", "提示音以正常音量的這個比例播放。0 表示不播放。不會改變 Windows 音量。"),
        ["snd.quiet"] = new("Stay silent in quiet hours", "靜音時段保持安靜"),
        ["snd.quiet.help"] = new("Follows the quiet hours set in the notification centre.", "跟隨通知中心設定的靜音時段。"),
        ["snd.low"] = new("Silent when reduced motion is on", "減少動態時保持安靜"),
        ["snd.low.help"] = new("A low-stimulation mode: when reduced motion is on, no cue plays.", "低刺激模式:開啟減少動態時,不播放任何提示音。"),
        ["snd.cues"] = new("Cues", "提示音"),
        ["snd.cue.success"] = new("Success", "成功"), ["snd.cue.error"] = new("Error", "錯誤"), ["snd.cue.warning"] = new("Warning", "警告"),
        ["snd.cue.copy"] = new("Copy", "複製"), ["snd.cue.removal"] = new("Removal", "移除"), ["snd.cue.done"] = new("Finished", "完成"),
        ["snd.cue.help"] = new("Turn this cue on or off.", "開啟或關閉此提示音。"),
        ["snd.test"] = new("Play", "試聽"),
        ["snd.toggle"] = new("Toggle action sounds", "切換操作聲音"),
        ["snd.last"] = new("Cues played this session: {0}", "本次已播放提示音:{0}"),
        ["snd.reset"] = new("Reset sound settings", "重設聲音設定"), ["snd.resetDone"] = new("Sound settings were reset.", "聲音設定已重設。"),
    };
}
