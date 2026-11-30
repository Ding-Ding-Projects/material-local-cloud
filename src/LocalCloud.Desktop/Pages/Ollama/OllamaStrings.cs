using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Ollama;

internal static class OllamaStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["ol.title"] = new("Ollama models", "Ollama 模型"),
        ["ol.help"] = new("List, inspect, download, unload and delete models of the Ollama server on this computer, and try one with a prompt.", "管理本機 Ollama 伺服器的模型：列出、檢視、下載、卸載和刪除，並可用提示詞試用。", "Your own little model zoo, kept on your own machine."),
        ["ol.local"] = new("Only this computer is contacted: 127.0.0.1 or localhost. Any other address is refused.", "只會連接本機：127.0.0.1 或 localhost。其他地址一律拒絕。"),
        ["ol.address"] = new("Server address", "伺服器位址"), ["ol.addressHint"] = new("127.0.0.1:11434", "127.0.0.1:11434"), ["ol.refresh"] = new("Connect and refresh", "連線並重新整理"),
        ["ol.connected"] = new("Connected. Server version {0}, {1} models.", "已連線。伺服器版本 {0}，共 {1} 個模型。"), ["ol.cannot"] = new("Could not reach the server: {0}", "無法連接伺服器：{0}"), ["ol.cancelled"] = new("Cancelled.", "已取消。"),
        ["ol.models"] = new("Installed models", "已安裝模型"), ["ol.details"] = new("Model details", "模型詳情"), ["ol.running"] = new("Loaded in memory", "已載入記憶體"),
        ["ol.show"] = new("Show details", "顯示詳情"), ["ol.unload"] = new("Unload from memory", "從記憶體卸載"), ["ol.unloaded"] = new("{0} unloaded.", "已卸載 {0}。"),
        ["ol.delete"] = new("Delete model", "刪除模型"), ["ol.deleteTitle"] = new("Delete {0}?", "要刪除 {0} 嗎？"), ["ol.deleteBody"] = new("This removes the model files ({0}) from this computer. You can download it again later.", "這會從本機移除模型檔案（{0}），日後可重新下載。"),
        ["ol.deleteYes"] = new("Delete {0}", "刪除 {0}"), ["ol.keep"] = new("Keep it", "保留"), ["ol.deleted"] = new("{0} deleted.", "已刪除 {0}。"),
        ["ol.pullTitle"] = new("Download a model", "下載模型"), ["ol.pullName"] = new("Model name, for example llama3.2", "模型名稱，例如 llama3.2"), ["ol.pull"] = new("Download", "下載"), ["ol.cancel"] = new("Cancel", "取消"),
        ["ol.progress"] = new("Download progress", "下載進度"), ["ol.pulled"] = new("{0} is ready.", "{0} 已就緒。"),
        ["ol.chat"] = new("Try a model", "試用模型"), ["ol.prompt"] = new("Prompt", "提示詞"), ["ol.reply"] = new("Reply", "回覆"), ["ol.send"] = new("Send", "傳送"), ["ol.pick"] = new("Select a model first.", "請先選擇模型。"),
    };
}
