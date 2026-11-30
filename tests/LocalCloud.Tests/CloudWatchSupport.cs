using System.Net;
using System.Security.Cryptography;
using System.Text;
using Amazon.CloudWatch;
using Amazon.CloudWatch.Model;
using Amazon.Runtime;
using LocalCloud.Core;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>Helpers for the CloudWatch tests: a client, whole-minute times and a signed Query-form caller.</summary>
internal static class CloudWatchKit
{
    public static AmazonCloudWatchClient Cw(this EngineFixture engine, AWSCredentials? credentials = null) =>
        new(credentials ?? engine.Root, engine.Configure(new AmazonCloudWatchConfig()));

    /// <summary>A whole-minute time in the past, so periods line up with the stored samples.</summary>
    public static DateTime Minute(int minutesAgo)
    {
        var now = DateTime.UtcNow;
        return new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, DateTimeKind.Utc).AddMinutes(-minutesAgo);
    }

    public static Task PutAsync(this AmazonCloudWatchClient cw, string ns, string name, DateTime at, double value, string? dim = null, StandardUnit? unit = null) =>
        cw.PutMetricDataAsync(new PutMetricDataRequest
        {
            Namespace = ns,
            MetricData = [new MetricDatum { MetricName = name, Timestamp = at, Value = value, Unit = unit, Dimensions = dim is null ? [] : [new Dimension { Name = "Host", Value = dim }] }],
        });

    public static async Task<string> CodeAsync(Func<Task> action) => (await Assert.ThrowsAnyAsync<AmazonServiceException>(action)).ErrorCode;

    /// <summary>Posts a signed Query-form request and returns the status and the body.</summary>
    public static async Task<(HttpStatusCode Status, string Body)> QueryAsync(EngineFixture engine, params (string, string)[] form)
    {
        var body = Encoding.UTF8.GetBytes(string.Join('&', form.Select(p => Uri.EscapeDataString(p.Item1) + "=" + Uri.EscapeDataString(p.Item2))));
        var creds = await engine.Root.GetCredentialsAsync();
        var now = engine.Engine.Services.Clock.Now.UtcDateTime;
        var amz = now.ToString("yyyyMMdd'T'HHmmss'Z'");
        var date = now.ToString("yyyyMMdd");
        var host = $"127.0.0.1:{engine.Engine.Port}";
        var hash = Convert.ToHexStringLower(SHA256.HashData(body));
        var canonical = string.Join('\n', "POST", "/", "", $"content-type:application/x-www-form-urlencoded\nhost:{host}\nx-amz-content-sha256:{hash}\nx-amz-date:{amz}\n", "content-type;host;x-amz-content-sha256;x-amz-date", hash);
        var scope = $"{date}/us-east-1/monitoring/aws4_request";
        var toSign = string.Join('\n', "AWS4-HMAC-SHA256", amz, scope, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))));
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(SigV4.Key(creds.SecretKey, date, "us-east-1", "monitoring"), Encoding.UTF8.GetBytes(toSign)));
        using var http = new HttpClient();
        var request = new HttpRequestMessage(HttpMethod.Post, engine.Url + "/") { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new("application/x-www-form-urlencoded");
        request.Headers.TryAddWithoutValidation("x-amz-date", amz);
        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", hash);
        request.Headers.TryAddWithoutValidation("Authorization", $"AWS4-HMAC-SHA256 Credential={creds.AccessKey}/{scope}, SignedHeaders=content-type;host;x-amz-content-sha256;x-amz-date, Signature={signature}");
        var response = await http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }
}
