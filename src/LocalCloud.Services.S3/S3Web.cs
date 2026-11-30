using System.Globalization;
using System.Net;
using System.Text;
using System.Xml.Linq;
using LocalCloud.Core;
using Microsoft.AspNetCore.Http;

namespace LocalCloud.Services.S3;

public sealed partial class S3Service
{
    // ---------- CORS ----------

    private static XElement? MatchCors(string xml, string origin, string method, IEnumerable<string>? requestHeaders)
    {
        var root = ParseXml(Encoding.UTF8.GetBytes(xml)).Root!;
        foreach (var rule in Children(root, "CORSRule"))
        {
            if (!Children(rule, "AllowedOrigin").Any(o => Wildcard.Match(o.Value, origin))) continue;
            if (!Children(rule, "AllowedMethod").Any(m => m.Value == method)) continue;
            if (requestHeaders is not null && !requestHeaders.All(h => Children(rule, "AllowedHeader").Any(a => Wildcard.Match(a.Value, h, true)))) continue;
            return rule;
        }
        return null;
    }

    private static string AllowedOriginValue(XElement rule, string origin) =>
        Children(rule, "AllowedOrigin").Any(o => o.Value == "*") ? "*" : origin;

    /// <summary>Adds CORS headers to a normal response when the bucket's rules allow the request origin.</summary>
    private void ApplyCors(AwsContext c, S3Request r)
    {
        if (r.Bucket is null || H(c, "Origin") is not { } origin || Config(r.Bucket, "cors") is not { } xml) return;
        if (MatchCors(xml, origin, r.Method, null) is not { } rule) return;
        var headers = c.Http.Response.Headers;
        headers["Access-Control-Allow-Origin"] = AllowedOriginValue(rule, origin);
        headers.Vary = "Origin, Access-Control-Request-Headers, Access-Control-Request-Method";
        var expose = Children(rule, "ExposeHeader").Select(e => e.Value).ToList();
        if (expose.Count > 0) headers["Access-Control-Expose-Headers"] = string.Join(", ", expose);
    }

    private Task PreflightAsync(AwsContext c, S3Request r)
    {
        if (H(c, "Origin") is not { } origin || H(c, "Access-Control-Request-Method") is not { } method)
            throw S3Errors.Make("BadRequest", "Insufficient information. Origin request header needed.");
        var bucket = FindBucket(r.Bucket ?? "") ?? throw S3Errors.NoSuchBucket(r.Bucket ?? "");
        var requested = (H(c, "Access-Control-Request-Headers") ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        var forbidden = S3Errors.Make("AccessForbidden", "CORSResponse: This CORS request is not allowed. This is usually because the evaluation of Origin, request method / Access-Control-Request-Method or Access-Control-Request-Headers are not whitelisted by the resource's CORS spec.", 403, ("Method", method), ("ResourceType", r.Key is null ? "BUCKET" : "OBJECT"));
        if (Config(bucket.Name, "cors") is not { } xml) throw S3Errors.Make("AccessForbidden", "CORSResponse: CORS is not enabled for this bucket.", 403, ("Method", method), ("ResourceType", r.Key is null ? "BUCKET" : "OBJECT"));
        var rule = MatchCors(xml, origin, method, requested) ?? throw forbidden;
        var h = c.Http.Response.Headers;
        h["Access-Control-Allow-Origin"] = AllowedOriginValue(rule, origin);
        h.Vary = "Origin, Access-Control-Request-Headers, Access-Control-Request-Method";
        h["Access-Control-Allow-Methods"] = string.Join(", ", Children(rule, "AllowedMethod").Select(m => m.Value));
        if (requested.Count > 0) h["Access-Control-Allow-Headers"] = string.Join(", ", requested);
        if (Text(rule, "MaxAgeSeconds") is { } age) h["Access-Control-Max-Age"] = age;
        var expose = Children(rule, "ExposeHeader").Select(e => e.Value).ToList();
        if (expose.Count > 0) h["Access-Control-Expose-Headers"] = string.Join(", ", expose);
        c.Http.Response.StatusCode = 200;
        return Task.CompletedTask;
    }

    // ---------- website configuration and endpoint ----------

    private async Task PutWebsiteConfigAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var xml = await ReadConfigDocumentAsync(c, bucket, "s3:PutBucketWebsite", root =>
        {
            if (root.Name.LocalName != "WebsiteConfiguration") throw S3Errors.MalformedXml();
            // Redirect values become response headers, so a line break in any of them could split the response.
            foreach (var element in root.DescendantsAndSelf())
                if (element.Value.Any(ch => char.IsControl(ch) && ch != '	')) throw S3Errors.InvalidArgument("The website configuration contains a control character.", element.Name.LocalName, "");
            var redirectAll = Child(root, "RedirectAllRequestsTo");
            if (redirectAll is not null)
            {
                if (string.IsNullOrEmpty(Text(redirectAll, "HostName")) || Child(root, "IndexDocument") is not null || Child(root, "RoutingRules") is not null)
                    throw S3Errors.Make("InvalidRequest", "RedirectAllRequestsTo cannot be provided in conjunction with other Routing Rules.");
                return;
            }
            var suffix = Text(Child(root, "IndexDocument"), "Suffix");
            if (string.IsNullOrEmpty(suffix)) throw S3Errors.Make("InvalidArgument", "The IndexDocument Suffix is not well formed", 400, ("ArgumentName", "IndexDocument"), ("ArgumentValue", suffix ?? ""));
            if (suffix.Contains('/', StringComparison.Ordinal)) throw S3Errors.Make("InvalidArgument", "The IndexDocument Suffix is not well formed", 400, ("ArgumentName", "IndexDocument"), ("ArgumentValue", suffix));
            foreach (var rule in Children(Child(root, "RoutingRules"), "RoutingRule"))
                if (Child(rule, "Redirect") is null) throw S3Errors.MalformedXml();
        });
        SetConfig(bucket.Name, "website", xml);
    }

    private Task GetWebsiteConfigAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:GetBucketWebsite", ObjectArn(bucket.Name));
        var xml = Config(bucket.Name, "website") ?? throw S3Errors.Make("NoSuchWebsiteConfiguration", "The specified bucket does not have a website configuration", 404, ("BucketName", bucket.Name));
        return Xml(c, Stored(xml));
    }

    private static string Reason(int status) => status switch { 301 => "Moved Permanently", 302 => "Found", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed", _ => ((HttpStatusCode)status).ToString() };

    private static Task WebError(AwsContext c, int status, string code, string message, string? key = null)
    {
        c.Http.Response.StatusCode = status;
        c.Http.Response.ContentType = "text/html; charset=utf-8";
        if (HttpMethods.IsHead(c.Http.Request.Method)) return Task.CompletedTask;
        var items = new StringBuilder($"<li>Code: {WebUtility.HtmlEncode(code)}</li><li>Message: {WebUtility.HtmlEncode(message)}</li>");
        if (key is not null) items.Append($"<li>Key: {WebUtility.HtmlEncode(key)}</li>");
        items.Append($"<li>RequestId: {c.RequestId}</li>");
        return c.Http.Response.WriteAsync($"<html><head><title>{status} {Reason(status)}</title></head><body><h1>{status} {Reason(status)}</h1><ul>{items}</ul><hr/></body></html>", c.Cancel);
    }

    private static string Redirect(AwsContext c, XElement redirect, string key, string defaultHost)
    {
        var protocol = Text(redirect, "Protocol") ?? (c.Http.Request.IsHttps ? "https" : "http");
        var host = Text(redirect, "HostName") ?? defaultHost;
        var target = Text(redirect, "ReplaceKeyWith") ?? (Text(redirect, "ReplaceKeyPrefixWith") is { } replacement ? replacement + key : key);
        return $"{protocol}://{host}/{target}";
    }

    private async Task WebsiteAsync(AwsContext c, S3Request r)
    {
        if (r.Method is not ("GET" or "HEAD")) { await WebError(c, 405, "MethodNotAllowed", "The specified method is not allowed against this resource."); return; }
        var bucket = FindBucket(r.Bucket ?? "");
        if (bucket is null) { await WebError(c, 404, "NoSuchBucket", "The specified bucket does not exist", null); return; }
        if (Config(bucket.Name, "website") is not { } xml) { await WebError(c, 404, "NoSuchWebsiteConfiguration", "The specified bucket does not have a website configuration"); return; }
        var config = ParseXml(Encoding.UTF8.GetBytes(xml)).Root!;
        var host = c.Http.Request.Host.ToString();
        var key = r.Key ?? "";
        var response = c.Http.Response;
        if (Child(config, "RedirectAllRequestsTo") is { } all)
        {
            response.StatusCode = 301;
            response.Headers.Location = Redirect(c, all, key, host);
            return;
        }
        var rules = Children(Child(config, "RoutingRules"), "RoutingRule").ToList();
        XElement? Rule(int? errorCode) => rules.FirstOrDefault(rule =>
        {
            var condition = Child(rule, "Condition");
            var prefix = Text(condition, "KeyPrefixEquals");
            var code = Text(condition, "HttpErrorCodeReturnedEquals");
            return (prefix is null || key.StartsWith(prefix, StringComparison.Ordinal)) && (code is null ? errorCode is null : errorCode?.ToString(CultureInfo.InvariantCulture) == code);
        });
        async Task<bool> FollowAsync(int? code)
        {
            if (Rule(code) is not { } rule) return false;
            var redirect = Child(rule, "Redirect")!;
            var prefix = Text(Child(rule, "Condition"), "KeyPrefixEquals");
            var stripped = Text(redirect, "ReplaceKeyPrefixWith") is not null && prefix is not null ? key[prefix.Length..] : key;
            response.StatusCode = int.TryParse(Text(redirect, "HttpRedirectCode"), out var status) ? status : 301;
            response.Headers.Location = Redirect(c, redirect, stripped, host);
            await Task.CompletedTask;
            return true;
        }
        if (await FollowAsync(null)) return;

        var index = Text(Child(config, "IndexDocument"), "Suffix") ?? "index.html";
        var lookup = key.Length == 0 || key.EndsWith('/') ? key + index : key;
        var row = FindObject(bucket.Name, lookup, null);
        if (row is not { Marker: false } && !(key.Length == 0 || key.EndsWith('/')) && FindObject(bucket.Name, key + "/" + index, null) is { Marker: false })
        {
            response.StatusCode = 302;
            response.Headers.Location = "/" + key + "/";
            return;
        }
        try { Gate(c, bucket, "s3:GetObject", ObjectArn(bucket.Name, lookup), null, row?.Acl); }
        catch (AwsException e) when (e.Code == "AccessDenied") { await WebError(c, 403, "AccessDenied", "Access Denied", lookup); return; }
        if (row is null || row.Marker)
        {
            if (await FollowAsync(404)) return;
            if (Text(Child(config, "ErrorDocument"), "Key") is { } errorKey && FindObject(bucket.Name, errorKey, null) is { Marker: false } errorRow)
            {
                try { Gate(c, bucket, "s3:GetObject", ObjectArn(bucket.Name, errorKey), null, errorRow.Acl); }
                catch (AwsException e) when (e.Code == "AccessDenied") { await WebError(c, 403, "AccessDenied", "Access Denied", errorKey); return; }
                await ServeAsync(c, bucket, errorRow, 404);
                return;
            }
            await WebError(c, 404, "NoSuchKey", "The specified key does not exist.", lookup);
            return;
        }
        if (row.Headers.TryGetValue("x-amz-website-redirect-location", out var location))
        {
            response.StatusCode = 301;
            response.Headers.Location = location;
            return;
        }
        await ServeAsync(c, bucket, row, 200);
    }

    private async Task ServeAsync(AwsContext c, Bucket bucket, ObjectRow row, int status)
    {
        var response = c.Http.Response;
        await using var stream = row.Marker ? null : OpenObject(c.Principal, bucket, row.Key, row.Segments, 0, row.Size);
        response.StatusCode = status;
        WriteStoredHeaders(c, bucket, row, false);
        response.Headers.Remove("x-amz-website-redirect-location");
        response.ContentLength = row.Size;
        if (HttpMethods.IsHead(c.Http.Request.Method)) return;
        if (stream is not null) await stream.CopyToAsync(response.Body, 128 * 1024, c.Cancel);
    }
}
