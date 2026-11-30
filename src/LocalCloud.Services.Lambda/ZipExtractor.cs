using System.IO.Compression;
using LocalCloud.Core;

namespace LocalCloud.Services.Lambda;

/// <summary>Unpacks deployment packages and layers. Entries cannot leave the target folder and the size is bounded.</summary>
public static class ZipExtractor
{
    public const long MaxUnzipped = 262_144_000;
    public const int MaxEntries = 20_000;
    private const long MaxRatio = 1000;

    /// <summary>Checks that a package is a valid archive within the limits, without writing anything.</summary>
    public static void Validate(Stream zip)
    {
        using var archive = Open(zip);
        Walk(archive, null);
    }

    /// <summary>Extracts into a new folder next to the target and renames it, so a half unpacked package never appears.</summary>
    public static void ExtractTo(Stream zip, string target)
    {
        if (Directory.Exists(target)) return;
        var temp = target + ".part-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(temp);
        try
        {
            using var archive = Open(zip);
            Walk(archive, temp);
            foreach (var file in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.ReadOnly);
            try { Directory.Move(temp, target); }
            catch (IOException) when (Directory.Exists(target)) { DeleteTree(temp); }
        }
        catch
        {
            DeleteTree(temp);
            throw;
        }
    }

    private static ZipArchive Open(Stream zip)
    {
        try { return new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true); }
        catch (InvalidDataException) { throw new AwsException("InvalidParameterValueException", "Could not unzip uploaded file. Please check your file, then try to upload again."); }
    }

    private static void Walk(ZipArchive archive, string? target)
    {
        if (archive.Entries.Count > MaxEntries) throw new AwsException("InvalidParameterValueException", "The deployment package has too many files.");
        long total = 0;
        var root = target is null ? null : Path.GetFullPath(target) + Path.DirectorySeparatorChar;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.Length == 0 || name.StartsWith('/') || name.Split('/').Contains("..") || name.Contains(':'))
                throw new AwsException("InvalidParameterValueException", "The deployment package contains an unsafe path.");
            if (entry.Length > 0 && entry.CompressedLength > 0 && entry.Length / entry.CompressedLength > MaxRatio && entry.Length > 1_000_000)
                throw new AwsException("InvalidParameterValueException", "The deployment package compresses implausibly well.");
            if (name.EndsWith('/'))
            {
                if (root is not null) Directory.CreateDirectory(SafeJoin(root, name));
                continue;
            }
            if (root is null) { total += entry.Length; if (total > MaxUnzipped) throw TooLarge(); continue; }
            var path = SafeJoin(root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input = entry.Open();
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[81920];
            int count;
            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += count;
                if (total > MaxUnzipped) throw TooLarge();
                output.Write(buffer, 0, count);
            }
        }
    }

    private static string SafeJoin(string root, string name)
    {
        var path = Path.GetFullPath(Path.Combine(root, name));
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? path : throw new AwsException("InvalidParameterValueException", "The deployment package contains an unsafe path.");
    }

    private static AwsException TooLarge() => new("InvalidParameterValueException", "Unzipped size must be smaller than 262144000 bytes.");

    /// <summary>Deletes a folder tree whose files may be marked read-only.</summary>
    public static void DeleteTree(string path)
    {
        if (!Directory.Exists(path)) return;
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            try { File.SetAttributes(file, FileAttributes.Normal); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        try { Directory.Delete(path, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
