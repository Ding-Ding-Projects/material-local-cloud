using System.Security.Cryptography;
using System.Text;

namespace LocalCloud.Client.Guard;

/// <summary>
/// Autosaved drafts for pages: <c>Save</c>, <c>Load</c>, <c>Clear</c>. Each draft is sealed for the current Windows user,
/// replaced atomically and bounded in size and count. A draft that cannot be read is set aside, never fatal.
/// </summary>
public sealed class DraftStore
{
    public const int MaxDraftBytes = 1024 * 1024;
    public const int MaxDrafts = 200;
    public const long MaxTotalBytes = 64L * 1024 * 1024;
    private const int MaxSetAside = 20;
    private static readonly byte[] Purpose = "MaterialLocalCloud.Drafts.v1"u8.ToArray();
    private readonly string _folder;
    private readonly Func<byte[], byte[]> _seal;
    private readonly Func<byte[], byte[]> _unseal;
    private readonly object _gate = new();

    public DraftStore(string folder) : this(folder, Seal, Unseal) { }

    /// <summary>Test seam for platforms without DPAPI.</summary>
    internal DraftStore(string folder, Func<byte[], byte[]> seal, Func<byte[], byte[]> unseal)
    {
        _folder = Directory.CreateDirectory(folder).FullName;
        _seal = seal; _unseal = unseal;
    }

    public string Folder => _folder;

    private static byte[] Seal(byte[] plain) => ProtectedData.Protect(plain, Purpose, DataProtectionScope.CurrentUser);
    private static byte[] Unseal(byte[] sealedBytes) => ProtectedData.Unprotect(sealedBytes, Purpose, DataProtectionScope.CurrentUser);

    private string PathFor(string key) => Path.Combine(_folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".draft");

    /// <summary>Returns false when the draft is too large; nothing is written then.</summary>
    public bool Save(string key, string text)
    {
        var plain = Encoding.UTF8.GetBytes(key + "\n" + text);
        if (plain.Length > MaxDraftBytes) return false;
        lock (_gate)
        {
            var path = PathFor(key);
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, _seal(plain));
            File.Move(temp, path, true);
            Trim();
        }
        return true;
    }

    public string? Load(string key)
    {
        lock (_gate)
        {
            var path = PathFor(key);
            if (!File.Exists(path)) return null;
            try
            {
                var plain = Encoding.UTF8.GetString(_unseal(File.ReadAllBytes(path)));
                var split = plain.IndexOf('\n');
                if (split < 0 || plain[..split] != key) throw new CryptographicException("The draft does not belong to this key.");
                return plain[(split + 1)..];
            }
            catch (Exception e) when (e is CryptographicException or IOException or ArgumentException or UnauthorizedAccessException)
            {
                SetAside(path);
                return null;
            }
        }
    }

    public void Clear(string key)
    {
        lock (_gate) GuardFiles.Delete(PathFor(key));
    }

    public IReadOnlyList<string> SetAsideFiles => Directory.GetFiles(_folder, "*.corrupt-*");

    private void SetAside(string path)
    {
        try
        {
            File.Move(path, path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff"), true);
            foreach (var old in Directory.GetFiles(_folder, "*.corrupt-*").OrderBy(f => f, StringComparer.Ordinal).SkipLast(MaxSetAside)) GuardFiles.Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { GuardFiles.Delete(path); }
    }

    private void Trim()
    {
        var files = new DirectoryInfo(_folder).GetFiles("*.draft").OrderBy(f => f.LastWriteTimeUtc).ToList();
        var total = files.Sum(f => f.Length);
        while (files.Count > 0 && (files.Count > MaxDrafts || total > MaxTotalBytes))
        {
            total -= files[0].Length;
            GuardFiles.Delete(files[0].FullName);
            files.RemoveAt(0);
        }
    }
}
