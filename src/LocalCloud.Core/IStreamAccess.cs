using System.Text.Json.Nodes;

namespace LocalCloud.Core;

/// <summary>One read of a table change stream. Records use the wire shape of a DynamoDB stream record.</summary>
public sealed record StreamBatch(IReadOnlyList<JsonObject> Records, long LastSequence, bool Closed);

/// <summary>Lets another service, such as Lambda, read DynamoDB table change streams without going through the API.</summary>
public interface IStreamAccess
{
    /// <summary>ARNs of the streams that are currently enabled in one account and region.</summary>
    IReadOnlyList<string> EnabledStreams(string account, string region);

    /// <summary>The sequence number of the newest record of a stream, or 0 when it has none or does not exist.</summary>
    long LastSequence(string account, string region, string streamArn);

    /// <summary>Reads up to <paramref name="limit"/> records with a sequence number greater than <paramref name="afterSequence"/>.</summary>
    StreamBatch Read(string account, string region, string streamArn, long afterSequence, int limit);
}
