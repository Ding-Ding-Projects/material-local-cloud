using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Narrator;

internal static class NarratorStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["narr.page"] = new("Narrator", "朗讀", "Narrator (the app clears its throat)"),
        ["narr.help"] = new("Speaks notices aloud with a voice installed in Windows. Off by default. Repeats are dropped and the queue is short.", "用 Windows 已安裝的語音朗讀通知。預設關閉。重複內容會略過,佇列很短。"),
        ["narr.on"] = new("Speak notifications", "朗讀通知"),
        ["narr.on.help"] = new("When on, notices of the chosen kinds are read aloud as they arrive.", "開啟後,所選類型的通知會在出現時朗讀。"),
        ["narr.toggle"] = new("Toggle the narrator", "切換朗讀"),
        ["narr.stop"] = new("Stop speaking", "停止朗讀"),
        ["narr.kinds"] = new("Kinds to speak", "朗讀的類型"),
        ["narr.kinds.help"] = new("Errors and warnings are spoken by default. Add success or information if you want them too.", "預設朗讀錯誤和警告。如有需要可加上成功或資訊。"),
        ["narr.voiceEn"] = new("English voice", "英語語音"),
        ["narr.voiceEn.help"] = new("The voice used for text without Chinese characters. Empty means the Windows default.", "用於不含中文字的文字。留空表示使用 Windows 預設語音。"),
        ["narr.voiceYue"] = new("Cantonese or Chinese voice", "粵語或中文語音"),
        ["narr.voiceYue.help"] = new("The voice used when the text contains Chinese characters. Only voices installed in Windows are listed.", "文字含中文字時使用。只列出 Windows 已安裝的語音。"),
        ["narr.default"] = new("Windows default", "Windows 預設"),
        ["narr.rate"] = new("Speed (-10 to 10)", "速度(-10 至 10)"),
        ["narr.rate.help"] = new("Negative is slower, positive is faster.", "負數較慢,正數較快。"),
        ["narr.pitch"] = new("Pitch (-10 to 10)", "音調(-10 至 10)"),
        ["narr.pitch.help"] = new("Raises or lowers the voice where the engine supports it.", "在語音引擎支援時調高或調低音調。"),
        ["narr.volume"] = new("Volume (0 to 100)", "音量(0 至 100)"),
        ["narr.volume.help"] = new("The narrator's own volume. Windows volume is not changed.", "朗讀自身的音量。不會改變 Windows 音量。"),
        ["narr.test"] = new("Speak a sample", "朗讀範例"), ["narr.sample"] = new("This is the narrator. Notices will sound like this.", "這是朗讀功能。通知會像這樣讀出來。"),
        ["narr.sampleYue"] = new("呢個係朗讀功能。通知會咁樣讀出嚟。", "呢個係朗讀功能。通知會咁樣讀出嚟。"),
        ["narr.unavailable"] = new("No speech engine could be started: {0}", "無法啟動語音引擎:{0}"),
        ["narr.voices"] = new("{0} voices installed", "已安裝 {0} 個語音"),
        ["narr.reset"] = new("Reset narrator settings", "重設朗讀設定"), ["narr.resetDone"] = new("Narrator settings were reset.", "朗讀設定已重設。"),
        ["narr.stopNow"] = new("Stop speaking now", "立即停止朗讀"),
    };
}
