using System.Security.Cryptography;
using LocalCloud.Core;

namespace LocalCloud.Services.S3;

/// <summary>
/// AES-256 in counter mode with an 8 byte random nonce written at the start of every stored blob. Counter mode keeps range reads
/// cheap: any byte offset can be decrypted without reading what comes before it.
/// </summary>
internal static class BlobCipher
{
    public const int HeaderSize = 8;

    /// <summary>XORs the keystream for plaintext bytes starting at <paramref name="offset"/> into <paramref name="data"/>.</summary>
    public static void Apply(Aes aes, ReadOnlySpan<byte> nonce, long offset, Span<byte> data)
    {
        if (data.IsEmpty) return;
        var block = offset / 16;
        var skip = (int)(offset % 16);
        var blocks = (skip + data.Length + 15) / 16;
        var counters = new byte[blocks * 16];
        for (var i = 0; i < blocks; i++)
        {
            nonce.CopyTo(counters.AsSpan(i * 16, 8));
            System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(counters.AsSpan(i * 16 + 8, 8), block + i);
        }
        var stream = new byte[counters.Length];
        aes.EncryptEcb(counters, stream, PaddingMode.None);
        for (var i = 0; i < data.Length; i++) data[i] ^= stream[skip + i];
    }
}

/// <summary>Turns a plaintext stream into nonce plus ciphertext while measuring the plaintext, so checksums and ETags describe what the client sent.</summary>
internal sealed class EncryptingStream : Stream
{
    private readonly Stream _inner;
    private readonly Aes _aes = Aes.Create();
    private readonly byte[] _nonce = RandomNumberGenerator.GetBytes(BlobCipher.HeaderSize);
    private readonly Action<ReadOnlyMemory<byte>>? _observe;
    private readonly IncrementalHash _sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly IncrementalHash _md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
    private int _header;
    private long _offset;

    public EncryptingStream(Stream inner, byte[] key, Action<ReadOnlyMemory<byte>>? observe)
    {
        _inner = inner;
        _aes.Key = key;
        _observe = observe;
    }

    public long PlainLength => _offset;
    public byte[] Sha256 { get; private set; } = [];
    public string Md5 { get; private set; } = "";

    public void Finish()
    {
        Sha256 = _sha.GetHashAndReset();
        Md5 = Convert.ToHexStringLower(_md5.GetHashAndReset());
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
    {
        if (_header < _nonce.Length)
        {
            var take = Math.Min(buffer.Length, _nonce.Length - _header);
            _nonce.AsSpan(_header, take).CopyTo(buffer.Span);
            _header += take;
            return take;
        }
        var count = await _inner.ReadAsync(buffer, cancel);
        if (count == 0) return 0;
        var span = buffer.Span[..count];
        _sha.AppendData(span);
        _md5.AppendData(span);
        _observe?.Invoke(buffer[..count]);
        BlobCipher.Apply(_aes, _nonce, _offset, span);
        _offset += count;
        return count;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => ReadAsync(buffer.AsMemory(offset, count), cancel).AsTask();
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _aes.Dispose(); _sha.Dispose(); _md5.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>Reads the plaintext of an encrypted blob file, with seeking.</summary>
internal sealed class DecryptingStream : Stream
{
    private readonly FileStream _file;
    private readonly Aes _aes = Aes.Create();
    private readonly byte[] _nonce = new byte[BlobCipher.HeaderSize];
    private long _position;

    public DecryptingStream(FileStream file, byte[] key)
    {
        _file = file;
        file.ReadExactly(_nonce);
        _aes.Key = key;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
    {
        _file.Position = BlobCipher.HeaderSize + _position;
        var count = await _file.ReadAsync(buffer, cancel);
        if (count > 0)
        {
            BlobCipher.Apply(_aes, _nonce, _position, buffer.Span[..count]);
            _position += count;
        }
        return count;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => ReadAsync(buffer.AsMemory(offset, count), cancel).AsTask();
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _file.Length - BlobCipher.HeaderSize;
    public override long Position { get => _position; set => _position = value; }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin)
    {
        _position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _position + offset, _ => Length + offset };
        return _position;
    }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _aes.Dispose(); _file.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>A stored, encrypted blob: its id, plaintext measurements and the wrapped data key.</summary>
internal sealed record Stored(string Id, long Length, string Md5, byte[] Sha256, string Dek);

public sealed partial class S3Service
{
    private const string SealPurpose = "s3-sse-data-key";

    private static Dictionary<string, string> KmsContext(string bucket, string key) => new() { ["aws:s3:arn"] = ObjectArn(bucket, key) };

    private string WrapKey(AwsContext c, Bucket bucket, string key, string? kmsArn, byte[] dek)
    {
        if (kmsArn is null) return "s:" + _engine.Keys.Seal(dek, SealPurpose);
        var keys = _engine.KeyService ?? throw S3Errors.Make("NotImplemented", "Server-side encryption with aws:kms needs the key management service, which is not available in this engine.", 501);
        try { return "k:" + Convert.ToBase64String(keys.Encrypt(c.Principal, bucket.Account, bucket.Region, kmsArn, dek, KmsContext(bucket.Name, key), out _)); }
        catch (AwsException e) { throw FromKms(e); }
    }

    private byte[] UnwrapKey(Principal who, Bucket bucket, string key, string wrapped)
    {
        if (wrapped.StartsWith("s:", StringComparison.Ordinal)) return _engine.Keys.Open(wrapped[2..], SealPurpose);
        var keys = _engine.KeyService ?? throw S3Errors.Make("NotImplemented", "The object is encrypted with aws:kms and the key management service is not available in this engine.", 501);
        try { return keys.Decrypt(who, bucket.Account, bucket.Region, Convert.FromBase64String(wrapped[2..]), KmsContext(bucket.Name, key)); }
        catch (AwsException e) { throw FromKms(e); }
    }

    /// <summary>Reports a key service refusal the way S3 does: access problems are 403, other key problems are 400 KMS errors.</summary>
    private static AwsException FromKms(AwsException e) =>
        e.Code.StartsWith("AccessDenied", StringComparison.Ordinal)
            ? S3Errors.Denied("User is not authorized to use the KMS key for this object.")
            : S3Errors.Make("KMS." + e.Code.Replace("Exception", "", StringComparison.Ordinal), e.Message, 400);

    /// <summary>Encrypts a plaintext stream into a new blob under a fresh data key. Nothing is stored when the stream fails.</summary>
    private async Task<Stored> StoreAsync(AwsContext c, Bucket bucket, string key, string? kmsArn, Stream plain, long? limit, Action<ReadOnlyMemory<byte>>? observe)
    {
        var dek = RandomNumberGenerator.GetBytes(32);
        var wrapped = WrapKey(c, bucket, key, kmsArn, dek);
        await using var encrypting = new EncryptingStream(plain, dek, observe);
        var blob = await _blobs.AddAsync(encrypting, limit + BlobCipher.HeaderSize, null, c.Cancel);
        encrypting.Finish();
        CryptographicOperations.ZeroMemory(dek);
        return new Stored(blob.Id, encrypting.PlainLength, encrypting.Md5, encrypting.Sha256, wrapped);
    }

    /// <summary>Opens the plaintext of an object range. Data keys are unwrapped first, so a refused key fails before any response byte is written.</summary>
    private SegmentStream OpenObject(Principal who, Bucket bucket, string key, IReadOnlyList<Segment> segments, long start, long length)
    {
        var keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var wrapped in segments.Select(s => s.Dek).Where(d => d is not null).Distinct())
            keys[wrapped!] = UnwrapKey(who, bucket, key, wrapped!);
        return new SegmentStream(s =>
        {
            var file = _blobs.Open(s.Id);
            return s.Dek is null ? file : new DecryptingStream(file, keys[s.Dek]);
        }, segments, start, length);
    }
}
