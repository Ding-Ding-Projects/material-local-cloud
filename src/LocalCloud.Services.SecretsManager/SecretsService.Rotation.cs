using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalCloud.Core;

namespace LocalCloud.Services.SecretsManager;

public sealed partial class SecretsService
{
    private static readonly string[] Steps = ["createSecret", "setSecret", "testSecret", "finishSecret"];
    private static readonly Regex RatePattern = new(@"^rate\((\d{1,4}) days?\)$", RegexOptions.Compiled | RegexOptions.NonBacktracking);
    private static readonly Regex DurationPattern = new(@"^([1-9]|1[0-9]|2[0-4])h$", RegexOptions.Compiled | RegexOptions.NonBacktracking);
    private static readonly Regex LambdaPattern = new(@"^arn:aws:lambda:[a-z0-9-]+:\d{12}:function:[A-Za-z0-9-_]+(:[A-Za-z0-9-_$]+)?$", RegexOptions.Compiled | RegexOptions.NonBacktracking);

    private readonly ConcurrentDictionary<string, byte> _rotating = new();

    /// <summary>Turns the rotation rules of a request into a period in days, or null when there is none.</summary>
    private static (int? Days, string? Schedule, string? Duration) Rules(JsonObject? rules)
    {
        if (rules is null) return (null, null, null);
        var days = rules.Number("AutomaticallyAfterDays");
        var schedule = rules.Text("ScheduleExpression");
        var duration = rules.Text("Duration");
        if (days is not null && schedule is not null) throw Parameter("You can specify either AutomaticallyAfterDays or ScheduleExpression, not both.");
        if (days is not null && (days < 1 || days > 1000)) throw Parameter("AutomaticallyAfterDays must be between 1 and 1000.");
        if (duration is not null && !DurationPattern.IsMatch(duration)) throw Parameter("Duration must be a number of hours from 1h to 24h.");
        if (schedule is not null)
        {
            if (schedule.StartsWith("cron(", StringComparison.Ordinal)) throw AwsException.NotBuilt("secretsmanager", "RotateSecret with a cron schedule");
            if (RatePattern.Match(schedule) is not { Success: true } m || int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) is < 1 or > 1000)
                throw Parameter("ScheduleExpression must look like rate(4 days).");
        }
        return (days is null ? null : (int)days, schedule, duration);
    }

    private static int? PeriodDays(SecretEntity s) =>
        s.RotationDays ?? (s.RotationSchedule is { } sch && RatePattern.Match(sch) is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null);

    private JsonObject RotateSecret(AwsContext c)
    {
        var id = Required(c, "SecretId");
        var token = Token(c);
        var lambda = c.Json.Text("RotationLambdaARN");
        if (lambda is not null && !LambdaPattern.IsMatch(lambda)) throw Parameter("RotationLambdaARN is not a valid function ARN.");
        var (days, schedule, duration) = Rules(c.Json.Object("RotationRules"));
        var now = c.Json.Flag("RotateImmediately") != false;
        var found = Use(c, id, "RotateSecret");
        if (c.Json.Object("RotationRules") is not null || lambda is not null) c.Authorize("secretsmanager:RotateSecret", found.Secret.Arn);
        var arn = lambda ?? found.Secret.RotationLambda ?? throw Invalid("No Lambda rotation function ARN is associated with this secret.");
        string versionId = token;
        found.Store.Write(s =>
        {
            var secret = s.Get<SecretEntity>("secret", found.Secret.Name) ?? throw NotFound();
            if (secret.Deleted is not null) throw Invalid("You can't perform this operation on the secret because it was marked for deletion.");
            secret.RotationLambda = arn;
            if (days is not null || schedule is not null)
            {
                (secret.RotationDays, secret.RotationSchedule, secret.RotationDuration) = (days, schedule, duration);
                secret.RotationEnabled = true;
            }
            else if (duration is not null) secret.RotationDuration = duration;
            if (secret.RotationEnabled && PeriodDays(secret) is { } period) secret.NextRotation = c.Now.AddDays(period);
            if (now)
            {
                // A rotation that was started and never finished is tried again instead of starting a second one.
                var open = secret.Versions.Values.FirstOrDefault(v => v.Stages.Contains(Pending));
                if (open is not null) versionId = open.Id;
                else if (!secret.Versions.ContainsKey(token))
                {
                    secret.Versions[token] = new SecretVersion { Id = token, Created = c.Now };
                    Attach(secret, token, Pending);
                }
                else versionId = token;
            }
            secret.Changed = c.Now;
            s.Put("secret", secret.Name, secret);
        });
        if (now)
        {
            var (account, region, name, secretArn) = (found.Secret.Account, found.Secret.Region, found.Secret.Name, found.Secret.Arn);
            var started = versionId;
            _ = Task.Run(() => RotateAsync(account, region, name, started, secretArn));
        }
        var body = new JsonObject { ["ARN"] = found.Secret.Arn, ["Name"] = found.Secret.Name };
        if (now) body["VersionId"] = versionId;
        return body;
    }

    private JsonObject CancelRotation(AwsContext c)
    {
        var found = Use(c, Required(c, "SecretId"), "CancelRotateSecret");
        found.Store.Write(s =>
        {
            var secret = s.Get<SecretEntity>("secret", found.Secret.Name) ?? throw NotFound();
            secret.RotationEnabled = false;
            secret.NextRotation = null;
            s.Put("secret", secret.Name, secret);
        });
        return new JsonObject { ["ARN"] = found.Secret.Arn, ["Name"] = found.Secret.Name };
    }

    /// <summary>Starts a due rotation from the schedule and waits for it, so the engine clock tests are deterministic.</summary>
    private void RunRotation(string account, string region, string name, string token, string arn)
    {
        var store = Store(account, region);
        var now = _engine.Clock.Now;
        var started = false;
        store.Write(s =>
        {
            if (s.Get<SecretEntity>("secret", name) is not { } secret || secret.Deleted is not null || !secret.RotationEnabled || secret.NextRotation > now) return;
            var open = secret.Versions.Values.FirstOrDefault(v => v.Stages.Contains(Pending));
            if (open is null)
            {
                secret.Versions[token] = new SecretVersion { Id = token, Created = now };
                Attach(secret, token, Pending);
            }
            else token = open.Id;
            if (PeriodDays(secret) is { } period) secret.NextRotation = now.AddDays(period);
            s.Put("secret", name, secret);
            started = true;
        });
        if (started) RotateAsync(account, region, name, token, arn).GetAwaiter().GetResult();
    }

    /// <summary>Calls the rotation function for the four steps in order and records the result.</summary>
    private async Task RotateAsync(string account, string region, string name, string token, string arn)
    {
        if (!_rotating.TryAdd(arn, 0)) return;
        try
        {
            var store = Store(account, region);
            var lambda = store.Read(s => s.Get<SecretEntity>("secret", name))?.RotationLambda;
            if (lambda is null) return;
            try
            {
                foreach (var step in Steps)
                {
                    var payload = new JsonObject { ["Step"] = step, ["SecretId"] = arn, ["ClientRequestToken"] = token }.ToJsonString();
                    await _engine.Targets.SendAsync(new TargetDispatcher.Delivery
                    {
                        TargetArn = lambda, SourceArn = arn, SourceService = "secretsmanager", Payload = payload, WaitForResult = true,
                        Caller = Principal.Service("secretsmanager", account),
                    });
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _engine.Log.Add(new RequestRecord(Guid.NewGuid().ToString(), _engine.Clock.Now, "secretsmanager", "rotation-error", "", "", "", "", "", 500, 0, 0, e.GetType().Name + ": " + e.Message, []));
                return;
            }
            store.Write(s =>
            {
                if (s.Get<SecretEntity>("secret", name) is not { } secret || !secret.Versions.TryGetValue(token, out var version)) return;
                if (!version.Stages.Contains(Current)) return;
                version.Stages.Remove(Pending);
                secret.LastRotated = _engine.Clock.Now;
                secret.Changed = secret.LastRotated.Value;
                if (secret.RotationEnabled && PeriodDays(secret) is { } period) secret.NextRotation = _engine.Clock.Now.AddDays(period);
                s.Put("secret", name, secret);
            });
        }
        finally { _rotating.TryRemove(arn, out _); }
    }
}
