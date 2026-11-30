using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.MotionEditor;

internal static class MotionEditorStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["mo.title"] = new("Motion editor", "動態編輯器"),
        ["mo.help"] = new("Tune every kind of motion: on or off, duration, delay, stagger, easing, distance and scale, with a live preview that uses the real motion service. Reduced motion always wins.", "調整每一種動態：開關、時長、延遲、錯開、緩動、距離和縮放，預覽使用真正的動態服務。減少動態一律優先。", "Make the buttons glide or make them sulk. Reduced motion still wins."),
        ["mo.global"] = new("All motion", "全部動態"), ["mo.master"] = new("Motion master switch", "動態總開關"), ["mo.speed"] = new("Speed multiplier", "速度倍率"),
        ["mo.osReduced"] = new("Windows asks for reduced motion, so all motion is off whatever is set here.", "Windows 要求減少動態，因此無論此處如何設定，所有動態都會關閉。"), ["mo.osFull"] = new("Windows allows animation.", "Windows 允許動畫。"),
        ["mo.profiles"] = new("Ready-made profiles", "現成設定檔"), ["mo.profile.calm"] = new("Calm", "平靜"), ["mo.profile.standard"] = new("Standard", "標準"), ["mo.profile.expressive"] = new("Expressive", "豐富"), ["mo.profile.playful"] = new("Playful", "活潑"),
        ["mo.applied"] = new("Profile applied: {0}", "已套用設定檔：{0}"), ["mo.export"] = new("Export JSON", "匯出 JSON"), ["mo.import"] = new("Import JSON", "匯入 JSON"), ["mo.resetAll"] = new("Reset everything", "全部重設"),
        ["mo.imported"] = new("Motion settings imported.", "已匯入動態設定。"), ["mo.refused"] = new("File refused ({0}); nothing was changed.", "檔案被拒絕（{0}），沒有任何改動。"),
        ["mo.duration"] = new("Duration ms", "時長 毫秒"), ["mo.delay"] = new("Delay ms", "延遲 毫秒"), ["mo.stagger"] = new("Stagger ms", "錯開 毫秒"), ["mo.distance"] = new("Distance px", "距離 像素"), ["mo.scale"] = new("Scale", "縮放"),
        ["mo.easing"] = new("Easing", "緩動"), ["mo.play"] = new("Play", "播放"), ["mo.reset"] = new("Reset this kind", "重設此項"), ["mo.preview"] = new("Preview", "預覽"),
    };
}
