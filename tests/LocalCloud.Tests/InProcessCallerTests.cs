using System.Text;
using System.Text.Json.Nodes;
using LocalCloud.Core;
using LocalCloud.Services.Iam;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>Calls between services go through the same checks as a network request, minus the network.</summary>
public sealed class InProcessCallerTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    private InProcessCaller Caller => _engine.Engine.Services.Shared<InProcessCaller>()!;
    private CredentialStore Credentials => _engine.Engine.Services.Shared<CredentialStore>()!;
    private const string Account = "000000000000";

    public async Task InitializeAsync() => _engine = await EngineFixture.StartAsync();
    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private Principal Root() => Principal.Root(Account);

    private Principal LimitedUser()
    {
        var account = Credentials.Account(Account);
        var user = new UserEntity { Name = "limited" };
        account.Write(s => { s.Put("user", user.Name, user); });
        var principal = Credentials.ForUser(Account, user);
        Assert.NotNull(principal);
        return principal;
    }

    [Fact]
    public async Task The_account_owner_can_call_a_service_and_read_the_reply()
    {
        var created = await Caller.CallJsonAsync(Root(), "us-east-1", "sqs", "CreateQueue", new JsonObject { ["QueueName"] = "in-process" });
        Assert.EndsWith("/in-process", created["QueueUrl"]!.GetValue<string>());
        var attributes = await Caller.CallJsonAsync(Root(), "us-east-1", "sqs", "GetQueueAttributes", new JsonObject { ["QueueUrl"] = created["QueueUrl"]!.GetValue<string>(), ["AttributeNames"] = new JsonArray("QueueArn") });
        Assert.EndsWith(":in-process", attributes["Attributes"]!["QueueArn"]!.GetValue<string>());
    }

    [Fact]
    public async Task Authorization_is_really_applied_to_the_calling_principal()
    {
        var nobody = LimitedUser();
        var error = await Assert.ThrowsAsync<AwsException>(() => Caller.CallJsonAsync(nobody, "us-east-1", "sqs", "CreateQueue", new JsonObject { ["QueueName"] = "forbidden" }));
        Assert.Contains("AccessDenied", error.Code);
        Assert.Contains(error.Status, new[] { 400, 403 });
        Assert.Empty(await ListQueuesAsync());
    }

    private async Task<List<string>> ListQueuesAsync()
    {
        var listed = await Caller.CallJsonAsync(Root(), "us-east-1", "sqs", "ListQueues");
        return (listed["QueueUrls"] as JsonArray ?? []).Select(u => u!.GetValue<string>()).ToList();
    }

    [Fact]
    public async Task Service_errors_arrive_as_typed_exceptions()
    {
        var missing = await Assert.ThrowsAsync<AwsException>(() => Caller.CallJsonAsync(Root(), "us-east-1", "sqs", "GetQueueAttributes",
            new JsonObject { ["QueueUrl"] = "http://127.0.0.1/000000000000/nothing", ["AttributeNames"] = new JsonArray("All") }));
        Assert.Contains("QueueDoesNotExist", missing.Code);
        var invalid = await Assert.ThrowsAsync<AwsException>(() => Caller.CallJsonAsync(Root(), "us-east-1", "sqs", "CreateQueue", new JsonObject { ["QueueName"] = "not valid!" }));
        Assert.Equal(400, invalid.Status);
        var gone = await Assert.ThrowsAsync<AwsException>(() => Caller.CallRestAsync(Root(), "us-east-1", "s3", "GET", "/no-such-bucket/key"));
        Assert.Equal("NoSuchBucket", gone.Code);
    }

    [Fact]
    public async Task A_service_that_is_missing_or_speaks_another_protocol_is_refused()
    {
        Assert.False(Caller.Has("nonexistent"));
        Assert.True(Caller.Has("sqs"));
        var none = await Assert.ThrowsAsync<AwsException>(() => Caller.CallJsonAsync(Root(), "us-east-1", "nonexistent", "Anything"));
        Assert.Equal(501, none.Status);
        var wrong = await Assert.ThrowsAsync<AwsException>(() => Caller.CallJsonAsync(Root(), "us-east-1", "s3", "ListBuckets"));
        Assert.Equal(501, wrong.Status);
        await Assert.ThrowsAsync<AwsException>(() => Caller.CallQueryAsync(Root(), "us-east-1", "dynamodb", "ListTables"));
    }

    [Fact]
    public async Task Rest_calls_carry_a_body_and_return_headers_and_status()
    {
        await Caller.CallRestAsync(Root(), "us-east-1", "s3", "PUT", "/inproc-bucket");
        var put = await Caller.CallRestAsync(Root(), "us-east-1", "s3", "PUT", "/inproc-bucket/hello.txt", null, [new("Content-Type", "text/plain")], Encoding.UTF8.GetBytes("hello world"));
        Assert.Equal(200, put.Status);
        Assert.True(put.Headers.ContainsKey("ETag"));
        var got = await Caller.CallRestAsync(Root(), "us-east-1", "s3", "GET", "/inproc-bucket/hello.txt");
        Assert.Equal("hello world", got.Text);
        Assert.Equal("text/plain", got.Headers["Content-Type"]);
        var head = await Caller.CallRestAsync(Root(), "us-east-1", "s3", "HEAD", "/inproc-bucket/hello.txt");
        Assert.Equal(200, head.Status);
    }

    [Fact]
    public async Task A_call_that_is_already_cancelled_does_nothing()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Caller.CallJsonAsync(Root(), "us-east-1", "sqs", "CreateQueue", new JsonObject { ["QueueName"] = "never-made" }, cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Caller.CallRestAsync(Root(), "us-east-1", "s3", "PUT", "/never-bucket", cancel: cancelled.Token));
        Assert.DoesNotContain(await ListQueuesAsync(), q => q.EndsWith("never-made", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Concurrent_calls_do_not_share_state()
    {
        var names = Enumerable.Range(0, 20).Select(i => "concurrent-" + i).ToList();
        await Task.WhenAll(names.Select(n => Caller.CallJsonAsync(Root(), "us-east-1", "sqs", "CreateQueue", new JsonObject { ["QueueName"] = n })));
        var urls = await ListQueuesAsync();
        Assert.Equal(names.Count, urls.Count);
        Assert.All(names, n => Assert.Contains(urls, u => u.EndsWith("/" + n, StringComparison.Ordinal)));
    }
}
