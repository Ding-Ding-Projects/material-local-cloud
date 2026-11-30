using System.Collections.Concurrent;

namespace LocalCloud.Core;

public sealed record RequestRecord(
    string Id, DateTimeOffset Time, string Service, string Operation, string Region, string Account, string Principal,
    string Method, string Path, int Status, double Milliseconds, long RequestBytes, string? ErrorCode, IReadOnlyList<string> Authorization);

/// <summary>Recent requests for the inspector. Bodies, headers and credentials are never kept.</summary>
public sealed class RequestLog(int capacity = 2000)
{
    private readonly ConcurrentQueue<RequestRecord> _records = new();
    public event Action<RequestRecord>? Added;

    public void Add(RequestRecord record)
    {
        _records.Enqueue(record);
        while (_records.Count > capacity) _records.TryDequeue(out _);
        Added?.Invoke(record);
    }

    public IReadOnlyList<RequestRecord> Recent(int count) => _records.Reverse().Take(count).ToList();
}
