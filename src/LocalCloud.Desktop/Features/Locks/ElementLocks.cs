using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalCloud.Desktop.Features;

/// <summary>Rules for the identity of a lockable thing. A lock id is short, lowercase and stable.</summary>
public static class ElementLocks
{
    public const int MaxLocks = 200;
    private static readonly Regex IdPattern = new("^[a-z0-9._-]{1,40}$", RegexOptions.Compiled);

    public static bool IsValidId(string? id) => id is not null && IdPattern.IsMatch(id);

    /// <summary>Turns a target such as "tab:home" or "element:Run tests" into a valid, stable id.</summary>
    public static string IdFor(string target)
    {
        var slug = Regex.Replace(target.ToLowerInvariant(), "[^a-z0-9._-]+", "-").Trim('-');
        if (slug.Length is > 0 and <= 40 && target == slug) return slug;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target)))[..6].ToLowerInvariant();
        slug = slug.Length > 32 ? slug[..32] : slug;
        return (slug.Length == 0 ? "x" : slug) + "-" + hash;
    }
}
