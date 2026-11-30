using LocalCloud.Core;

namespace LocalCloud.Services.S3;

/// <summary>Reads a byte range across the blobs that make up one object.</summary>
internal sealed class SegmentStream : Stream
{
    private readonly Func<Segment, Stream> _open;
    private readonly IReadOnlyList<Segment> _segments;
    private int _index;
    private long _offset;
    private long _remaining;
    private Stream? _current;

    public SegmentStream(Func<Segment, Stream> open, IReadOnlyList<Segment> segments, long start, long length)
    {
        _open = open;
        _segments = segments;
        _remaining = length;
        long position = 0;
        _index = segments.Count;
        for (var i = 0; i < segments.Count; i++)
        {
            if (start < position + segments[i].Size) { _index = i; _offset = start - position; break; }
            position += segments[i].Size;
        }
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
    {
        while (true)
        {
            if (_remaining <= 0 || buffer.Length == 0) return 0;
            if (_current is null)
            {
                if (_index >= _segments.Count) return 0;
                _current = _open(_segments[_index]);
                if (_offset > 0) _current.Seek(_offset, SeekOrigin.Begin);
            }
            var count = await _current.ReadAsync(buffer[..(int)Math.Min(buffer.Length, _remaining)], cancel);
            if (count == 0)
            {
                await _current.DisposeAsync();
                _current = null;
                _index++;
                _offset = 0;
                continue;
            }
            _remaining -= count;
            return count;
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => ReadAsync(buffer.AsMemory(offset, count), cancel).AsTask();
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    protected override void Dispose(bool disposing)
    {
        if (disposing) _current?.Dispose();
        base.Dispose(disposing);
    }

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
