using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Amazon.SecretsManager;
using Amazon.SecretsManager.Model;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>Rotation: the four steps, the schedule, failures and the rules around them.</summary>
public sealed class SecretsRotationTests : IAsyncLifetime
{
    private const string Function = "arn:aws:lambda:us-east-1:000000000000:function:rotator";

    private EngineFixture _engine = null!;
    private AmazonSecretsManagerClient _sm = null!;
    private readonly ConcurrentQueue<(string Step, string Secret, string Token)> _calls = new();
    private int _generation;

    public async Task InitializeAsync()
    {
        _engine = await EngineFixture.StartAsync();
        _sm = _engine.Secrets();
    }

    public async Task DisposeAsync() => await _engine.DisposeAsync();

    /// <summary>A stand-in for the rotation function that does what a real one does, through the public API.</summary>
    private void RegisterFunction(bool callBack = true, string? failAt = null)
    {
        _engine.Engine.Services.Targets.Register("lambda", async (d, _) =>
        {
            var e = JsonNode.Parse(d.Payload)!;
            var (step, arn, token) = (e["Step"]!.GetValue<string>(), e["SecretId"]!.GetValue<string>(), e["ClientRequestToken"]!.GetValue<string>());
            _calls.Enqueue((step, arn, token));
            Assert.Equal("secretsmanager", d.SourceService);
            if (step == failAt) throw new InvalidOperationException("the function failed at " + step);
            if (!callBack) return null;
            var client = _engine.Secrets();
            if (step == "createSecret")
            {
                // A real function first checks whether an earlier attempt already made the pending value.
                try { await client.GetSecretValueAsync(new GetSecretValueRequest { SecretId = arn, VersionId = token, VersionStage = "AWSPENDING" }); return null; }
                catch (ResourceNotFoundException) { }
                await client.PutSecretValueAsync(new PutSecretValueRequest { SecretId = arn, ClientRequestToken = token, SecretString = "rotated-" + Interlocked.Increment(ref _generation), VersionStages = ["AWSPENDING"] });
            }
            if (step == "finishSecret")
            {
                var map = (await client.DescribeSecretAsync(new DescribeSecretRequest { SecretId = arn })).VersionIdsToStages;
                var current = map.First(p => p.Value.Contains("AWSCURRENT")).Key;
                if (current != token)
                    await client.UpdateSecretVersionStageAsync(new UpdateSecretVersionStageRequest { SecretId = arn, VersionStage = "AWSCURRENT", MoveToVersionId = token, RemoveFromVersionId = current });
            }
            return null;
        });
    }

    private async Task WaitForRotationAsync(string id, int count = 1)
    {
        for (var i = 0; i < 200; i++)
        {
            await Task.Delay(50);
            if (_calls.Count >= 4 * count && (await _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = id })).LastRotatedDate is not null) return;
        }
        Assert.Fail("The rotation did not finish.");
    }

    [Fact]
    public async Task Rotating_now_runs_the_four_steps_in_order_and_makes_the_new_version_current()
    {
        RegisterFunction();
        var created = await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "rot", SecretString = "original" });
        var token = SecretsKit.Token();
        var rotate = await _sm.RotateSecretAsync(new RotateSecretRequest { SecretId = "rot", RotationLambdaARN = Function, ClientRequestToken = token, RotationRules = new RotationRulesType { AutomaticallyAfterDays = 7 } });
        Assert.Equal(token, rotate.VersionId);
        await WaitForRotationAsync("rot");

        Assert.Equal(["createSecret", "setSecret", "testSecret", "finishSecret"], _calls.Select(c => c.Step));
        Assert.All(_calls, c => { Assert.Equal(created.ARN, c.Secret); Assert.Equal(token, c.Token); });
        Assert.Equal("rotated-1", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "rot" })).SecretString);
        Assert.Equal("original", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "rot", VersionStage = "AWSPREVIOUS" })).SecretString);
        var described = await _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "rot" });
        Assert.True(described.RotationEnabled);
        Assert.Equal(Function, described.RotationLambdaARN);
        Assert.Equal(7, described.RotationRules.AutomaticallyAfterDays);
        Assert.NotNull(described.LastRotatedDate);
        Assert.NotNull(described.NextRotationDate);
        Assert.DoesNotContain(described.VersionIdsToStages.Values, stages => stages.Contains("AWSPENDING"));
    }

    [Fact]
    public async Task A_pending_version_has_no_value_until_the_function_provides_one()
    {
        RegisterFunction(callBack: false);
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "pending", SecretString = "original" });
        var rotate = await _sm.RotateSecretAsync(new RotateSecretRequest { SecretId = "pending", RotationLambdaARN = Function });
        for (var i = 0; i < 100 && _calls.Count < 4; i++) await Task.Delay(50);
        Assert.Equal(4, _calls.Count);
        Assert.Equal("original", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "pending" })).SecretString);
        Assert.Equal("ResourceNotFoundException", await SecurityKit.CodeOf(() => _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "pending", VersionStage = "AWSPENDING" })));
        Assert.Null((await _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "pending" })).LastRotatedDate);
        Assert.Equal(["AWSPENDING"], (await _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "pending" })).VersionIdsToStages[rotate.VersionId]);
    }

    [Fact]
    public async Task A_failed_step_leaves_the_secret_alone_and_the_next_attempt_reuses_the_pending_version()
    {
        RegisterFunction(failAt: "setSecret");
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "fails", SecretString = "original" });
        var first = await _sm.RotateSecretAsync(new RotateSecretRequest { SecretId = "fails", RotationLambdaARN = Function });
        for (var i = 0; i < 100 && _calls.Count < 2; i++) await Task.Delay(50);
        await Task.Delay(200);
        Assert.Equal(["createSecret", "setSecret"], _calls.Select(c => c.Step));
        Assert.Equal("original", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "fails" })).SecretString);
        Assert.Null((await _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "fails" })).LastRotatedDate);

        RegisterFunction();
        var again = await _sm.RotateSecretAsync(new RotateSecretRequest { SecretId = "fails" });
        Assert.Equal(first.VersionId, again.VersionId);
        await WaitForRotationAsync("fails", 1);
        Assert.StartsWith("rotated-", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "fails" })).SecretString);
    }

    [Fact]
    public async Task The_schedule_rotates_when_the_engine_clock_reaches_it_and_stops_when_cancelled()
    {
        RegisterFunction(callBack: false);
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "scheduled", SecretString = "original" });
        var rotate = await _sm.RotateSecretAsync(new RotateSecretRequest { SecretId = "scheduled", RotationLambdaARN = Function, RotateImmediately = false, RotationRules = new RotationRulesType { ScheduleExpression = "rate(2 days)" } });
        Assert.Null(rotate.VersionId);
        Assert.Empty(_calls);
        Assert.True((await _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "scheduled" })).RotationEnabled);

        _engine.Advance(TimeSpan.FromDays(1));
        Assert.Empty(_calls);
        _engine.Advance(TimeSpan.FromDays(3));
        Assert.Equal(["createSecret", "setSecret", "testSecret", "finishSecret"], _calls.Select(c => c.Step));

        // The next run is two days after the one that just started, not at once.
        _engine.Advance(TimeSpan.FromDays(4));
        Assert.Equal(4, _calls.Count);
        _engine.Advance(TimeSpan.FromDays(8));
        Assert.Equal(8, _calls.Count);

        await _sm.CancelRotateSecretAsync(new CancelRotateSecretRequest { SecretId = "scheduled" });
        Assert.False((await _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "scheduled" })).RotationEnabled);
        _engine.Advance(TimeSpan.FromDays(30));
        Assert.Equal(8, _calls.Count);
    }

    [Fact]
    public async Task Rotation_rules_are_checked()
    {
        RegisterFunction();
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "rules", SecretString = "x" });
        Assert.Equal("InvalidRequestException", await SecurityKit.CodeOf(() => _sm.RotateSecretAsync(new RotateSecretRequest { SecretId = "rules" })));
        Assert.Equal("InvalidParameterException", await SecurityKit.CodeOf(() => _sm.RotateSecretAsync(new RotateSecretRequest { SecretId = "rules", RotationLambdaARN = "not-an-arn" })));
        Assert.Equal("InvalidParameterException", await SecurityKit.CodeOf(() => _sm.RotateSecretAsync(new RotateSecretRequest { SecretId = "rules", RotationLambdaARN = Function, RotateImmediately = false, RotationRules = new RotationRulesType { AutomaticallyAfterDays = 0 } })));
        Assert.Equal("InvalidParameterException", await SecurityKit.CodeOf(() => _sm.RotateSecretAsync(new RotateSecretRequest { SecretId = "rules", RotationLambdaARN = Function, RotateImmediately = false, RotationRules = new RotationRulesType { AutomaticallyAfterDays = 3, ScheduleExpression = "rate(3 days)" } })));
        Assert.Equal("InvalidParameterException", await SecurityKit.CodeOf(() => _sm.RotateSecretAsync(new RotateSecretRequest { SecretId = "rules", RotationLambdaARN = Function, RotateImmediately = false, RotationRules = new RotationRulesType { ScheduleExpression = "every day" } })));
        Assert.Equal("InvalidParameterException", await SecurityKit.CodeOf(() => _sm.RotateSecretAsync(new RotateSecretRequest { SecretId = "rules", RotationLambdaARN = Function, RotateImmediately = false, RotationRules = new RotationRulesType { AutomaticallyAfterDays = 3, Duration = "30h" } })));
        Assert.Equal("NotImplemented", await SecurityKit.CodeOf(() => _sm.RotateSecretAsync(new RotateSecretRequest { SecretId = "rules", RotationLambdaARN = Function, RotateImmediately = false, RotationRules = new RotationRulesType { ScheduleExpression = "cron(0 8 * * ? *)" } })));
        Assert.Empty(_calls);
    }
}
