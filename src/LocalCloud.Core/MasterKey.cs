using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace LocalCloud.Core;

/// <summary>
/// Encrypts engine secrets at rest. The key is protected for the current Windows user. This is a
/// development safeguard and not a certified key store.
/// </summary>
public sealed class MasterKey
{
    private readonly byte[] _key;

    public MasterKey(string dataFolder)
    {
        Directory.CreateDirectory(dataFolder);
        var file = Path.Combine(dataFolder, "master.key");
        if (File.Exists(file)) { _key = Unprotect(File.ReadAllBytes(file)); return; }
        _key = RandomNumberGenerator.GetBytes(32);
        var temp = file + "." + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(temp, Protect(_key));
        try { File.Move(temp, file); }
        catch (IOException) when (File.Exists(file)) { File.Delete(temp); _key = Unprotect(File.ReadAllBytes(file)); }
    }

    public string Seal(byte[] value, string purpose)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[value.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(nonce, value, cipher, tag, Encoding.UTF8.GetBytes(purpose));
        return Convert.ToBase64String([.. nonce, .. tag, .. cipher]);
    }

    public byte[] Open(string sealedValue, string purpose)
    {
        var data = Convert.FromBase64String(sealedValue);
        var plain = new byte[data.Length - 28];
        using var aes = new AesGcm(_key, 16);
        aes.Decrypt(data.AsSpan(0, 12), data.AsSpan(28), data.AsSpan(12, 16), plain, Encoding.UTF8.GetBytes(purpose));
        return plain;
    }

    private static byte[] Protect(byte[] value) => OperatingSystem.IsWindows() ? ProtectWindows(value) : throw new PlatformNotSupportedException("The engine supports Windows.");
    private static byte[] Unprotect(byte[] value) => OperatingSystem.IsWindows() ? UnprotectWindows(value) : throw new PlatformNotSupportedException("The engine supports Windows.");
    [SupportedOSPlatform("windows")]
    private static byte[] ProtectWindows(byte[] v) => ProtectedData.Protect(v, "material-local-cloud"u8.ToArray(), DataProtectionScope.CurrentUser);
    [SupportedOSPlatform("windows")]
    private static byte[] UnprotectWindows(byte[] v) => ProtectedData.Unprotect(v, "material-local-cloud"u8.ToArray(), DataProtectionScope.CurrentUser);
}
