using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LocalCloud.Core;

/// <summary>
/// Decodes the aws-chunked body encoding. Signed chunks are verified one by one; unsigned trailers are
/// collected so the service can check the checksum they carry.
/// </summary>
public sealed class AwsChunkedStream(Stream inner, Signature? signature, string? secret, bool signedChunks) : Stream
{
    private const int MaxLine = 16 * 1024;
    private const int MaxChunk = 64 * 1024 * 1024;
    private readonly BufferedStream _inner = new(inner, 64 * 1024);
    private byte[] _chunk = [];
    private int _position;
    private bool _finished;
    private string _previous = signature?.Value ?? "";

    public Dictionary<string, string> Trailers { get; } = new(StringComparer.OrdinalIgnoreCase);

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
    {
        if (buffer.Length == 0) return 0;
        while (_position >= _chunk.Length)
        {
            if (_finished) return 0;
            await NextAsync(cancel);
        }
        var count = Math.Min(buffer.Length, _chunk.Length - _position);
        _chunk.AsMemory(_position, count).CopyTo(buffer);
        _position += count;
        return count;
    }

    private async Task NextAsync(CancellationToken cancel)
    {
        var line = await LineAsync(cancel);
        var parts = line.Split(';', 2);
        if (!int.TryParse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var size) || size is < 0 or > MaxChunk)
            throw new AwsException("InvalidChunkSizeError", "A chunk has an invalid size.");
        _position = 0;
        // A header can claim a huge chunk and then send nothing, so memory is taken only as the bytes actually arrive.
        var data = new MemoryStream(Math.Min(size, 64 * 1024));
        var piece = new byte[Math.Min(Math.Max(size, 1), 64 * 1024)];
        while (data.Length < size)
        {
            var read = await _inner.ReadAsync(piece.AsMemory(0, (int)Math.Min(piece.Length, size - data.Length)), cancel);
            if (read == 0) throw new AwsException("IncompleteBody", "The body ended before the declared length.");
            data.Write(piece, 0, read);
        }
        _chunk = data.ToArray();
        if (signedChunks)
        {
            var given = parts.Length == 2 && parts[1].StartsWith("chunk-signature=", StringComparison.Ordinal) ? parts[1][16..] : "";
            var s = signature!;
            var toSign = string.Join('\n', "AWS4-HMAC-SHA256-PAYLOAD", s.AmzDate, s.Scope, _previous, SigV4.EmptyHash, SigV4.Hex(SHA256.HashData(_chunk)));
            var expected = SigV4.Hex(HMACSHA256.HashData(SigV4.Key(secret!, s.Date, s.Region, s.Service), Encoding.UTF8.GetBytes(toSign)));
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(given)))
                throw new AwsException("SignatureDoesNotMatch", "A chunk signature does not match.", 403);
            _previous = given;
        }
        if (size > 0)
        {
            if ((await LineAsync(cancel)).Length != 0) throw new AwsException("InvalidRequest", "A chunk is not terminated.");
            return;
        }
        _finished = true;
        var signed = new StringBuilder();
        while (true)
        {
            var trailer = await LineAsync(cancel, true);
            if (trailer.Length == 0) break;
            var split = trailer.IndexOf(':');
            if (split <= 0) throw new AwsException("MalformedTrailerError", "A trailer is malformed.");
            var name = trailer[..split].Trim().ToLowerInvariant();
            var value = trailer[(split + 1)..].Trim();
            if (name == "x-amz-trailer-signature")
            {
                if (!signedChunks) continue;
                var s = signature!;
                var toSign = string.Join('\n', "AWS4-HMAC-SHA256-TRAILER", s.AmzDate, s.Scope, _previous, SigV4.Hex(SHA256.HashData(Encoding.UTF8.GetBytes(signed.ToString()))));
                var expected = SigV4.Hex(HMACSHA256.HashData(SigV4.Key(secret!, s.Date, s.Region, s.Service), Encoding.UTF8.GetBytes(toSign)));
                if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(value)))
                    throw new AwsException("SignatureDoesNotMatch", "The trailer signature does not match.", 403);
                Trailers["x-amz-trailer-signature"] = value;
                continue;
            }
            signed.Append(name).Append(':').Append(value).Append('\n');
            Trailers[name] = value;
        }
        if (signedChunks && Trailers.Count > 0 && !Trailers.ContainsKey("x-amz-trailer-signature"))
            throw new AwsException("SignatureDoesNotMatch", "The trailer is not signed.", 403);
    }

    private async Task<string> LineAsync(CancellationToken cancel, bool allowEnd = false)
    {
        var bytes = new List<byte>(128);
        var one = new byte[1];
        while (true)
        {
            if (await _inner.ReadAsync(one, cancel) == 0)
            {
                if (allowEnd && bytes.Count == 0) return "";
                throw new AwsException("IncompleteBody", "The body ended before the declared length.");
            }
            if (one[0] == '\n') break;
            bytes.Add(one[0]);
            if (bytes.Count > MaxLine) throw new AwsException("InvalidRequest", "A chunk header is too long.");
        }
        if (bytes.Count > 0 && bytes[^1] == '\r') bytes.RemoveAt(bytes.Count - 1);
        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Use ReadAsync.");
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => ReadAsync(buffer.AsMemory(offset, count), cancel).AsTask();
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
