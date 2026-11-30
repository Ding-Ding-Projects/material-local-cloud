using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.VirtualDisks;

internal static class VirtualDisksStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["vd.title"] = new("Virtual disks", "虛擬磁碟"),
        ["vd.help"] = new("Look inside VHD, VHDX and ISO files, create new VHD and VHDX files, and attach or detach them with Windows. Attaching asks Windows for permission; deleting needs two keys and a slider.", "檢視 VHD、VHDX 和 ISO 檔案，建立新的 VHD 和 VHDX，並透過 Windows 掛載或卸載。掛載時 Windows 會要求權限；刪除需要兩把鑰匙和滑桿確認。", "A whole disk in one file, handled with oven gloves."),
        ["vd.elevation"] = new("Attaching and detaching need administrator rights. This app asks Windows to show its own permission prompt and never answers it for you. If you cancel, nothing changes.", "掛載和卸載需要管理員權限。本應用程式會請 Windows 顯示它自己的權限提示，絕不會代你回答。取消的話不會有任何改動。"),
        ["vd.path"] = new("Disk file", "磁碟檔案"), ["vd.browse"] = new("Browse", "瀏覽"), ["vd.inspect"] = new("Inspect", "檢視"), ["vd.info"] = new("What the file says", "檔案內容"),
        ["vd.kind"] = new("Type: {0}", "類型：{0}"), ["vd.file"] = new("Size on disk: {0}", "磁碟佔用：{0}"), ["vd.virtual"] = new("Virtual size: {0}", "虛擬大小：{0}"), ["vd.detail"] = new("Detail: {0}", "詳情：{0}"), ["vd.attached"] = new("Attached: {0}", "已掛載：{0}"),
        ["vd.yes"] = new("yes", "是"), ["vd.no"] = new("no", "否"), ["vd.unknown"] = new("unknown", "未知"),
        ["vd.error.missing"] = new("That file does not exist.", "該檔案不存在。"), ["vd.error.unrecognised"] = new("This is not a recognised VHD, VHDX or ISO file.", "這不是可識別的 VHD、VHDX 或 ISO 檔案。"), ["vd.error.other"] = new("Could not read the file: {0}", "無法讀取檔案：{0}"),
        ["vd.readOnly"] = new("Attach read-only", "以唯讀掛載"), ["vd.attach"] = new("Attach", "掛載"), ["vd.detach"] = new("Detach", "卸載"), ["vd.waiting"] = new("Waiting for the Windows permission prompt...", "正在等候 Windows 權限提示..."),
        ["vd.cancelledPrompt"] = new("The permission prompt was cancelled or could not be shown. Nothing changed.", "權限提示已取消或無法顯示。沒有任何改動。"), ["vd.attachedOk"] = new("Attached.", "已掛載。"), ["vd.detachedOk"] = new("Detached.", "已卸載。"), ["vd.failedCode"] = new("Windows reported exit code {0}. Check the Attached line above for the real state.", "Windows 回報結束代碼 {0}。請以上方的已掛載狀態為準。"),
        ["vd.delete"] = new("Delete file", "刪除檔案"), ["vd.deleteRefused"] = new("Only a readable disk file can be deleted here.", "這裡只能刪除可讀取的磁碟檔案。"), ["vd.deleteAttached"] = new("Detach the disk first, or its state could not be read.", "請先卸載磁碟，或無法讀取其狀態。"),
        ["vd.deleteTitle"] = new("Delete {0}", "刪除 {0}"), ["vd.deleteWarn"] = new("This permanently removes the disk file and everything stored in it. It cannot be undone.", "這會永久移除磁碟檔案及其中所有內容，無法復原。"), ["vd.deleted"] = new("The file was deleted.", "檔案已刪除。"), ["vd.kept"] = new("Nothing was deleted.", "沒有刪除任何東西。"),
        ["vd.createTitle"] = new("Create a disk", "建立磁碟"), ["vd.newPath"] = new("New file (.vhd or .vhdx)", "新檔案（.vhd 或 .vhdx）"), ["vd.size"] = new("Size in GB", "大小（GB）"), ["vd.dynamic"] = new("Dynamic (grows as used)", "動態（隨使用增長）"), ["vd.create"] = new("Create", "建立"),
        ["vd.badSize"] = new("Enter a size in GB, for example 10.", "請輸入以 GB 為單位的大小，例如 10。"), ["vd.created"] = new("Created {0}", "已建立 {0}"), ["vd.createFailed"] = new("Windows could not create the disk: {0}", "Windows 無法建立磁碟：{0}"),
        ["vd.create.kind"] = new("Choose a .vhd or .vhdx file name.", "請選擇 .vhd 或 .vhdx 檔名。"), ["vd.create.path"] = new("Use a full path on a local drive.", "請使用本機磁碟機的完整路徑。"), ["vd.create.extension"] = new("The extension does not match the disk type.", "副檔名與磁碟類型不符。"),
        ["vd.create.exists"] = new("A file with that name already exists; it will not be overwritten.", "已有同名檔案，不會覆蓋。"), ["vd.create.size"] = new("That size is out of range (3 MB up to 2040 GB for VHD, 64 TB for VHDX).", "大小超出範圍（VHD 為 3 MB 至 2040 GB，VHDX 最大 64 TB）。"),
        ["vd.create.alignment"] = new("A VHD size must be a multiple of 512 bytes.", "VHD 大小必須是 512 位元組的倍數。"), ["vd.create.space"] = new("There is not enough free space for a fixed-size disk.", "可用空間不足以建立固定大小的磁碟。"),
    };
}
