namespace LocalCloud.Core;

/// <summary>Lets other services read an object from the local object store without an HTTP round trip.</summary>
public interface IS3Objects
{
    /// <summary>
    /// Returns the object body, or null when the bucket, key or version does not exist or is a delete marker.
    /// <paramref name="account"/> must own the bucket. Throws EntityTooLarge when the body exceeds <paramref name="maxBytes"/>.
    /// </summary>
    Task<byte[]?> ReadAsync(string account, string bucket, string key, string? versionId, CancellationToken cancel = default, long maxBytes = 64L * 1024 * 1024);
}
