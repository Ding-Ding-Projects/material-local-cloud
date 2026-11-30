using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace LocalCloud.Machines;

public sealed record WimImage(int Index, string Name, string DisplayName);

/// <summary>Reads the image list from the XML block of an install.wim file without mounting it.</summary>
public static class WimInfo
{
    public static IReadOnlyList<WimImage> Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var header = new byte[208];
        if (stream.Read(header, 0, header.Length) < 124 || Encoding.ASCII.GetString(header, 0, 5) != "MSWIM")
            throw new InvalidDataException("The file is not a Windows image.");
        // The XML data resource header sits at offset 72: 7 bytes of size, 1 byte of flags, 8 bytes of offset, 8 bytes of original size.
        var size = BitConverter.ToInt64([.. header[72..79], 0], 0);
        var offset = BitConverter.ToInt64(header, 80);
        if (size is <= 0 or > 16 << 20 || offset <= 0 || offset + size > stream.Length) throw new InvalidDataException("The image list is missing or unreadable.");
        stream.Seek(offset, SeekOrigin.Begin);
        var xml = new byte[size];
        stream.ReadExactly(xml);
        return Parse(Encoding.Unicode.GetString(xml).TrimStart('﻿'));
    }

    public static IReadOnlyList<WimImage> Parse(string xml)
    {
        var doc = XDocument.Parse(xml);
        return [.. doc.Descendants("IMAGE").Select(i => new WimImage(
            int.Parse(i.Attribute("INDEX")?.Value ?? "0", System.Globalization.CultureInfo.InvariantCulture),
            i.Element("NAME")?.Value ?? "", i.Element("DISPLAYNAME")?.Value ?? i.Element("NAME")?.Value ?? ""))];
    }

    /// <summary>Picks the image for a request: an exact number or name, otherwise the full desktop edition.</summary>
    public static WimImage Choose(IReadOnlyList<WimImage> images, string? edition)
    {
        if (images.Count == 0) throw new InvalidDataException("The media holds no installable image.");
        if (!string.IsNullOrWhiteSpace(edition))
        {
            if (int.TryParse(edition, out var index) && images.FirstOrDefault(i => i.Index == index) is { } byIndex) return byIndex;
            var found = images.FirstOrDefault(i => string.Equals(i.Name, edition, StringComparison.OrdinalIgnoreCase) || string.Equals(i.DisplayName, edition, StringComparison.OrdinalIgnoreCase))
                ?? images.FirstOrDefault(i => i.DisplayName.Contains(edition, StringComparison.OrdinalIgnoreCase));
            return found ?? throw new ArgumentException($"The media has no edition named '{edition}'.");
        }
        return images.FirstOrDefault(i => i.DisplayName.Contains("Desktop Experience", StringComparison.OrdinalIgnoreCase))
            ?? images.FirstOrDefault(i => !i.DisplayName.Contains("Core", StringComparison.OrdinalIgnoreCase) && !i.Name.EndsWith("CORE", StringComparison.OrdinalIgnoreCase))
            ?? images[0];
    }
}

/// <summary>Builds and mounts disc images with the Windows disc-burning API. Nothing needs administrator rights.</summary>
public sealed class IsoTools(IProcessRunner runner)
{
    private const string Bootstrap = """
        param([string]$Source,[string]$Output,[string]$Label,[string]$BootImage,[int]$Systems)
        $ErrorActionPreference='Stop'
        Add-Type -CompilerParameters (New-Object System.CodeDom.Compiler.CompilerParameters -Property @{CompilerOptions='/unsafe'}) -TypeDefinition @'
        public class MlcIso { public unsafe static void Create(string path, object stream, int block, int total) {
          int bytes = 0; byte[] buf = new byte[block]; var ptr = (System.IntPtr)(&bytes);
          var o = System.IO.File.OpenWrite(path); var i = stream as System.Runtime.InteropServices.ComTypes.IStream;
          while (total-- > 0) { i.Read(buf, block, ptr); o.Write(buf, 0, bytes); } o.Flush(); o.Close(); } }
        '@
        $fsi = New-Object -ComObject IMAPI2FS.MsftFileSystemImage
        $fsi.FileSystemsToCreate = $Systems
        if ($Systems -eq 4) { $fsi.UDFRevision = 0x102 }
        $fsi.VolumeName = $Label
        if ($BootImage) {
          $stream = New-Object -ComObject ADODB.Stream; $stream.Type = 1; $stream.Open(); $stream.LoadFromFile($BootImage)
          $boot = New-Object -ComObject IMAPI2FS.BootOptions
          $boot.AssignBootImage($stream); $boot.PlatformId = 0xEF; $boot.Emulation = 0
          $fsi.BootImageOptionsArray = @($boot)
        }
        $fsi.Root.AddTree($Source, $false)
        $result = $fsi.CreateResultImage()
        [MlcIso]::Create($Output, $result.ImageStream, $result.BlockSize, $result.TotalBlocks)
        """;

    private static string PowerShell => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe");

    /// <summary>Builds a small disc from a folder. The result is Joliet, which every Windows version reads.</summary>
    public async Task BuildSeedAsync(string folder, string output, string label, CancellationToken cancel)
    {
        var script = await WriteScript(cancel);
        try { await Require(runner.RunAsync(new ProcessSpec(PowerShell, ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, "-Source", folder, "-Output", output, "-Label", label, "-BootImage", "", "-Systems", "3"]) { Timeout = TimeSpan.FromMinutes(5) }, cancel), "Building the seed disc"); }
        finally { File.Delete(script); }
    }

    /// <summary>
    /// Copies a Windows installation disc with the boot prompt removed. A disc that waits for a key press
    /// cannot start an unattended installation, because nobody is there to press it.
    /// </summary>
    public async Task BuildNoPromptAsync(string sourceIso, string output, CancellationToken cancel)
    {
        var script = await WriteScript(cancel);
        var drive = await MountAsync(sourceIso, cancel);
        try
        {
            var boot = Path.Combine(drive, "efi", "microsoft", "boot", "efisys_noprompt.bin");
            if (!File.Exists(boot)) throw new InvalidDataException("The media has no boot image without a key prompt, so it cannot be installed unattended.");
            var temp = output + ".partial";
            await Require(runner.RunAsync(new ProcessSpec(PowerShell, ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, "-Source", drive, "-Output", temp, "-Label", "MLCMEDIA", "-BootImage", boot, "-Systems", "4"]) { Timeout = TimeSpan.FromMinutes(40) }, cancel), "Preparing the installation media");
            File.Move(temp, output, overwrite: true);
        }
        finally
        {
            await DismountAsync(sourceIso, CancellationToken.None);
            File.Delete(script);
        }
    }

    public async Task<string> MountAsync(string iso, CancellationToken cancel)
    {
        var result = await Require(runner.RunAsync(new ProcessSpec(PowerShell, ["-NoProfile", "-NonInteractive", "-Command",
            "$i = Mount-DiskImage -ImagePath $args[0] -StorageType ISO -PassThru; ($i | Get-Volume).DriveLetter", iso]) { Timeout = TimeSpan.FromMinutes(1) }, cancel), "Opening the disc image");
        var letter = result.Output.Trim();
        if (!Regex.IsMatch(letter, "^[A-Za-z]$")) throw new InvalidOperationException("The disc image did not receive a drive letter.");
        return letter + @":\";
    }

    public Task DismountAsync(string iso, CancellationToken cancel) =>
        runner.RunAsync(new ProcessSpec(PowerShell, ["-NoProfile", "-NonInteractive", "-Command", "Dismount-DiskImage -ImagePath $args[0] | Out-Null", iso]) { Timeout = TimeSpan.FromMinutes(1) }, cancel);

    /// <summary>The image list of the media, read from its install image.</summary>
    public async Task<IReadOnlyList<WimImage>> ListImagesAsync(string iso, CancellationToken cancel)
    {
        var drive = await MountAsync(iso, cancel);
        try
        {
            var wim = Path.Combine(drive, "sources", "install.wim");
            if (!File.Exists(wim)) throw new InvalidDataException("The media has no install.wim; only standard Windows media is supported.");
            return WimInfo.Read(wim);
        }
        finally { await DismountAsync(iso, CancellationToken.None); }
    }

    private static async Task<string> WriteScript(CancellationToken cancel)
    {
        var path = Path.Combine(Path.GetTempPath(), "mlc-iso-" + Guid.NewGuid().ToString("N") + ".ps1");
        await File.WriteAllTextAsync(path, Bootstrap, new UTF8Encoding(true), cancel);
        return path;
    }

    private static async Task<ProcessResult> Require(Task<ProcessResult> call, string what)
    {
        var result = await call;
        if (!result.Ok) throw new MachineUnavailableException($"{what} failed: {(result.Output + " " + result.Error).Trim()[..Math.Min(400, (result.Output + " " + result.Error).Trim().Length)]}");
        return result;
    }
}
