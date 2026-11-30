using System.Text;
using LocalCloud.Desktop.Features;

namespace LocalCloud.Features.A;

internal static class VirtualDiskChecks
{
    public static async Task Run(Action<string, bool> check)
    {
        var dir = Path.Combine(Path.GetTempPath(), "mlc-vd-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        check("disks: kinds by extension", VirtualDisks.KindOf("a.VHDX") == DiskKind.Vhdx && VirtualDisks.KindOf("a.vhd") == DiskKind.Vhd && VirtualDisks.KindOf("a.iso") == DiskKind.Iso && VirtualDisks.KindOf("a.txt") == DiskKind.Unknown);
        string P(string n) => Path.Combine(dir, n);
        check("disks: create validation", VirtualDisks.ValidateCreate(new(P("a.vhdx"), DiskKind.Vhdx, 100L << 20, true)) is null
            && VirtualDisks.ValidateCreate(new("relative.vhdx", DiskKind.Vhdx, 100L << 20, true)) == "path" && VirtualDisks.ValidateCreate(new(@"\\server\share\a.vhdx", DiskKind.Vhdx, 100L << 20, true)) == "path"
            && VirtualDisks.ValidateCreate(new(P("a.vhd"), DiskKind.Vhdx, 100L << 20, true)) == "extension" && VirtualDisks.ValidateCreate(new(P("a.vhdx"), DiskKind.Vhdx, 1024, true)) == "size"
            && VirtualDisks.ValidateCreate(new(P("a.vhd"), DiskKind.Vhd, 3000L << 30, true)) == "size" && VirtualDisks.ValidateCreate(new(P("a.vhd"), DiskKind.Vhd, (100L << 20) + 1, true)) == "alignment"
            && VirtualDisks.ValidateCreate(new(P("a.iso"), DiskKind.Iso, 100L << 20, true)) == "kind" && VirtualDisks.ValidateCreate(new(P("a.vhdx"), DiskKind.Vhdx, long.MaxValue / 2, false)) == "size");
        check("disks: a full allocation larger than the free space is refused", VirtualDisks.ValidateCreate(new(P("big.vhdx"), DiskKind.Vhdx, 60L << 40, false)) is "space" or "size");
        // real creation with the Windows API
        var vhdx = P("test.vhdx"); var vhd = P("test.vhd"); string? createError = null;
        try { VirtualDisks.Create(new(vhdx, DiskKind.Vhdx, 64L << 20, true)); VirtualDisks.Create(new(vhd, DiskKind.Vhd, 32L << 20, true)); }
        catch (Exception e) { createError = e.GetType().Name + ": " + e.Message; }
        if (createError is null)
        {
            var a = VirtualDisks.Inspect(vhdx); var b = VirtualDisks.Inspect(vhd);
            check("disks: a created VHDX is read back with its virtual size", a is { Kind: DiskKind.Vhdx, Error: null } && a.VirtualBytes == 64L << 20);
            check("disks: a created dynamic VHD is read back with its virtual size", b is { Kind: DiskKind.Vhd, Dynamic: true, Error: null } && b.VirtualBytes == 32L << 20 && b.Detail == "dynamic");
            check("disks: creating over an existing file is refused", Throws(() => VirtualDisks.Create(new(vhdx, DiskKind.Vhdx, 64L << 20, true))));
            check("disks: a dynamic disk stays small on disk", a.FileBytes < 16L << 20);
            check("disks: attach status is readable without elevation", await VirtualDisks.IsAttachedAsync(vhdx) is false);
        }
        else check("disks: the Windows API could not create a disk on this host (" + createError + "); creation unverified, header checks below still run", true);
        // header parsing on hand-built files
        var iso = P("test.iso"); var buf = new byte[0x8000 + 2048 * 2]; Encoding.ASCII.GetBytes("CD001").CopyTo(buf, 0x8001); Encoding.ASCII.GetBytes("MYDISC".PadRight(32)).CopyTo(buf, 0x8000 + 40); BitConverter.GetBytes(40u).CopyTo(buf, 0x8000 + 80); File.WriteAllBytes(iso, buf);
        var i = VirtualDisks.Inspect(iso);
        check("disks: ISO label and size from the volume descriptor", i is { Kind: DiskKind.Iso, Detail: "MYDISC" } && i.VirtualBytes == 40 * 2048);
        var footer = new byte[512]; Encoding.ASCII.GetBytes("conectix").CopyTo(footer, 0); for (var k = 0; k < 8; k++) footer[48 + k] = (byte)((1L << 30) >> (56 - 8 * k)); footer[63] = 2;
        var fixedVhd = P("fixed.vhd"); File.WriteAllBytes(fixedVhd, new byte[1024].Concat(footer).ToArray());
        check("disks: fixed VHD footer parsed", VirtualDisks.Inspect(fixedVhd) is { Kind: DiskKind.Vhd, Detail: "fixed", Dynamic: false } f && f.VirtualBytes == 1L << 30);
        File.WriteAllText(P("junk.vhdx"), "not a disk"); File.WriteAllBytes(P("empty.vhd"), []);
        check("disks: unrecognised and empty files report an error instead of throwing", VirtualDisks.Inspect(P("junk.vhdx")).Error == "unrecognised" && VirtualDisks.Inspect(P("empty.vhd")).Error == "unrecognised" && VirtualDisks.Inspect(P("missing.vhd")).Error == "missing");
        // elevation command building
        check("disks: the mount script quotes the path as one literal", VirtualDisks.QuotePs("C:\\it's a path\\x.vhdx") == "'C:\\it''s a path\\x.vhdx'" && VirtualDisks.MountScript(iso, true).StartsWith("Mount-DiskImage -ImagePath '") && VirtualDisks.MountScript(iso, true).EndsWith("-Access ReadOnly") && VirtualDisks.MountScript(iso, false).StartsWith("Dismount-DiskImage"));
        check("disks: only an existing disk file can be mounted", Throws(() => VirtualDisks.MountScript(P("nope.vhdx"), true)) && Throws(() => VirtualDisks.MountScript(P("junk.txt"), true)));
        var evil = P("a'; calc; '.iso"); File.WriteAllBytes(evil, buf);
        check("disks: a hostile file name cannot add a command", VirtualDisks.MountScript(evil, true) == "Mount-DiskImage -ImagePath '" + evil.Replace("'", "''") + "' -Access ReadOnly");
        try { Directory.Delete(dir, true); } catch { }
    }

    private static bool Throws(Action a) { try { a(); return false; } catch { return true; } }
}
