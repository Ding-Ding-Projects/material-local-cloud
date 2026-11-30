using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace LocalCloud.Core;

public sealed record Signature(
    string AccessKeyId, string Date, string Region, string Service, string SignedHeaders, string Value,
    string AmzDate, bool Presigned, int? ExpiresSeconds, string? SessionToken)
{
    public string Scope => $"{Date}/{Region}/{Service}/aws4_request";
}

public static class SigV4
{
    private const string Algorithm = "AWS4-HMAC-SHA256";
    public const string Unsigned = "UNSIGNED-PAYLOAD";
    public static readonly string EmptyHash = Convert.ToHexStringLower(SHA256.HashData([]));

    public static Signature? Read(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        if (header.StartsWith(Algorithm + " ", StringComparison.Ordinal))
        {
            var parts = header[(Algorithm.Length + 1)..].Split(',', StringSplitOptions.TrimEntries)
                .Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
            if (!parts.TryGetValue("Credential", out var credential) || !parts.TryGetValue("SignedHeaders", out var signed) || !parts.TryGetValue("Signature", out var signature))
                throw new AwsException("IncompleteSignature", "The Authorization header is incomplete.");
            var date = request.Headers["X-Amz-Date"].ToString();
            if (date.Length == 0 && DateTimeOffset.TryParse(request.Headers.Date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var plain))
                date = plain.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            var token = request.Headers["X-Amz-Security-Token"].ToString();
            return Build(credential, signed, signature, date, false, null, token.Length == 0 ? null : token);
        }
        var query = request.Query;
        if (query["X-Amz-Algorithm"] == Algorithm)
        {
            if (!int.TryParse(query["X-Amz-Expires"], NumberStyles.None, CultureInfo.InvariantCulture, out var expires) || expires is < 1 or > 604800)
                throw new AwsException("AuthorizationQueryParametersError", "X-Amz-Expires must be between 1 and 604800 seconds.");
            var token = query["X-Amz-Security-Token"].ToString();
            return Build(query["X-Amz-Credential"].ToString(), query["X-Amz-SignedHeaders"].ToString(), query["X-Amz-Signature"].ToString(),
                query["X-Amz-Date"].ToString(), true, expires, token.Length == 0 ? null : token);
        }
        return null;
    }

    private static Signature Build(string credential, string signed, string signature, string amzDate, bool presigned, int? expires, string? token)
    {
        var scope = credential.Split('/');
        if (scope.Length < 5 || scope[^1] != "aws4_request") throw new AwsException("IncompleteSignature", "The credential scope is malformed.");
        return new Signature(string.Join('/', scope[..^4]), scope[^4], scope[^3], scope[^2], signed, signature, amzDate, presigned, expires, token);
    }

    /// <summary>Checks the signature and returns the payload hash the caller signed.</summary>
    public static string Verify(HttpRequest request, Signature s, string secret, DateTimeOffset now, Func<string> bodyHash)
    {
        if (!DateTimeOffset.TryParseExact(s.AmzDate, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time))
            throw new AwsException("AccessDenied", "The request has no valid X-Amz-Date.", 403);
        if (!s.AmzDate.StartsWith(s.Date, StringComparison.Ordinal)) throw Mismatch("The credential date does not match X-Amz-Date.");
        if (s.Presigned)
        {
            if (now > time.AddSeconds(s.ExpiresSeconds!.Value)) throw new AwsException("AccessDenied", "Request has expired", 403);
            if (time > now.AddMinutes(15)) throw new AwsException("AccessDenied", "Request is not yet valid", 403);
        }
        else if ((now - time).Duration() > TimeSpan.FromMinutes(15))
            throw new AwsException("RequestTimeTooSkewed", "The difference between the request time and the current time is too large.", 403);

        var signed = s.SignedHeaders.Split(';');
        if (!signed.Contains("host")) throw Mismatch("The host header must be signed.");
        if (!s.Presigned)
            foreach (var h in request.Headers.Keys)
                if (h.StartsWith("x-amz-", StringComparison.OrdinalIgnoreCase) && !signed.Contains(h.ToLowerInvariant()))
                    throw Mismatch($"The header {h} must be signed.");

        var declared = s.Presigned ? (request.Query["X-Amz-Content-Sha256"].ToString() is { Length: > 0 } q ? q : request.Headers["x-amz-content-sha256"].ToString() is { Length: > 0 } ph && signed.Contains("x-amz-content-sha256") ? ph : Unsigned)
            : request.Headers["x-amz-content-sha256"].ToString();
        if (s.Service != "s3" && (s.Presigned || declared.Length == 0)) declared = s.Presigned ? EmptyHash : bodyHash();
        if (declared.Length == 64 && s.Service != "s3" && !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(declared.ToLowerInvariant()), Encoding.ASCII.GetBytes(bodyHash())))
            throw new AwsException("XAmzContentSHA256Mismatch", "The provided x-amz-content-sha256 does not match the body.");
        if (declared.Length == 0) throw new AwsException("InvalidRequest", "Missing required header for this request: x-amz-content-sha256");

        // Raw target keeps the exact encoding the caller signed.
        var feature = request.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestFeature>();
        var raw = feature?.RawTarget is { Length: > 0 } target && target.StartsWith('/') ? target : request.Path + request.QueryString.ToString();
        var mark = raw.IndexOf('?');
        var path = mark < 0 ? raw : raw[..mark];
        var queryText = mark < 0 ? "" : raw[(mark + 1)..];
        var paths = s.Service == "s3"
            ? new[] { EncodePath(Uri.UnescapeDataString(path)) }
            : [EncodePath(path), EncodePath(Uri.UnescapeDataString(path)), path];

        var headers = new StringBuilder();
        foreach (var name in signed)
        {
            var value = name == "host" ? request.Headers.Host.ToString() : string.Join(',', request.Headers[name].Select(v => Collapse(v ?? "")));
            headers.Append(name).Append(':').Append(value).Append('\n');
        }
        var canonicalQuery = CanonicalQuery(queryText);
        foreach (var candidate in paths)
        {
            var canonical = string.Join('\n', request.Method, candidate, canonicalQuery, headers, s.SignedHeaders, declared);
            var toSign = string.Join('\n', Algorithm, s.AmzDate, s.Scope, Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))));
            var expected = Hex(HMACSHA256.HashData(Key(secret, s.Date, s.Region, s.Service), Encoding.UTF8.GetBytes(toSign)));
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(s.Value))) return declared;
        }
        throw Mismatch("The request signature we calculated does not match the signature you provided.");
    }

    public static byte[] Key(string secret, string date, string region, string service)
    {
        var key = HMACSHA256.HashData(Encoding.UTF8.GetBytes("AWS4" + secret), Encoding.UTF8.GetBytes(date));
        key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(region));
        key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(service));
        return HMACSHA256.HashData(key, "aws4_request"u8);
    }

    public static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);

    private static AwsException Mismatch(string message) => new("SignatureDoesNotMatch", message, 403);

    private static string Collapse(string value)
    {
        var trimmed = value.Trim();
        if (!trimmed.Contains("  ", StringComparison.Ordinal)) return trimmed;
        return string.Join(' ', trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static string CanonicalQuery(string query)
    {
        if (query.Length == 0) return "";
        return string.Join('&', query.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => { var i = p.IndexOf('='); return i < 0 ? (p, "") : (p[..i], p[(i + 1)..]); })
            .Select(p => (Key: Encode(Uri.UnescapeDataString(p.Item1)), Value: Encode(Uri.UnescapeDataString(p.Item2))))
            .Where(p => p.Key != "X-Amz-Signature")
            .OrderBy(p => p.Key, StringComparer.Ordinal).ThenBy(p => p.Value, StringComparer.Ordinal)
            .Select(p => p.Key + "=" + p.Value));
    }

    private static string EncodePath(string path) => string.Join('/', path.Split('/').Select(Encode));

    public static string Encode(string text)
    {
        var builder = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            var c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~') builder.Append(c);
            else builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return builder.ToString();
    }
}
