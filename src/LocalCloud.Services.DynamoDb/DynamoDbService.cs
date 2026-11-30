using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.DynamoDb;

/// <summary>DynamoDB and DynamoDB Streams. Items live in SQLite with byte keys that sort like the values.</summary>
public sealed partial class DynamoDbService : IAwsService, IBackgroundWork, IStreamAccess
{
    private const string StreamsTarget = "DynamoDBStreams_20120810";
    private const string TypeNamespace = "com.amazonaws.dynamodb.v20120810#";
    private readonly EngineServices _engine;
    private readonly Dictionary<string, Func<AwsContext, JsonNode>> _operations;
    private readonly Dictionary<string, Func<AwsContext, JsonNode>> _streamOperations;

    public DynamoDbService(EngineServices engine)
    {
        _engine = engine;
        engine.Share<IStreamAccess>(this);
        _operations = new(StringComparer.Ordinal)
        {
            ["CreateTable"] = CreateTable,
            ["DescribeTable"] = DescribeTable,
            ["ListTables"] = ListTables,
            ["UpdateTable"] = UpdateTable,
            ["DeleteTable"] = DeleteTable,
            ["DescribeTimeToLive"] = DescribeTimeToLive,
            ["UpdateTimeToLive"] = UpdateTimeToLive,
            ["TagResource"] = TagResource,
            ["UntagResource"] = UntagResource,
            ["ListTagsOfResource"] = ListTagsOfResource,
            ["DescribeLimits"] = DescribeLimits,
            ["DescribeEndpoints"] = DescribeEndpoints,
            ["PutItem"] = PutItem,
            ["GetItem"] = GetItem,
            ["UpdateItem"] = UpdateItem,
            ["DeleteItem"] = DeleteItem,
            ["Query"] = Query,
            ["Scan"] = Scan,
            ["BatchGetItem"] = BatchGetItem,
            ["BatchWriteItem"] = BatchWriteItem,
            ["TransactGetItems"] = TransactGetItems,
            ["TransactWriteItems"] = TransactWriteItems,
        };
        _streamOperations = new(StringComparer.Ordinal)
        {
            ["ListStreams"] = ListStreams,
            ["DescribeStream"] = DescribeStream,
            ["GetShardIterator"] = GetShardIterator,
            ["GetRecords"] = GetRecords,
        };
    }

    public string Name => "dynamodb";
    public IReadOnlyList<WireProtocol> Protocols { get; } = [WireProtocol.Json];
    public IReadOnlyList<string> Targets { get; } = ["DynamoDB_20120810", StreamsTarget];
    public string XmlNamespace => "";
    public IReadOnlyCollection<string> Operations => _operations.Keys.Concat(_streamOperations.Keys).ToList();

    public async Task HandleAsync(AwsContext c)
    {
        try
        {
            var table = c.TargetPrefix == StreamsTarget ? _streamOperations : _operations;
            if (!table.TryGetValue(c.Operation, out var handler)) throw AwsException.NotBuilt("dynamodb", c.Operation);
            var response = handler(c);
            await c.WriteJsonAsync(response);
        }
        catch (AwsException e) when (e.TypePrefix.Length == 0)
        {
            e.TypePrefix = e.Code is "AccessDeniedException" or "SerializationException" or "UnknownOperationException" or "MissingAuthenticationToken"
                ? "com.amazon.coral.service#" : TypeNamespace;
            throw;
        }
    }

    // ----- shared helpers -----

    internal static AwsException NotFound(string message = "Requested resource not found") => new("ResourceNotFoundException", message);
    internal static AwsException InUse(string message) => new("ResourceInUseException", message);

    private static ServiceStore StoreOf(AwsContext c) => c.Store();

    internal static string CheckTableName(string? name)
    {
        if (string.IsNullOrEmpty(name)) throw AwsException.Invalid("TableName is required.");
        if (name.Length < 3) throw AwsException.Invalid($"1 validation error detected: Value '{name}' at 'tableName' failed to satisfy constraint: Member must have length greater than or equal to 3");
        if (name.Length > 255) throw AwsException.Invalid($"1 validation error detected: Value '{name[..20]}...' at 'tableName' failed to satisfy constraint: Member must have length less than or equal to 255");
        if (!name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '.' or '-'))
            throw AwsException.Invalid($"1 validation error detected: Value '{name}' at 'tableName' failed to satisfy constraint: Member must satisfy regular expression pattern: [a-zA-Z0-9_.-]+");
        return name;
    }

    /// <summary>The table name from a table name or table ARN.</summary>
    internal static string TableNameOf(string? value)
    {
        if (value is not null && value.StartsWith("arn:", StringComparison.Ordinal))
        {
            var parts = value.Split(':', 6);
            if (parts.Length == 6 && parts[2] == "dynamodb" && parts[5].StartsWith("table/", StringComparison.Ordinal)) return CheckTableName(parts[5][6..].Split('/')[0]);
            throw AwsException.Invalid("Invalid table/index name.  Table/index names must be between 3 and 255 characters long, and may contain only the characters a-z, A-Z, 0-9, '_', '-', and '.'");
        }
        return CheckTableName(value);
    }

    internal static TableDef Load(ServiceStore.Session s, string name) =>
        ItemStore.Load(s, name) ?? throw NotFound($"Requested resource not found: Table: {name} not found");

    private static JsonObject? ObjectOf(JsonObject o, string name) => o.TryGetPropertyValue(name, out var v) && v is JsonObject x ? x : null;

    private static string Epoch(DateTimeOffset time) => Wire.Epoch(time).ToString(System.Globalization.CultureInfo.InvariantCulture);
}
