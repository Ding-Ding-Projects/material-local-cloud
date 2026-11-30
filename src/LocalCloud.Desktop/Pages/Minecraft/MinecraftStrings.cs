using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Minecraft;

internal static class MinecraftStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["mc.page"] = new("Minecraft servers", "Minecraft 伺服器", "Minecraft servers (a tiny hosting company)"),
        ["mc.help"] = new("Run Minecraft servers as local processes: add or download a server jar, start and stop it, watch its console, edit its settings and back up its world. Nothing is downloaded unless you allow it.", "把 Minecraft 伺服器當作本機程序執行:新增或下載伺服器 jar、啟動和停止、查看主控台、編輯設定和備份世界。你不允許的話不會下載任何東西。"),
        ["mc.java"] = new("Java", "Java"), ["mc.java.found"] = new("Java {0} was found.", "找到 Java {0}。"), ["mc.java.missing"] = new("Java was not found. Install a Java runtime and choose Check again. This app does not install it for you.", "找不到 Java。請安裝 Java 執行環境後再按「再檢查」。本應用程式不會替你安裝。"), ["mc.java.check"] = new("Check again", "再檢查"),
        ["mc.java.path"] = new("Java program", "Java 程式"), ["mc.java.path.help"] = new("Leave as java to use the one on your PATH, or give the full path to java.exe.", "保持為 java 以使用 PATH 內的,或填入 java.exe 的完整路徑。"),
        ["mc.servers"] = new("Servers", "伺服器"), ["mc.none"] = new("No servers yet. Create one below.", "尚未有伺服器。請在下方建立。"), ["mc.new"] = new("New server name", "新伺服器名稱"), ["mc.create"] = new("Create", "建立"),
        ["mc.created"] = new("Server {0} was created.", "已建立伺服器 {0}。"), ["mc.err.name"] = new("Use letters, digits, dots, dashes or underscores, up to 40 characters.", "請使用字母、數字、點、連字號或底線,最多 40 個字元。"), ["mc.err.exists"] = new("A server with that name exists.", "已有同名伺服器。"),
        ["mc.select"] = new("Open", "開啟"), ["mc.delete"] = new("Delete server…", "刪除伺服器…"), ["mc.deleteTitle"] = new("Delete {0}", "刪除 {0}"), ["mc.deleteWarn"] = new("The server folder, its world and its backups will be erased from this computer.", "伺服器資料夾、世界和備份都會從這台電腦刪除。"),
        ["mc.jar"] = new("Server jar", "伺服器 jar"), ["mc.jar.none"] = new("No jar yet.", "尚未有 jar。"), ["mc.jar.hash"] = new("SHA-1: {0}", "SHA-1:{0}"), ["mc.jar.file"] = new("Add a jar from a file…", "由檔案新增 jar…"), ["mc.jar.added"] = new("Jar added. Compare its hash with the one you trust.", "已新增 jar。請把雜湊與你信任的比對。"), ["mc.err.jar"] = new("Choose a .jar file.", "請選擇 .jar 檔案。"),
        ["mc.allow"] = new("Allow downloads from the official list", "允許從官方清單下載"), ["mc.allow.help"] = new("Off by default. When on, you can load the official version list from Mojang and download a server jar, which is checked against the hash the list gives. Nothing is fetched until you ask.", "預設關閉。開啟後可從 Mojang 載入官方版本清單並下載伺服器 jar,並以清單提供的雜湊檢查。你要求前不會取得任何東西。"),
        ["mc.versions.load"] = new("Load the version list", "載入版本清單"), ["mc.versions.search"] = new("Search versions", "搜尋版本"), ["mc.versions.releases"] = new("Releases only", "只顯示正式版"), ["mc.versions.count"] = new("{0} versions", "{0} 個版本"),
        ["mc.versions.fail"] = new("The version list could not be loaded.", "無法載入版本清單。"), ["mc.versions.noserver"] = new("That version has no server download.", "該版本沒有伺服器下載。"),
        ["mc.download.title"] = new("Download {0}", "下載 {0}"), ["mc.download.facts"] = new("From {0}, {1} bytes, SHA-1 {2}", "來源 {0},{1} 位元組,SHA-1 {2}"), ["mc.download.go"] = new("Download", "下載"), ["mc.download.done"] = new("Downloaded and checked: {0}.", "已下載並檢查:{0}。"), ["mc.download.hash"] = new("The download did not match its hash, so it was discarded.", "下載內容與雜湊不符,已丟棄。"), ["mc.download.network"] = new("The download failed.", "下載失敗。"),
        ["mc.eula"] = new("I accept the Minecraft EULA", "我接受 Minecraft 使用者授權合約"), ["mc.eula.help"] = new("A server will not start until you accept it. Read it at aka.ms/MinecraftEULA.", "接受前伺服器不會啟動。請在 aka.ms/MinecraftEULA 閱讀。"), ["mc.eula.open"] = new("Read the EULA", "閱讀合約"),
        ["mc.memory"] = new("Memory (MB)", "記憶體(MB)"), ["mc.memory.help"] = new("The most memory the server may use, from 512 to 65536.", "伺服器最多可使用的記憶體,512 至 65536。"), ["mc.err.memory"] = new("Use 512 to 65536.", "請使用 512 至 65536。"),
        ["mc.run"] = new("Run", "執行"), ["mc.start"] = new("Start", "啟動"), ["mc.stop"] = new("Stop", "停止"), ["mc.state.Stopped"] = new("Stopped", "已停止"), ["mc.state.Starting"] = new("Starting", "啟動中"), ["mc.state.Running"] = new("Running", "執行中"), ["mc.state.Stopping"] = new("Stopping", "停止中"), ["mc.state.Crashed"] = new("Stopped unexpectedly", "意外停止"),
        ["mc.uptime"] = new("Up for {0}", "已運行 {0}"), ["mc.needEula"] = new("Accept the EULA first.", "請先接受合約。"), ["mc.needJar"] = new("Add a server jar first.", "請先新增伺服器 jar。"), ["mc.needJava"] = new("Java is needed to start a server.", "啟動伺服器需要 Java。"),
        ["mc.console"] = new("Console", "主控台"), ["mc.console.send"] = new("Send", "傳送"), ["mc.console.input"] = new("Command to send to the server", "傳送給伺服器的指令"),
        ["mc.properties"] = new("Server settings", "伺服器設定"), ["mc.properties.help"] = new("These are the common settings in server.properties. Other lines are kept exactly as they are. The server reads them when it starts.", "這些是 server.properties 的常用設定,其他行會原樣保留。伺服器啟動時才讀取。"),
        ["mc.properties.save"] = new("Save settings", "儲存設定"), ["mc.properties.saved"] = new("Settings saved. They apply at the next start.", "設定已儲存。下次啟動時生效。"), ["mc.properties.defaults"] = new("Create the file with defaults", "以預設值建立檔案"),
        ["mc.err.range"] = new("That number is out of range.", "數字超出範圍。"), ["mc.err.number"] = new("Enter a whole number.", "請輸入整數。"), ["mc.err.bool"] = new("Use true or false.", "請使用 true 或 false。"), ["mc.err.choice"] = new("Pick one of the choices.", "請選擇其中一個選項。"), ["mc.err.text"] = new("That text is not allowed.", "不允許該文字。"),
        ["mc.advanced"] = new("All lines", "所有行"), ["mc.advanced.search"] = new("Search settings", "搜尋設定"),
        ["mc.backups"] = new("Backups", "備份"), ["mc.backups.make"] = new("Back up the world now", "立即備份世界"), ["mc.backups.none"] = new("No backups yet.", "尚未有備份。"), ["mc.backups.made"] = new("Backup made: {0}.", "已備份:{0}。"), ["mc.backups.noworld"] = new("There is no world yet. Start the server once first.", "尚未有世界。請先啟動伺服器一次。"),
        ["mc.backups.verify"] = new("Hash matches", "雜湊相符"), ["mc.backups.bad"] = new("Hash does not match", "雜湊不符"), ["mc.backups.restore"] = new("Restore", "還原"), ["mc.backups.delete"] = new("Delete", "刪除"),
        ["mc.backups.restoreAsk"] = new("Restore {0}? The current world is moved aside, not deleted. The server must be stopped.", "還原 {0}?目前的世界會被移開,不會刪除。伺服器必須已停止。"), ["mc.backups.restored"] = new("Restored. The old world is in {0}.", "已還原。舊世界在 {0}。"), ["mc.backups.stopFirst"] = new("Stop the server before restoring.", "請先停止伺服器再還原。"),
        ["mc.cancel"] = new("Cancel", "取消"), ["mc.confirm"] = new("Confirm", "確認"),
        ["mc.folder"] = new("Open the server folder", "開啟伺服器資料夾"),
    };
}
