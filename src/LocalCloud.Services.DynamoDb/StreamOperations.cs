using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.DynamoDb;

public sealed partial class DynamoDbService
{
    private static readonly TimeSpan IteratorLifetime = TimeSpan.FromMinutes(15);
    internal static readonly TimeSpan StreamRetention = TimeSpan.FromHours(24);
    private const int MaxRecords = 1000;

    private sealed record IteratorToken(string Arn, long Position, long IssuedAt);

    private static (string Table, string Label) ParseStreamArn(string arn, string region, string account)
    {
        var parts = arn.Split(':', 6);
        if (parts.Length == 6 && parts[2] == "dynamodb" && parts[3] == region && parts[4] == account)
        {
            var path = parts[5].Split('/');
            if (path.Length == 4 && path[0] == "table" && path[2] == "stream") return (path[1], path[3]);
        }
        throw AwsException.Invalid($"Invalid StreamArn: {arn}");
    }

    private static string ShardId(StreamHistory stream) => $"shardId-{stream.Created.ToUnixTimeMilliseconds():D20}-00000000";

    private (TableDef Table, StreamHistory Stream) FindStream(ServiceStore.Session s, string table, string label)
    {
        var t = ItemStore.Load(s, table) ?? throw NotFound($"Requested resource not found: Stream: {label} not found");
        return (t, t.Streams.FirstOrDefault(h => h.Label == label) ?? throw NotFound($"Requested resource not found: Stream: {label} not found"));
    }

    private JsonNode ListStreams(AwsContext c)
    {
        c.Authorize("dynamodb:ListStreams", c.Arn("table/*/stream/*"));
        var limit = c.Json.Number("Limit") ?? 100;
        if (limit is < 1 or > 100) throw AwsException.Invalid($"1 validation error detected: Value '{limit}' at 'limit' failed to satisfy constraint: Member must have value between 1 and 100");
        var only = c.Json.Text("TableName");
        var after = c.Json.Text("ExclusiveStartStreamArn");
        var all = StoreOf(c).Read(s => s.List<TableDef>("table")).Where(t => only is null || t.Name == only)
            .SelectMany(t => t.Streams.Select(h => (Arn: t.StreamArn(c.Region, c.AccountId, h.Label), t.Name, h.Label)))
            .OrderBy(x => x.Arn, StringComparer.Ordinal).Where(x => after is null || string.CompareOrdinal(x.Arn, after) > 0).Take((int)limit + 1).ToList();
        var response = new JsonObject
        {
            ["Streams"] = new JsonArray(all.Take((int)limit).Select(x => (JsonNode?)new JsonObject { ["StreamArn"] = x.Arn, ["TableName"] = x.Name, ["StreamLabel"] = x.Label }).ToArray()),
        };
        if (all.Count > limit) response["LastEvaluatedStreamArn"] = all[(int)limit - 1].Arn;
        return response;
    }

    private JsonNode DescribeStream(AwsContext c)
    {
        var arn = c.Json.Required("StreamArn");
        var (name, label) = ParseStreamArn(arn, c.Region, c.AccountId);
        c.Authorize("dynamodb:DescribeStream", arn);
        return StoreOf(c).Read(s =>
        {
            var (table, stream) = FindStream(s, name, label);
            var first = s.Scalar<long?>($"SELECT MIN(seq) FROM {table.StreamTable} WHERE label=$l", ("$l", stream.Label)) ?? 1;
            var range = new JsonObject { ["StartingSequenceNumber"] = ItemStore.Sequence(first) };
            if (stream.Closed is not null) range["EndingSequenceNumber"] = ItemStore.Sequence(Math.Max(first, ItemStore.LastStreamSequence(s, table, stream)));
            var description = new JsonObject
            {
                ["StreamArn"] = arn, ["StreamLabel"] = label, ["StreamStatus"] = stream.Closed is null ? "ENABLED" : "DISABLED", ["StreamViewType"] = stream.ViewType,
                ["CreationRequestDateTime"] = Wire.Epoch(stream.Created), ["TableName"] = table.Name, ["KeySchema"] = KeysJson(table.Keys),
                ["Shards"] = new JsonArray(new JsonObject { ["ShardId"] = ShardId(stream), ["SequenceNumberRange"] = range }),
            };
            return (JsonNode)new JsonObject { ["StreamDescription"] = description };
        });
    }

    private JsonNode GetShardIterator(AwsContext c)
    {
        var arn = c.Json.Required("StreamArn");
        var (name, label) = ParseStreamArn(arn, c.Region, c.AccountId);
        var type = c.Json.Text("ShardIteratorType") ?? throw AwsException.Invalid("ShardIteratorType is required.");
        if (type is not ("TRIM_HORIZON" or "LATEST" or "AT_SEQUENCE_NUMBER" or "AFTER_SEQUENCE_NUMBER"))
            throw AwsException.Invalid($"1 validation error detected: Value '{type}' at 'shardIteratorType' failed to satisfy constraint: Member must satisfy enum value set: [LATEST, AT_SEQUENCE_NUMBER, TRIM_HORIZON, AFTER_SEQUENCE_NUMBER]");
        c.Authorize("dynamodb:GetShardIterator", arn);
        var shard = c.Json.Required("ShardId");
        long? sequence = null;
        if (type.EndsWith("SEQUENCE_NUMBER", StringComparison.Ordinal))
        {
            var text = c.Json.Text("SequenceNumber") ?? throw AwsException.Invalid("Must specify SequenceNumber with AT_SEQUENCE_NUMBER or AFTER_SEQUENCE_NUMBER");
            if (!long.TryParse(text, out var parsed) || parsed < 0) throw AwsException.Invalid($"Invalid SequenceNumber: {text}");
            sequence = parsed;
        }
        return StoreOf(c).Read(s =>
        {
            var (table, stream) = FindStream(s, name, label);
            if (shard != ShardId(stream)) throw NotFound($"Requested resource not found: Shard does not exist");
            var position = type switch
            {
                "TRIM_HORIZON" => 0L,
                "LATEST" => ItemStore.LastStreamSequence(s, table, stream),
                "AT_SEQUENCE_NUMBER" => sequence!.Value - 1,
                _ => sequence!.Value,
            };
            if (type is "AT_SEQUENCE_NUMBER" or "AFTER_SEQUENCE_NUMBER" && position < stream.TrimmedThrough)
                throw new AwsException("TrimmedDataAccessException", "The requested sequence number is older than the stream retention period.");
            return (JsonNode)new JsonObject { ["ShardIterator"] = Iterator(c.Now, arn, position) };
        });
    }

    private static string Iterator(DateTimeOffset now, string arn, long position) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new IteratorToken(arn, position, now.ToUnixTimeMilliseconds()))));

    private JsonNode GetRecords(AwsContext c)
    {
        var text = c.Json.Required("ShardIterator");
        var limit = c.Json.Number("Limit") ?? MaxRecords;
        if (limit is < 1 or > MaxRecords) throw AwsException.Invalid($"1 validation error detected: Value '{limit}' at 'limit' failed to satisfy constraint: Member must have value between 1 and {MaxRecords}");
        IteratorToken token;
        try { token = JsonSerializer.Deserialize<IteratorToken>(Encoding.UTF8.GetString(Convert.FromBase64String(text)))!; }
        catch (Exception e) when (e is FormatException or JsonException or ArgumentException) { throw AwsException.Invalid("Invalid ShardIterator"); }
        if (token.Arn is null) throw AwsException.Invalid("Invalid ShardIterator");
        var (name, label) = ParseStreamArn(token.Arn, c.Region, c.AccountId);
        if (c.Now - DateTimeOffset.FromUnixTimeMilliseconds(token.IssuedAt) > IteratorLifetime) throw new AwsException("ExpiredIteratorException", "The shard iterator has expired and can no longer be used to retrieve stream records.");
        c.Authorize("dynamodb:GetRecords", token.Arn);
        return StoreOf(c).Read(s =>
        {
            var (table, stream) = FindStream(s, name, label);
            if (token.Position < stream.TrimmedThrough) throw new AwsException("TrimmedDataAccessException", "The requested data has been trimmed from the stream.");
            var rows = ItemStore.ReadStream(s, table, stream, token.Position, (int)limit, token.Arn);
            var next = rows.Count > 0 ? rows[^1].Seq : token.Position;
            var response = new JsonObject
            {
                ["Records"] = new JsonArray(rows.Select(r => { r.Record.Remove("eventSourceARN"); return (JsonNode?)r.Record; }).ToArray()),
            };
            var exhausted = rows.Count < limit;
            if (!(stream.Closed is not null && exhausted)) response["NextShardIterator"] = Iterator(c.Now, token.Arn, next);
            return (JsonNode)response;
        });
    }

    // ----- IStreamAccess -----

    private ServiceStore StoreFor(string account, string region) => _engine.Stores.Get(account, region, "dynamodb");

    public IReadOnlyList<string> EnabledStreams(string account, string region) =>
        StoreFor(account, region).Read(s => s.List<TableDef>("table")).Where(t => t.ActiveStream is not null)
            .Select(t => t.StreamArn(region, account, t.ActiveStream!.Label)).ToList();

    public long LastSequence(string account, string region, string streamArn)
    {
        try
        {
            var (name, label) = ParseStreamArn(streamArn, region, account);
            return StoreFor(account, region).Read(s => { var (t, h) = FindStream(s, name, label); return ItemStore.LastStreamSequence(s, t, h); });
        }
        catch (AwsException) { return 0; }
    }

    public StreamBatch Read(string account, string region, string streamArn, long afterSequence, int limit)
    {
        var (name, label) = ParseStreamArn(streamArn, region, account);
        return StoreFor(account, region).Read(s =>
        {
            var (t, h) = FindStream(s, name, label);
            var rows = ItemStore.ReadStream(s, t, h, afterSequence, limit, streamArn);
            return new StreamBatch(rows.Select(r => r.Record).ToList(), rows.Count > 0 ? rows[^1].Seq : afterSequence, h.Closed is not null && rows.Count < limit);
        });
    }
}
