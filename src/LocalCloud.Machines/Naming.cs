using System.Security.Cryptography;
using System.Text;

namespace LocalCloud.Machines;

/// <summary>Every name this host creates on a hypervisor begins with <see cref="Prefix"/>.</summary>
public static class Naming
{
    public const string Prefix = "mlc-";

    public static string Machine(string id) => Prefix + Sanitize(id);
    public static string Disk(string id) => Prefix + Sanitize(id);

    public static bool IsOwnedName(string name) => name.StartsWith(Prefix, StringComparison.Ordinal);

    public static string Sanitize(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64) throw new ArgumentException("An identifier must be 1 to 64 characters.", nameof(id));
        var text = new StringBuilder(id.Length);
        foreach (var c in id) text.Append(char.IsAsciiLetterOrDigit(c) || c == '-' ? c : '_');
        return text.ToString();
    }

    /// <summary>A stable id for a private segment, such as the hypervisor's segment identifier.</summary>
    public static string SegmentId(string networkId) => Prefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(networkId)))[..12].ToLowerInvariant();

    /// <summary>A guest computer name: letters and digits, at most 15 characters, never starts with a digit only.</summary>
    public static string ComputerName(string id)
    {
        var raw = new string(id.Where(char.IsAsciiLetterOrDigit).ToArray());
        if (raw.Length == 0) raw = "host";
        var name = ("MLC" + raw);
        return (name.Length > 15 ? name[..15] : name).ToUpperInvariant();
    }

    public static string NewPassword()
    {
        const string upper = "ABCDEFGHJKLMNPQRSTUVWXYZ", lower = "abcdefghijkmnopqrstuvwxyz", digits = "23456789", all = upper + lower + digits;
        var chars = new List<char> { Pick(upper), Pick(lower), Pick(digits) };
        for (var i = 0; i < 21; i++) chars.Add(Pick(all));
        return new string(chars.OrderBy(_ => RandomNumberGenerator.GetInt32(1 << 20)).ToArray());
    }

    private static char Pick(string set) => set[RandomNumberGenerator.GetInt32(set.Length)];
}
