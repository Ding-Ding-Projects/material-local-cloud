namespace LocalCloud.Guard;

/// <summary>The guard's few sentences, in English and Cantonese.</summary>
internal static class GuardStrings
{
    public static string Caption(string lang) => lang == "yue" ? "Material Local Cloud 守護" : "Material Local Cloud Guard";

    public static string Hang(string lang) => lang == "yue"
        ? "Material Local Cloud 暫時冇回應。要唔要結束佢再重開?你未儲存嘅草稿已經自動保存。揀「否」會繼續等。"
        : "Material Local Cloud is not responding. End it and open it again? Your drafts were saved automatically. Choose No to keep waiting.";

    public static string AppLimit(string lang, int count, int minutes) => lang == "yue"
        ? $"Material Local Cloud 喺 {minutes} 分鐘內停咗 {count} 次,所以唔再自動重開。請睇「守護」頁嘅事件紀錄,然後手動開返。"
        : $"Material Local Cloud stopped {count} times in {minutes} minutes, so it is not restarted automatically any more. Open the Guard page to see what happened, then start it yourself.";

    public static string EngineLimit(string lang, int count, int minutes) => lang == "yue"
        ? $"本機引擎喺 {minutes} 分鐘內停咗 {count} 次,所以唔再自動重啟。你嘅資料冇受影響。"
        : $"The local engine stopped {count} times in {minutes} minutes, so it is not restarted automatically any more. Your data is untouched.";
}
