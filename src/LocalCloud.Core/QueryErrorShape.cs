namespace LocalCloud.Core;

/// <summary>
/// A Query-protocol service whose errors do not use the common error envelope.
/// The compute query API, for example, answers with a Response element holding an Errors list.
/// </summary>
public interface IQueryErrorShape
{
    string FormatQueryError(AwsException error, string requestId);
}
