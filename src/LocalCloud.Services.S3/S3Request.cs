using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace LocalCloud.Services.S3;

/// <summary>A request split into bucket, key and sub-resource. The key is decoded exactly once from the raw target.</summary>
internal sealed partial class S3Request
{
    public required string Method { get; init; }
    public string? Bucket { get; init; }
    public string? Key { get; init; }
    public bool VirtualHost { get; init; }
    public bool Website { get; init; }
    public required IQueryCollection Query { get; init; }

    public bool Has(string name) => Query.ContainsKey(name);
    public string? Param(string name) => Query.TryGetValue(name, out var v) && v.Count > 0 ? v[0] : null;

    [GeneratedRegex(@"^(?<b>.+?)\.s3-website(?:[.-].+)?$")]
    private static partial Regex WebsiteHost();

    [GeneratedRegex(@"^(?<b>.+?)\.s3(?:[.-][a-z0-9-]+)?$")]
    private static partial Regex VirtualHostName();

    public static S3Request Parse(HttpRequest request)
    {
        var feature = request.HttpContext.Features.Get<IHttpRequestFeature>();
        var raw = feature?.RawTarget is { Length: > 0 } target && target.StartsWith('/') ? target : request.Path.Value + request.QueryString;
        var mark = raw.IndexOf('?');
        var path = mark < 0 ? raw : raw[..mark];
        var host = request.Host.Host.ToLowerInvariant();

        string? bucket = null;
        var website = false;
        var virtualHost = false;
        if (host.EndsWith(".localhost", StringComparison.Ordinal))
        {
            var rest = host[..^".localhost".Length];
            if (WebsiteHost().Match(rest) is { Success: true } w) { bucket = w.Groups["b"].Value; website = true; }
            else if (rest == "s3" || rest.StartsWith("s3.", StringComparison.Ordinal) || rest.StartsWith("s3-", StringComparison.Ordinal)) { }
            else if (VirtualHostName().Match(rest) is { Success: true } v) { bucket = v.Groups["b"].Value; virtualHost = true; }
            else if (rest.Length > 0) { bucket = rest; virtualHost = true; }
        }

        string? key;
        if (bucket is not null)
        {
            var decoded = Decode(path.Length > 0 && path[0] == '/' ? path[1..] : path);
            key = decoded.Length == 0 ? null : decoded;
        }
        else
        {
            var trimmed = path.Length > 0 && path[0] == '/' ? path[1..] : path;
            var slash = trimmed.IndexOf('/');
            if (slash < 0) { bucket = trimmed.Length == 0 ? null : Decode(trimmed); key = null; }
            else
            {
                bucket = Decode(trimmed[..slash]);
                var rest = Decode(trimmed[(slash + 1)..]);
                key = rest.Length == 0 ? null : rest;
            }
        }
        if (key is not null && Encoding.UTF8.GetByteCount(key) > 1024)
            throw S3Errors.Make("KeyTooLongError", "Your key is too long", 400, ("MaxSizeAllowed", "1024"), ("Size", Encoding.UTF8.GetByteCount(key).ToString()));
        return new S3Request { Method = request.Method, Bucket = bucket, Key = key, VirtualHost = virtualHost, Website = website, Query = request.Query };
    }

    /// <summary>Percent-decodes once. A plus sign in a path is a plus sign.</summary>
    private static string Decode(string text) => text.Contains('%', StringComparison.Ordinal) ? Uri.UnescapeDataString(text) : text;
}
