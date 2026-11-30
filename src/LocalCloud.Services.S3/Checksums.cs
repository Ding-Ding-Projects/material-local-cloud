using System.Security.Cryptography;

namespace LocalCloud.Services.S3;

/// <summary>Incremental checksum used for the S3 additional-checksum headers and trailers.</summary>
internal abstract class Checksum
{
    public static readonly string[] Algorithms = ["crc32", "crc32c", "crc64nvme", "sha1", "sha256"];

    public abstract void Append(ReadOnlySpan<byte> data);
    public abstract byte[] Finish();

    public static Checksum Create(string algorithm) => algorithm switch
    {
        "crc32" => new Crc32(0xEDB88320),
        "crc32c" => new Crc32(0x82F63B78),
        "crc64nvme" => new Crc64(0x9A6C9329AC4BC9B5),
        "sha1" => new Hash(HashAlgorithmName.SHA1),
        "sha256" => new Hash(HashAlgorithmName.SHA256),
        _ => throw new ArgumentException("Unknown checksum algorithm.", nameof(algorithm)),
    };

    public static string Of(string algorithm, ReadOnlySpan<byte> data)
    {
        var c = Create(algorithm);
        c.Append(data);
        return Convert.ToBase64String(c.Finish());
    }

    /// <summary>Length in bytes of the raw checksum.</summary>
    public static int Size(string algorithm) => algorithm switch { "crc32" or "crc32c" => 4, "crc64nvme" => 8, "sha1" => 20, _ => 32 };

    /// <summary>Whether a multipart upload with this algorithm defaults to a full-object checksum.</summary>
    public static bool FullObjectByDefault(string algorithm) => algorithm == "crc64nvme";

    private sealed class Hash(HashAlgorithmName name) : Checksum
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(name);
        public override void Append(ReadOnlySpan<byte> data) => _hash.AppendData(data);
        public override byte[] Finish() => _hash.GetHashAndReset();
    }

    private sealed class Crc32 : Checksum
    {
        private readonly uint[] _table = new uint[256];
        private uint _value = 0xFFFFFFFF;

        public Crc32(uint polynomial)
        {
            for (uint i = 0; i < 256; i++)
            {
                var v = i;
                for (var k = 0; k < 8; k++) v = (v & 1) != 0 ? (v >> 1) ^ polynomial : v >> 1;
                _table[i] = v;
            }
        }

        public override void Append(ReadOnlySpan<byte> data)
        {
            var v = _value;
            foreach (var b in data) v = _table[(v ^ b) & 0xFF] ^ (v >> 8);
            _value = v;
        }

        public override byte[] Finish()
        {
            var v = ~_value;
            return [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
        }
    }

    private sealed class Crc64 : Checksum
    {
        private readonly ulong[] _table = new ulong[256];
        private ulong _value = ulong.MaxValue;

        public Crc64(ulong polynomial)
        {
            for (ulong i = 0; i < 256; i++)
            {
                var v = i;
                for (var k = 0; k < 8; k++) v = (v & 1) != 0 ? (v >> 1) ^ polynomial : v >> 1;
                _table[i] = v;
            }
        }

        public override void Append(ReadOnlySpan<byte> data)
        {
            var v = _value;
            foreach (var b in data) v = _table[(int)((v ^ b) & 0xFF)] ^ (v >> 8);
            _value = v;
        }

        public override byte[] Finish()
        {
            var v = ~_value;
            var result = new byte[8];
            for (var i = 0; i < 8; i++) result[i] = (byte)(v >> (56 - 8 * i));
            return result;
        }
    }
}
