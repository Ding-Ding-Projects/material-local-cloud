using System.Diagnostics;
using System.Text.Json;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features;

/// <summary>The local ticket desk. Tickets advance on a timer; the resolution only opens a folder and never deletes anything. Nothing touches the network.</summary>
[FeatureAttach(90)]
public static class SupportDeskFeature
{
    public static SupportTicketStore Store { get; private set; } = new(null);

    public static void Attach(PageContext context)
    {
        var test = Environment.GetCommandLineArgs().Any(a => a is "--probe" or "--shots");
        Store = new SupportTicketStore(test ? Path.Combine(context.Settings.Folder, "tickets.json") : SupportTicketStore.DefaultPath);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) => Store.Tick();
        timer.Start();
        PaletteRegistry.Add("cmd.help.tickets", "support.cmd", "palette.group.command", 0xe8fd, () => context.Open("support-desk"));
        PaletteRegistry.Add("cmd.help.ladder", "ladder.cmd", "palette.group.command", 0xe8fd, () => context.Open("unlock-ladder"));
    }

    public static string FolderToOpen => FeaturePaths.DataDirectory;

    /// <summary>Opens the folder in the platform file manager. Returns false when it could not be started. Deletes nothing.</summary>
    public static bool OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Tickets as JSON, never including anything about credentials.</summary>
    public static string Export(IEnumerable<SupportTicket> tickets) => JsonSerializer.Serialize(tickets, new JsonSerializerOptions { WriteIndented = true });
}
