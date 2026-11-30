using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Amazon.IdentityManagement;
using Amazon.IdentityManagement.Model;
using Amazon.Runtime;
using Amazon.S3;
using LocalCloud.Core;
using LocalCloud.Services.Iam;
using LocalCloud.Services.S3;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>A real engine, the official SDK client and a raw HTTP client for the cases an SDK would repair or refuse.</summary>
public abstract class S3TestBase : IAsyncLifetime
{
    protected EngineFixture Engine = null!;
    public virtual async Task InitializeAsync() => Engine = await EngineFixture.StartAsync();
    public virtual async Task DisposeAsync() => await Engine.DisposeAsync();

    protected S3Service Service => Engine.Engine.Gateway.Services.OfType<S3Service>().Single();

    protected AmazonS3Client S3(AWSCredentials? credentials = null, Action<AmazonS3Config>? tweak = null)
    {
        var config = Engine.Configure(new AmazonS3Config { ForcePathStyle = true });
        tweak?.Invoke(config);
        return new AmazonS3Client(credentials ?? Engine.Root, config);
    }

    protected AmazonIdentityManagementServiceClient Iam() => new(Engine.Root, Engine.Configure(new AmazonIdentityManagementServiceConfig()));

    protected AWSCredentials Account(string account)
    {
        var (id, secret) = Engine.Engine.Services.Shared<CredentialStore>()!.RootKey(account);
        return new BasicAWSCredentials(id, secret);
    }

    protected async Task<AWSCredentials> UserAsync(string name, string? policy = null)
    {
        await Iam().CreateUserAsync(new CreateUserRequest { UserName = name });
        if (policy is not null) await Iam().PutUserPolicyAsync(new PutUserPolicyRequest { UserName = name, PolicyName = "inline", PolicyDocument = policy });
        var key = (await Iam().CreateAccessKeyAsync(new CreateAccessKeyRequest { UserName = name })).AccessKey;
        return new BasicAWSCredentials(key.AccessKeyId, key.SecretAccessKey);
    }

    protected static string Allow(string action, string resource = "*") => $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":{{System.Text.Json.JsonSerializer.Serialize(action.Split(','))}},"Resource":"{{resource}}"}]}""";

    protected static string AllowMany(string actions, params string[] resources) =>
        $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":{{System.Text.Json.JsonSerializer.Serialize(actions.Split(','))}},"Resource":{{System.Text.Json.JsonSerializer.Serialize(resources)}}}]}""";

    private int _counter;
    protected string NewName(string prefix = "bucket") => $"{prefix}-{Interlocked.Increment(ref _counter)}-{Guid.NewGuid():N}"[..Math.Min(40, prefix.Length + 40)];

    protected async Task<string> NewBucketAsync(AmazonS3Client? client = null, string? name = null)
    {
        name ??= NewName();
        await (client ?? S3()).PutBucketAsync(name);
        return name;
    }

    protected RawS3 Raw(AWSCredentials? credentials = null) => new(Engine, credentials ?? Engine.Root);

    /// <summary>Runs the lifecycle rules with the engine clock moved forward, then puts the clock back so signatures stay valid.</summary>
    protected async Task<int> AdvanceAsync(TimeSpan by)
    {
        var clock = Engine.Engine.Services.Clock;
        clock.Set(by);
        try { return await Service.RunLifecycleAsync(); }
        finally { clock.Set(TimeSpan.Zero); }
    }

    protected static byte[] RandomBytes(int length, int seed = 7)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    protected static async Task<byte[]> BytesAsync(Amazon.S3.Model.GetObjectResponse response)
    {
        using var memory = new MemoryStream();
        await response.ResponseStream.CopyToAsync(memory);
        return memory.ToArray();
    }

    protected static async Task<string> ReadAsync(Amazon.S3.Model.GetObjectResponse response)
    {
        using var reader = new StreamReader(response.ResponseStream);
        return await reader.ReadToEndAsync();
    }
}

/// <summary>Sends signed or anonymous requests over a plain socket, with exactly the target, host and headers given.</summary>
public sealed class RawS3(EngineFixture engine, AWSCredentials credentials)
{
    public sealed record Response(int Status, Dictionary<string, string> Headers, byte[] Body)
    {
        public string Text => Encoding.UTF8.GetString(Body);
        public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;
    }

    public static string Hex(byte[] data) => Convert.ToHexStringLower(data);

    public async Task<Response> SendAsync(string method, string rawTarget, string? host = null, Dictionary<string, string>? headers = null, byte[]? body = null, bool sign = true, string? payloadHash = null, string region = "us-east-1")
    {
        body ??= [];
        var port = engine.Engine.Port;
        var hostHeader = host ?? $"127.0.0.1:{port}";
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Host"] = hostHeader };
        foreach (var (k, v) in headers ?? []) all[k] = v;
        if (sign)
        {
            var creds = await credentials.GetCredentialsAsync();
            var now = engine.Engine.Services.Clock.Now.UtcDateTime;
            var amz = now.ToString("yyyyMMdd'T'HHmmss'Z'");
            var date = now.ToString("yyyyMMdd");
            all["x-amz-date"] = amz;
            all["x-amz-content-sha256"] = payloadHash ?? Hex(SHA256.HashData(body));
            var signedNames = all.Keys.Select(k => k.ToLowerInvariant()).OrderBy(k => k, StringComparer.Ordinal).ToList();
            var canonicalHeaders = string.Concat(signedNames.Select(n => n + ":" + all.First(p => p.Key.Equals(n, StringComparison.OrdinalIgnoreCase)).Value.Trim() + "\n"));
            var mark = rawTarget.IndexOf('?');
            var path = mark < 0 ? rawTarget : rawTarget[..mark];
            var query = mark < 0 ? "" : rawTarget[(mark + 1)..];
            var canonicalPath = string.Join('/', Uri.UnescapeDataString(path).Split('/').Select(SigV4.Encode));
            var canonicalQuery = string.Join('&', query.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => { var i = p.IndexOf('='); return i < 0 ? (p, "") : (p[..i], p[(i + 1)..]); })
                .Select(p => (K: SigV4.Encode(Uri.UnescapeDataString(p.Item1)), V: SigV4.Encode(Uri.UnescapeDataString(p.Item2)))).OrderBy(p => p.K, StringComparer.Ordinal).ThenBy(p => p.V, StringComparer.Ordinal).Select(p => p.K + "=" + p.V));
            var canonical = string.Join('\n', method, canonicalPath, canonicalQuery, canonicalHeaders, string.Join(';', signedNames), all["x-amz-content-sha256"]);
            var scope = $"{date}/{region}/s3/aws4_request";
            var toSign = string.Join('\n', "AWS4-HMAC-SHA256", amz, scope, Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))));
            var signature = Hex(HMACSHA256.HashData(SigV4.Key(creds.SecretKey, date, region, "s3"), Encoding.UTF8.GetBytes(toSign)));
            all["Authorization"] = $"AWS4-HMAC-SHA256 Credential={creds.AccessKey}/{scope}, SignedHeaders={string.Join(';', signedNames)}, Signature={signature}";
        }
        all["Content-Length"] = body.Length.ToString();
        all["Connection"] = "close";
        var head = new StringBuilder($"{method} {rawTarget} HTTP/1.1\r\n");
        foreach (var (k, v) in all) head.Append(k).Append(": ").Append(v).Append("\r\n");
        head.Append("\r\n");
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(head.ToString()));
        await stream.WriteAsync(body);
        return await ReadAsync(stream, method == "HEAD");
    }

    /// <summary>Sends the head and part of the body, then drops the connection.</summary>
    public async Task SendTruncatedAsync(string method, string rawTarget, int declaredLength, byte[] partial)
    {
        var port = engine.Engine.Port;
        var creds = await credentials.GetCredentialsAsync();
        var now = engine.Engine.Services.Clock.Now.UtcDateTime;
        var amz = now.ToString("yyyyMMdd'T'HHmmss'Z'");
        var date = now.ToString("yyyyMMdd");
        var host = $"127.0.0.1:{port}";
        var hash = "UNSIGNED-PAYLOAD";
        var names = new[] { "host", "x-amz-content-sha256", "x-amz-date" };
        var canonical = string.Join('\n', method, string.Join('/', Uri.UnescapeDataString(rawTarget).Split('/').Select(SigV4.Encode)), "", $"host:{host}\nx-amz-content-sha256:{hash}\nx-amz-date:{amz}\n", string.Join(';', names), hash);
        var scope = $"{date}/us-east-1/s3/aws4_request";
        var toSign = string.Join('\n', "AWS4-HMAC-SHA256", amz, scope, Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))));
        var signature = Hex(HMACSHA256.HashData(SigV4.Key(creds.SecretKey, date, "us-east-1", "s3"), Encoding.UTF8.GetBytes(toSign)));
        var head = $"{method} {rawTarget} HTTP/1.1\r\nHost: {host}\r\nx-amz-date: {amz}\r\nx-amz-content-sha256: {hash}\r\nContent-Length: {declaredLength}\r\n" +
                   $"Authorization: AWS4-HMAC-SHA256 Credential={creds.AccessKey}/{scope}, SignedHeaders={string.Join(';', names)}, Signature={signature}\r\n\r\n";
        using var client = new TcpClient { LingerState = new LingerOption(true, 0) };
        await client.ConnectAsync("127.0.0.1", port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(head));
        await stream.WriteAsync(partial);
        await stream.FlushAsync();
        await Task.Delay(300);
    }

    private static async Task<Response> ReadAsync(NetworkStream stream, bool head)
    {
        var all = new MemoryStream();
        await stream.CopyToAsync(all);
        var bytes = all.ToArray();
        var split = Find(bytes, "\r\n\r\n"u8) is var at and >= 0 ? at : throw new InvalidOperationException("No response head.");
        var lines = Encoding.UTF8.GetString(bytes, 0, split).Split("\r\n");
        var status = int.Parse(lines[0].Split(' ')[1]);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1)) { var i = line.IndexOf(':'); if (i > 0) headers[line[..i]] = line[(i + 1)..].Trim(); }
        var body = bytes[(split + 4)..];
        if (headers.TryGetValue("Transfer-Encoding", out var te) && te.Contains("chunked", StringComparison.OrdinalIgnoreCase)) body = Unchunk(body);
        if (head || status == 304) body = [];
        return new Response(status, headers, body);
    }

    private static byte[] Unchunk(byte[] data)
    {
        var result = new MemoryStream();
        var position = 0;
        while (position < data.Length)
        {
            var end = Find(data.AsSpan(position), "\r\n"u8);
            if (end < 0) break;
            var size = Convert.ToInt32(Encoding.ASCII.GetString(data, position, end).Split(';')[0], 16);
            position += end + 2;
            if (size == 0) break;
            result.Write(data, position, size);
            position += size + 2;
        }
        return result.ToArray();
    }

    private static int Find(ReadOnlySpan<byte> data, ReadOnlySpan<byte> pattern) => data.IndexOf(pattern);
}


/// <summary>Bitwise reference checksums, written independently of the service so a shared mistake cannot hide.</summary>
public static class TestHashes
{
    public static string Crc(string algorithm, byte[] data)
    {
        var (width, polynomial) = algorithm switch
        {
            "crc32" => (32, 0xEDB88320UL),
            "crc32c" => (32, 0x82F63B78UL),
            "crc64nvme" => (64, 0x9A6C9329AC4BC9B5UL),
            _ => throw new ArgumentException(algorithm),
        };
        var value = width == 32 ? 0xFFFFFFFFUL : ulong.MaxValue;
        foreach (var b in data)
        {
            value ^= b;
            for (var i = 0; i < 8; i++) value = (value & 1) != 0 ? (value >> 1) ^ polynomial : value >> 1;
        }
        value = ~value;
        if (width == 32) value &= 0xFFFFFFFFUL;
        var bytes = new byte[width / 8];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)(value >> (8 * (bytes.Length - 1 - i)));
        return Convert.ToBase64String(bytes);
    }
}
