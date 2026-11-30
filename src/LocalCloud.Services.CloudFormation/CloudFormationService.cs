using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LocalCloud.Core;
using LocalCloud.Services.CloudFormation.Providers;
using LocalCloud.Services.CloudFormation.Template;
using LocalCloud.Services.Iam;

namespace LocalCloud.Services.CloudFormation;

/// <summary>
/// CloudFormation: stacks, change sets, exports, policies and drift. Stacks deploy in the background through a
/// durable state machine that resumes, or rolls back, after the engine restarts.
/// </summary>
public sealed partial class CloudFormationService : IAwsService, IBackgroundWork, IDisposable
{
    private readonly EngineServices _engine;
    private readonly Dictionary<string, Func<AwsContext, Task<object?[]>>> _operations;
    private readonly ConcurrentDictionary<string, (string Account, string Region)> _locations = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task> _running = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _signal = new(0);
    private CancellationToken _stop;
    private readonly NestedStackProvider _nested;

    /// <summary>A test seam: called before a resource is provisioned, so a test can hold a deployment in the middle.</summary>
    internal static Func<string, string, CancellationToken, Task>? BeforeResource;

    /// <summary>A test seam: called after a resource exists but before the stack records it, the moment a stopped engine is most likely to double-create.</summary>
    internal static Func<string, string, CancellationToken, Task>? AfterResource;

    internal static void ResetHooks() { BeforeResource = null; AfterResource = null; }

    public CloudFormationService(EngineServices engine)
    {
        _engine = engine;
        _nested = new NestedStackProvider(this);
        _operations = new(StringComparer.Ordinal)
        {
            ["CreateStack"] = CreateStack,
            ["UpdateStack"] = UpdateStack,
            ["DeleteStack"] = DeleteStack,
            ["DescribeStacks"] = DescribeStacks,
            ["ListStacks"] = ListStacks,
            ["DescribeStackEvents"] = DescribeStackEvents,
            ["DescribeStackResource"] = DescribeStackResource,
            ["DescribeStackResources"] = DescribeStackResources,
            ["ListStackResources"] = ListStackResources,
            ["GetTemplate"] = GetTemplate,
            ["GetTemplateSummary"] = GetTemplateSummary,
            ["ValidateTemplate"] = ValidateTemplate,
            ["CreateChangeSet"] = CreateChangeSet,
            ["DescribeChangeSet"] = DescribeChangeSet,
            ["ListChangeSets"] = ListChangeSets,
            ["ExecuteChangeSet"] = ExecuteChangeSet,
            ["DeleteChangeSet"] = DeleteChangeSet,
            ["ListExports"] = ListExports,
            ["ListImports"] = ListImports,
            ["SetStackPolicy"] = SetStackPolicy,
            ["GetStackPolicy"] = GetStackPolicy,
            ["UpdateTerminationProtection"] = UpdateTerminationProtection,
            ["ContinueUpdateRollback"] = ContinueUpdateRollback,
            ["CancelUpdateStack"] = CancelUpdateStack,
            ["DetectStackDrift"] = DetectStackDrift,
            ["DetectStackResourceDrift"] = DetectStackResourceDrift,
            ["DescribeStackDriftDetectionStatus"] = DescribeDriftStatus,
            ["DescribeStackResourceDrifts"] = DescribeStackResourceDrifts,
        };
    }

    public string Name => "cloudformation";
    public IReadOnlyList<WireProtocol> Protocols { get; } = [WireProtocol.Query];
    public IReadOnlyList<string> Targets { get; } = [];
    public string XmlNamespace => "http://cloudformation.amazonaws.com/doc/2010-05-15/";
    public IReadOnlyCollection<string> Operations => _operations.Keys;

    public async Task HandleAsync(AwsContext c)
    {
        if (!_operations.TryGetValue(c.Operation, out var handler)) throw AwsException.NotBuilt("cloudformation", c.Operation);
        _locations[c.AccountId + "/" + c.Region] = (c.AccountId, c.Region);
        var content = await handler(c);
        await c.WriteQueryAsync(c.Operation, content);
    }

    public void Dispose() => _signal.Dispose();

    // ---- plumbing ----

    private static AwsException Bad(string message) => new("ValidationError", message);
    private InProcessCaller Caller => _engine.Shared<InProcessCaller>() ?? throw new AwsException("InternalFailure", "The in-process caller is not available.", 500);
    private ServiceStore Store(string account, string region) => _engine.Stores.Get(account, region, "cloudformation");
    private ServiceStore Store(AwsContext c) => Store(c.AccountId, c.Region);
    private static string StackArn(string region, string account, string name, string id = "*") => $"arn:aws:cloudformation:{region}:{account}:stack/{name}/{id}";

    private static readonly Regex StackNamePattern = new("^[A-Za-z][A-Za-z0-9-]{0,127}$", RegexOptions.Compiled);

    private string Seal(string text, string stackId) => _engine.Keys.Seal(Encoding.UTF8.GetBytes(text), "cfn:" + stackId);
    private string Unseal(string sealedText, string stackId) => Encoding.UTF8.GetString(_engine.Keys.Open(sealedText, "cfn:" + stackId));

    private static CallerDoc CallerOf(Principal p)
    {
        if (p.IsRoot) return new CallerDoc { Kind = "root", Account = p.AccountId };
        if (p.RoleArn is { } role) return new CallerDoc { Kind = "role", Name = role[(role.LastIndexOf('/') + 1)..], Account = p.AccountId };
        if (p.UserName is { } user) return new CallerDoc { Kind = "user", Name = user, Account = p.AccountId };
        throw AwsException.Denied("Only a user, a role or the account owner can manage stacks.");
    }

    /// <summary>The identity a stack acts as: its service role when it has one, otherwise whoever started it.</summary>
    internal Principal PrincipalOf(CallerDoc caller, string? roleArn)
    {
        var credentials = _engine.Shared<CredentialStore>() ?? throw new AwsException("InternalFailure", "The credential store is not available.", 500);
        if (roleArn is not null) return RolePrincipal(credentials, roleArn);
        switch (caller.Kind)
        {
            case "root": return Principal.Root(caller.Account);
            case "user":
                var user = credentials.Account(caller.Account).Read(s => s.Get<UserEntity>("user", caller.Name)) ?? throw AwsException.Denied($"The user {caller.Name} that started this stack no longer exists.");
                return credentials.ForUser(caller.Account, user);
            default:
                var role = credentials.Account(caller.Account).Read(s => s.Get<RoleEntity>("role", caller.Name)) ?? throw AwsException.Denied($"The role {caller.Name} that started this stack no longer exists.");
                return credentials.ForSession(new SessionKey { Account = caller.Account, Role = role.Name, Arn = $"arn:aws:sts::{caller.Account}:assumed-role/{role.Name}/cloudformation", UserId = role.Id + ":cloudformation" })
                    ?? throw AwsException.Denied("The role could not be resolved.");
        }
    }

    private static Principal RolePrincipal(CredentialStore credentials, string roleArn)
    {
        var match = Regex.Match(roleArn, @"^arn:aws:iam::(\d{12}):role/(.+)$");
        if (!match.Success) throw Bad($"Role {roleArn} is invalid or cannot be assumed");
        var account = match.Groups[1].Value;
        var name = match.Groups[2].Value[(match.Groups[2].Value.LastIndexOf('/') + 1)..];
        var role = credentials.Account(account).Read(s => s.Get<RoleEntity>("role", name));
        if (role is null || !role.Trust.Contains("cloudformation.amazonaws.com", StringComparison.Ordinal)) throw Bad($"Role {roleArn} is invalid or cannot be assumed");
        return credentials.ForSession(new SessionKey { Account = account, Role = name, Arn = $"arn:aws:sts::{account}:assumed-role/{name}/AWSCloudFormation", UserId = role.Id + ":AWSCloudFormation" })
            ?? throw Bad($"Role {roleArn} is invalid or cannot be assumed");
    }

    private void Event(ServiceStore.Session s, StackDoc d, string logical, string? physical, string type, string status, string? reason)
    {
        d.EventSeq++;
        s.Put("event", $"{d.StackId}/{d.EventSeq:D10}", new EventDoc
        {
            StackId = d.StackId, StackName = d.Name, EventId = Guid.NewGuid().ToString(), Logical = logical, Physical = physical, Type = type, Time = _engine.Clock.Now,
            Status = status, Reason = reason, Token = d.Operation?.Token,
        });
    }

    private void StackEvent(ServiceStore.Session s, StackDoc d, string? reason = null) => Event(s, d, d.Name, d.StackId, "AWS::CloudFormation::Stack", d.Status, reason);

    private static StackDoc? Find(ServiceStore.Session s, string nameOrId)
    {
        if (nameOrId.StartsWith("arn:aws:cloudformation:", StringComparison.Ordinal)) return s.Get<StackDoc>("stack", nameOrId);
        return s.Get<StackNameDoc>("stackname", nameOrId) is { } index ? s.Get<StackDoc>("stack", index.StackId) : null;
    }

    private static StackDoc Require(ServiceStore.Session s, string nameOrId) =>
        Find(s, nameOrId) ?? throw Bad($"Stack with id {nameOrId} does not exist");

    private static void Save(ServiceStore.Session s, StackDoc d) => s.Put("stack", d.StackId, d);

    private sealed class StackNameDoc { public string StackId { get; set; } = ""; }
    private sealed class ActiveDoc { public bool Active { get; set; } = true; }

    private void Activate(ServiceStore.Session s, StackDoc d) => s.Put("active", d.StackId, new ActiveDoc());

    private void Kick(string account, string region)
    {
        _locations[account + "/" + region] = (account, region);
        try { _signal.Release(); }
        catch (ObjectDisposedException) { }
    }

    private static string Iso(DateTimeOffset time) => Wire.Iso(time);

    // ---- background loop ----

    public async Task RunAsync(CancellationToken stop)
    {
        _stop = stop;
        foreach (var (account, region) in _engine.Stores.Locations("cloudformation")) _locations[account + "/" + region] = (account, region);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                foreach (var (account, region) in _locations.Values.ToList())
                {
                    var store = Store(account, region);
                    foreach (var id in store.Read(s => s.Query("SELECT id FROM documents WHERE kind='active'", r => r.GetString(0))))
                    {
                        if (_running.ContainsKey(id)) continue;
                        var task = Task.Run(async () =>
                        {
                            try { await RunStackAsync(account, region, id); }
                            catch (OperationCanceledException) { }
                            catch (Exception e) when (e is not OutOfMemoryException) { Fail(account, region, id, e); }
                            finally { _running.TryRemove(id, out _); }
                        }, CancellationToken.None);
                        _running[id] = task;
                    }
                }
                try { await _signal.WaitAsync(TimeSpan.FromMilliseconds(400), stop); }
                catch (OperationCanceledException) { break; }
            }
        }
        finally
        {
            try { await Task.WhenAll(_running.Values).WaitAsync(TimeSpan.FromSeconds(8)); }
            catch (Exception e) when (e is TimeoutException or OperationCanceledException) { }
        }
    }

    /// <summary>An unexpected error in the runner itself. The stack is failed with that reason so it never hangs in progress.</summary>
    private void Fail(string account, string region, string id, Exception e)
    {
        try
        {
            Store(account, region).Write(s =>
            {
                var d = s.Get<StackDoc>("stack", id);
                if (d?.Operation is not { } op) return;
                op.Failure ??= "Internal failure: " + e.Message;
                foreach (var t in op.Tasks.Where(t => t.State == "Running")) { t.State = "Failed"; t.Error = op.Failure; }
                Save(s, d);
            });
        }
        catch (Exception inner) when (inner is not OutOfMemoryException) { _ = inner; }
    }

    // ---- request parsing ----

    private static List<ParameterRequest> ReadParameters(AwsContext c) => c.Query.Structures("Parameters").Select(p => new ParameterRequest(p.Required("ParameterKey"), p["ParameterValue"], p["UsePreviousValue"] == "true")).ToList();

    private sealed record ParameterRequest(string Key, string? Value, bool UsePrevious);

    private static Dictionary<string, string> ReadTags(AwsContext c)
    {
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var t in c.Query.Structures("Tags"))
        {
            var key = t.Required("Key");
            if (key.StartsWith("aws:", StringComparison.OrdinalIgnoreCase)) throw Bad("Tag keys starting with 'aws:' are reserved.");
            if (!tags.TryAdd(key, t["Value"] ?? "")) throw Bad("Duplicate tag keys are not allowed.");
        }
        if (tags.Count > 50) throw Bad("A stack may have at most 50 tags.");
        return tags;
    }

    private static List<string> ReadCapabilities(AwsContext c)
    {
        var list = c.Query.List("Capabilities");
        foreach (var capability in list) if (!Planner.SupportedCapability(capability)) throw Bad($"Value '{capability}' at 'capabilities' failed to satisfy constraint: Member must satisfy enum value set: [CAPABILITY_IAM, CAPABILITY_NAMED_IAM, CAPABILITY_AUTO_EXPAND]");
        return list;
    }

    private static void CheckCapabilities(TemplatePlan plan, IReadOnlyCollection<string> supplied)
    {
        var missing = new List<string>();
        if (plan.Capabilities.Contains("CAPABILITY_NAMED_IAM") && !supplied.Contains("CAPABILITY_NAMED_IAM")) missing.Add("CAPABILITY_NAMED_IAM");
        else if (plan.Capabilities.Contains("CAPABILITY_IAM") && !supplied.Contains("CAPABILITY_IAM") && !supplied.Contains("CAPABILITY_NAMED_IAM")) missing.Add("CAPABILITY_IAM");
        if (missing.Count > 0) throw new AwsException("InsufficientCapabilitiesException", $"Requires capabilities : [{string.Join(", ", missing)}]");
    }

    private async Task<string> TemplateTextAsync(AwsContext c, StackDoc? previous, string? changeSetTemplate = null)
    {
        var body = c.Query["TemplateBody"];
        var url = c.Query["TemplateURL"];
        var usePrevious = c.Query["UsePreviousTemplate"] == "true";
        if ((body is null ? 0 : 1) + (url is null ? 0 : 1) + (usePrevious ? 1 : 0) != 1) throw Bad("Exactly one of TemplateBody, TemplateURL or UsePreviousTemplate must be specified.");
        if (usePrevious) return previous?.Template ?? changeSetTemplate ?? throw Bad("UsePreviousTemplate needs an existing stack.");
        return body ?? await FetchTemplateAsync(c.Principal, c.Region, url!, c.Cancel);
    }

    /// <summary>Templates may only come from the local S3 service: nothing here opens a network connection.</summary>
    internal async Task<string> FetchTemplateAsync(Principal principal, string region, string url, CancellationToken cancel)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) throw Bad("TemplateURL must be a supported URL.");
        string bucket, key;
        var host = uri.Host;
        var segments = uri.AbsolutePath.TrimStart('/').Split('/', 2);
        var local = host is "localhost" or "127.0.0.1" || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
        var pathStyle = local || host.StartsWith("s3.", StringComparison.Ordinal) || host.StartsWith("s3-", StringComparison.Ordinal) || host == "s3.amazonaws.com";
        if (pathStyle && segments.Length == 2) (bucket, key) = (segments[0], segments[1]);
        else if (!pathStyle && host.Contains(".s3", StringComparison.Ordinal) && host.EndsWith("amazonaws.com", StringComparison.Ordinal) && segments[0].Length > 0) (bucket, key) = (host[..host.IndexOf(".s3", StringComparison.Ordinal)], uri.AbsolutePath.TrimStart('/'));
        else if (local && host.Contains(".localhost", StringComparison.OrdinalIgnoreCase) && segments[0].Length > 0) (bucket, key) = (host[..host.IndexOf('.')], uri.AbsolutePath.TrimStart('/'));
        else throw Bad("TemplateURL must reference a valid S3 object to which you have access.");
        if (!Caller.Has("s3")) throw AwsException.NotBuilt("cloudformation", "TemplateURL (it needs the local S3 service)");
        try
        {
            var response = await Caller.CallRestAsync(principal, region, "s3", "GET", $"/{bucket}/{key}", cancel: cancel);
            if (response.Body.Length > TemplateReader.MaxUrlBytes) throw Bad($"Template may not exceed {TemplateReader.MaxUrlBytes} bytes in size.");
            return response.Text;
        }
        catch (AwsException e) when (e.Code is "NoSuchKey" or "NoSuchBucket" or "AccessDenied") { throw Bad("S3 error: " + e.Message); }
    }

    private static ParsedTemplate ParseTemplate(string text, int limit = TemplateReader.MaxUrlBytes) => ParsedTemplate.Parse(TemplateReader.Read(text, limit));

    /// <summary>Builds parameter documents and the values the template is evaluated with. SSM-backed types are looked up here.</summary>
    private async Task<(List<ParameterDoc> Docs, Dictionary<string, string> Effective)> ResolveParametersAsync(ParsedTemplate template, IReadOnlyList<ParameterRequest> supplied,
        StackDoc? previous, Principal principal, string region, string stackId, CancellationToken cancel)
    {
        var unknown = supplied.Where(p => !template.Parameters.ContainsKey(p.Key)).Select(p => p.Key).ToList();
        if (unknown.Count > 0) throw Bad($"Parameters: [{string.Join(", ", unknown)}] do not exist in the template");
        var previousValues = previous?.Parameters.ToDictionary(p => p.Key, p => ValueOf(p, previous.StackId), StringComparer.Ordinal) ?? [];
        var docs = new List<ParameterDoc>();
        var effective = new Dictionary<string, string>(StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (var (name, definition) in template.Parameters)
        {
            var request = supplied.FirstOrDefault(p => p.Key == name);
            string? text = null;
            if (request is { UsePrevious: true }) text = previousValues.TryGetValue(name, out var before) ? before.Value : null;
            else if (request?.Value is { } given) text = given;
            text ??= definition.Default is null ? null : Evaluator.Text(definition.Default);
            if (text is null) { missing.Add(name); continue; }
            var eff = text;
            if (ParsedTemplate.IsSsmValueType(definition.Type)) eff = await ResolveSsmAsync(principal, region, text, cancel);
            else Planner.CheckConstraints(definition, text);
            effective[name] = eff;
            var doc = new ParameterDoc { Key = name, NoEcho = definition.NoEcho };
            if (definition.NoEcho) doc.Sealed = Seal(JsonSerializer.Serialize(new[] { text, eff }), stackId);
            else { doc.Value = text; doc.Sealed = eff == text ? null : Seal(JsonSerializer.Serialize(new[] { text, eff }), stackId); }
            docs.Add(doc);
        }
        if (missing.Count > 0) throw Bad($"Parameters: [{string.Join(", ", missing)}] must have values");
        return (docs, effective);
    }

    private async Task<string> ResolveSsmAsync(Principal principal, string region, string name, CancellationToken cancel)
    {
        if (!Caller.Has("ssm")) throw AwsException.NotBuilt("cloudformation", "SSM parameter types (they need the local Systems Manager service)");
        try
        {
            var response = await Caller.CallJsonAsync(principal, region, "ssm", "GetParameter", new JsonObject { ["Name"] = name }, cancel);
            return response.Object("Parameter")?.Text("Value") ?? "";
        }
        catch (AwsException e) when (e.Code is "ParameterNotFound" or "ParameterNotFoundException") { throw Bad($"Parameter {name} not found."); }
    }

    private (string Value, string Effective) ValueOf(ParameterDoc p, string stackId)
    {
        if (p.Sealed is null) return (p.Value ?? "", p.Value ?? "");
        var pair = JsonSerializer.Deserialize<string[]>(Unseal(p.Sealed, stackId))!;
        return (pair[0], pair[1]);
    }

    private Dictionary<string, string> EffectiveOf(StackDoc d) => d.Parameters.ToDictionary(p => p.Key, p => ValueOf(p, d.StackId).Effective, StringComparer.Ordinal);

    private Dictionary<string, string?> ExportsOf(ServiceStore.Session s, string? exceptStackId = null)
    {
        var exports = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var d in s.List<StackDoc>("stack"))
        {
            if (d.StackId == exceptStackId || d.Deleted is not null || !HasExports(d.Status)) continue;
            foreach (var o in d.Outputs.Where(o => o.ExportName is not null)) exports[o.ExportName!] = o.Value;
        }
        return exports;
    }

    private static bool HasExports(string status) => status is "CREATE_COMPLETE" or "UPDATE_COMPLETE" or "UPDATE_ROLLBACK_COMPLETE" or "UPDATE_IN_PROGRESS" or "UPDATE_COMPLETE_CLEANUP_IN_PROGRESS"
        or "UPDATE_ROLLBACK_IN_PROGRESS" or "UPDATE_ROLLBACK_COMPLETE_CLEANUP_IN_PROGRESS" or "UPDATE_FAILED" or "UPDATE_ROLLBACK_FAILED" or "CREATE_IN_PROGRESS" or "REVIEW_IN_PROGRESS";

    private TemplatePlan PlanFor(ServiceStore.Session s, ParsedTemplate template, Dictionary<string, string> effective, string region, string account, string name, string stackId, IReadOnlyList<string> notifications)
    {
        var exports = ExportsOf(s);
        return Planner.Build(template, Planner.ParameterValues(template, effective), region, account, name, stackId, notifications, e => exports.GetValueOrDefault(e));
    }

    private static List<(string Name, string? Static)> ExportNames(TemplatePlan plan, string region, string account, string stackName, string stackId)
    {
        var evaluator = new Evaluator
        {
            Template = plan.Template, Parameters = plan.Values, Region = region, Account = account, StackName = stackName, StackId = stackId,
            ResourceId = _ => Evaluator.Unknown, ResourceAttribute = (_, _) => Evaluator.Unknown, ImportValue = _ => Evaluator.Unknown,
        };
        var names = new List<(string, string?)>();
        foreach (var (outputName, body) in plan.Template.Outputs)
        {
            var output = (JsonObject)body!;
            if (output["Condition"] is { } cond && !evaluator.Condition(Evaluator.Text(cond))) continue;
            if (output["Export"] is not JsonObject export) continue;
            var value = evaluator.Evaluate(export["Name"]);
            if (Evaluator.HasUnknown(value)) throw Bad($"Template format error: The export name of output {outputName} cannot depend on a resource attribute.");
            names.Add((outputName, Evaluator.Text(value)));
        }
        return names;
    }

    private static void CheckExportCollisions(ServiceStore.Session s, IEnumerable<StackDoc> others, List<(string Name, string? Static)> names)
    {
        foreach (var (_, export) in names)
            foreach (var other in others)
                if (other.Deleted is null && HasExports(other.Status) && other.Outputs.Any(o => o.ExportName == export))
                    throw Bad($"Export with name {export} is already exported by stack {other.Name}");
    }

    // ---- CreateStack, UpdateStack, DeleteStack ----

    private sealed class StackRequest
    {
        public required string Name { get; init; }
        public required string TemplateText { get; init; }
        public required IReadOnlyList<ParameterRequest> Parameters { get; init; }
        public Dictionary<string, string> Tags { get; init; } = new();
        public List<string> Capabilities { get; init; } = [];
        public string? RoleArn { get; init; }
        public List<string> Notifications { get; init; } = [];
        public bool DisableRollback { get; init; }
        public string? OnFailure { get; init; }
        public int? Timeout { get; init; }
        public string? Policy { get; init; }
        public bool TerminationProtection { get; init; }
        public string? Token { get; init; }
        public string? ParentId { get; init; }
        public string? RootId { get; init; }
        public bool Review { get; init; }
        public required Principal Principal { get; init; }
        public required string Account { get; init; }
        public required string Region { get; init; }
    }

    private Task<object?[]> CreateStack(AwsContext c) => CreateStackAsync(c);

    private async Task<object?[]> CreateStackAsync(AwsContext c)
    {
        var name = c.Query.Required("StackName");
        if (!StackNamePattern.IsMatch(name)) throw Bad($"1 validation error detected: Value '{name}' at 'stackName' failed to satisfy constraint: Member must satisfy regular expression pattern: [a-zA-Z][-a-zA-Z0-9]*");
        c.Authorize("cloudformation:CreateStack", StackArn(c.Region, c.AccountId, name));
        var onFailure = c.Query["OnFailure"];
        var disable = c.Query["DisableRollback"] == "true";
        if (onFailure is not null && onFailure is not ("DO_NOTHING" or "ROLLBACK" or "DELETE")) throw Bad("OnFailure must be one of DO_NOTHING, ROLLBACK or DELETE.");
        if (onFailure is not null && c.Query["DisableRollback"] is not null) throw Bad("DisableRollback and OnFailure cannot both be specified.");
        var request = new StackRequest
        {
            Name = name, TemplateText = await TemplateTextAsync(c, null), Parameters = ReadParameters(c), Tags = ReadTags(c), Capabilities = ReadCapabilities(c), RoleArn = c.Query["RoleARN"],
            Notifications = c.Query.List("NotificationARNs"), DisableRollback = disable, OnFailure = onFailure,
            Timeout = int.TryParse(c.Query["TimeoutInMinutes"], out var t) ? t > 0 ? t : throw Bad("TimeoutInMinutes must be greater than zero.") : null,
            Policy = c.Query["StackPolicyBody"], TerminationProtection = c.Query["EnableTerminationProtection"] == "true", Token = c.Query["ClientRequestToken"],
            Principal = c.Principal, Account = c.AccountId, Region = c.Region,
        };
        if (request.RoleArn is { } role) c.Authorize("iam:PassRole", role, conditions: [("iam:PassedToService", "cloudformation.amazonaws.com")]);
        return [new XElement("StackId", await CreateStackCoreAsync(request, c.Cancel))];
    }

    private async Task<string> CreateStackCoreAsync(StackRequest r, CancellationToken cancel)
    {
        var store = Store(r.Account, r.Region);
        var existing = store.Read(s => Find(s, r.Name));
        if (existing is not null)
        {
            if (r.Token is not null && existing.ClientToken == r.Token) return existing.StackId;
            throw new AwsException("AlreadyExistsException", $"Stack [{r.Name}] already exists");
        }
        var stackId = StackArn(r.Region, r.Account, r.Name, Guid.NewGuid().ToString());
        var template = ParseTemplate(r.TemplateText);
        var (parameters, effective) = await ResolveParametersAsync(template, r.Parameters, null, r.Principal, r.Region, stackId, cancel);
        if (r.Policy is not null) ValidatePolicy(r.Policy);
        var caller = CallerOf(r.Principal);
        if (r.RoleArn is not null) RolePrincipal(_engine.Shared<CredentialStore>()!, r.RoleArn);
        var now = _engine.Clock.Now;
        var d = new StackDoc
        {
            StackId = stackId, Name = r.Name, Created = now, Template = r.TemplateText, Parameters = parameters, Tags = r.Tags, Capabilities = r.Capabilities, RoleArn = r.RoleArn,
            NotificationArns = r.Notifications, DisableRollback = r.DisableRollback || r.OnFailure == "DO_NOTHING", OnFailure = r.OnFailure, TimeoutMinutes = r.Timeout, TerminationProtection = r.TerminationProtection,
            StackPolicy = r.Policy, Caller = caller, ParentId = r.ParentId, RootId = r.RootId ?? (r.ParentId is null ? null : r.ParentId), ClientToken = r.Token, Description = template.Description,
        };
        store.Write(s =>
        {
            if (Find(s, r.Name) is not null) throw new AwsException("AlreadyExistsException", $"Stack [{r.Name}] already exists");
            var plan = PlanFor(s, template, effective, r.Region, r.Account, r.Name, stackId, r.Notifications);
            CheckCapabilities(plan, r.Capabilities);
            CheckExportCollisions(s, s.List<StackDoc>("stack"), ExportNames(plan, r.Region, r.Account, r.Name, stackId));
            d.Imports = plan.Imports;
            s.Put("stackname", r.Name, new StackNameDoc { StackId = stackId });
            if (r.Review) { d.Status = "REVIEW_IN_PROGRESS"; Save(s, d); StackEvent(s, d, "User Initiated"); Save(s, d); return; }
            BeginCreate(s, d, plan, r.Token);
        });
        Kick(r.Account, r.Region);
        return stackId;
    }

    /// <summary>Lays out the tasks of a create: one per resource, in the dependency order the plan already fixed.</summary>
    private void BeginCreate(ServiceStore.Session s, StackDoc d, TemplatePlan plan, string? token)
    {
        d.Status = "CREATE_IN_PROGRESS";
        d.Resources = plan.Included.Select(r => NewResource(d, r, plan)).ToList();
        d.Operation = new OperationDoc
        {
            Kind = "Create", Phase = "Forward", Started = _engine.Clock.Now, Token = token, Rollback = !d.DisableRollback, DeleteAfterRollback = d.OnFailure == "DELETE",
            Tasks = d.Resources.Select(r => new TaskDoc { Logical = r.Logical, Action = "Apply" }).ToList(),
        };
        Save(s, d);
        StackEvent(s, d, "User Initiated");
        Activate(s, d);
        Save(s, d);
    }

    private static ResourceDoc NewResource(StackDoc d, ResourceDefinition r, TemplatePlan plan) => new()
    {
        Logical = r.Logical, Type = r.Type, NameHint = NameFor(d.Name, r.Logical), DeletionPolicy = r.DeletionPolicy, UpdateReplacePolicy = r.UpdateReplacePolicy,
        DependsOn = plan.Dependencies[r.Logical].ToList(), Status = "",
    };

    internal static string NameFor(string stack, string logical, int max = 64)
    {
        var suffix = RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZ0123456789", 12);
        var room = max - suffix.Length - 2;
        var s = stack.Length > room / 2 ? stack[..(room / 2)] : stack;
        var l = logical.Length > room - s.Length ? logical[..(room - s.Length)] : logical;
        return $"{s}-{l}-{suffix}";
    }

    private static void ValidatePolicy(string policy)
    {
        try
        {
            var node = JsonNode.Parse(policy) as JsonObject ?? throw Bad("Error validating stack policy: Invalid stack policy.");
            if (node.Array("Statement") is not { } statements) throw Bad("Error validating stack policy: Statement is required.");
            foreach (var statement in statements.OfType<JsonObject>())
            {
                if (Evaluator.Text(statement["Effect"]) is not ("Allow" or "Deny")) throw Bad("Error validating stack policy: Effect must be Allow or Deny.");
                if (statement["Action"] is null) throw Bad("Error validating stack policy: Action is required.");
            }
        }
        catch (JsonException e) { throw Bad("Error validating stack policy: " + e.Message); }
    }

    private async Task<object?[]> UpdateStack(AwsContext c)
    {
        var name = c.Query.Required("StackName");
        var stack = Store(c).Read(s => Require(s, name));
        c.Authorize("cloudformation:UpdateStack", StackArn(c.Region, c.AccountId, stack.Name, stack.StackId.Split('/')[^1]));
        var text = await TemplateTextAsync(c, stack);
        var token = c.Query["ClientRequestToken"];
        if (stack.Operation is { } running && token is not null && running.Token == token) return [new XElement("StackId", stack.StackId)];
        var supplied = ReadParameters(c);
        var tags = c.Query.Structures("Tags").Count > 0 ? ReadTags(c) : stack.Tags;
        var capabilities = ReadCapabilities(c);
        var role = c.Query["RoleARN"] ?? stack.RoleArn;
        if (c.Query["RoleARN"] is { } given) c.Authorize("iam:PassRole", given, conditions: [("iam:PassedToService", "cloudformation.amazonaws.com")]);
        var policyOverride = c.Query["StackPolicyDuringUpdateBody"];
        if (policyOverride is not null) ValidatePolicy(policyOverride);
        var newPolicy = c.Query["StackPolicyBody"];
        if (newPolicy is not null) ValidatePolicy(newPolicy);
        var notifications = c.Query.List("NotificationARNs") is { Count: > 0 } n ? n : stack.NotificationArns;
        var template = ParseTemplate(text);
        var (parameters, effective) = await ResolveParametersAsync(template, supplied, stack, c.Principal, c.Region, stack.StackId, c.Cancel);
        await StartUpdateAsync(c.AccountId, c.Region, stack.Name, text, template, parameters, effective, tags, capabilities, role, notifications, policyOverride, newPolicy, token, null);
        return [new XElement("StackId", stack.StackId)];
    }

    private static readonly HashSet<string> Updatable = ["CREATE_COMPLETE", "UPDATE_COMPLETE", "UPDATE_ROLLBACK_COMPLETE", "UPDATE_FAILED"];

    /// <summary>Starts an update from a template, or from a change set when one is given.</summary>
    private Task StartUpdateAsync(string account, string region, string name, string text, ParsedTemplate template, List<ParameterDoc> parameters, Dictionary<string, string> effective,
        Dictionary<string, string> tags, List<string> capabilities, string? role, List<string> notifications, string? policyOverride, string? newPolicy, string? token, ChangeSetDoc? changeSet)
    {
        var store = Store(account, region);
        store.Write(s =>
        {
            var d = Require(s, name);
            if (!Updatable.Contains(d.Status)) throw Bad($"Stack:{d.StackId} is in {d.Status} state and can not be updated.");
            var plan = PlanFor(s, template, effective, region, account, d.Name, d.StackId, notifications);
            CheckCapabilities(plan, capabilities.Count > 0 ? capabilities : d.Capabilities);
            var names = ExportNames(plan, region, account, d.Name, d.StackId);
            CheckExportCollisions(s, s.List<StackDoc>("stack").Where(o => o.StackId != d.StackId), names);
            var keptExports = names.Select(x => x.Static).ToHashSet();
            foreach (var gone in d.Outputs.Where(o => o.ExportName is not null && !keptExports.Contains(o.ExportName)))
                if (ImportersOf(s, gone.ExportName!, d.StackId) is { Count: > 0 } users) throw Bad($"Cannot update export {gone.ExportName} as it is in use by {string.Join(", ", users)}");

            var changes = Preview(s, d, plan);
            if (changes.Count == 0 && changeSet is null) throw Bad("No updates are to be performed.");

            d.Previous = Snapshot(d);
            d.Template = text;
            d.Parameters = parameters;
            d.Tags = tags;
            d.Capabilities = capabilities.Count > 0 ? capabilities : d.Capabilities;
            d.RoleArn = role;
            d.NotificationArns = notifications;
            d.Description = template.Description;
            d.Imports = plan.Imports;
            if (newPolicy is not null) d.StackPolicy = newPolicy;
            d.Status = "UPDATE_IN_PROGRESS";
            d.StatusReason = null;
            d.Updated = _engine.Clock.Now;
            var previous = d.Resources.ToDictionary(r => r.Logical, StringComparer.Ordinal);
            var resources = new List<ResourceDoc>();
            foreach (var def in plan.Included)
            {
                if (previous.TryGetValue(def.Logical, out var old))
                {
                    var copy = Clone(old);
                    copy.DeletionPolicy = def.DeletionPolicy;
                    copy.UpdateReplacePolicy = def.UpdateReplacePolicy;
                    copy.DependsOn = plan.Dependencies[def.Logical].ToList();
                    resources.Add(copy);
                }
                else resources.Add(NewResource(d, def, plan));
            }
            var removed = d.Resources.Where(r => !plan.Has(r.Logical)).ToList();
            resources.AddRange(removed);
            d.Resources = resources;
            d.Operation = new OperationDoc
            {
                Kind = "Update", Phase = "Forward", Started = _engine.Clock.Now, Token = token, Rollback = !d.DisableRollback, ChangeSetId = changeSet?.Id, PolicyOverride = policyOverride,
                Tasks = plan.Included.Select(r => new TaskDoc { Logical = r.Logical, Action = "Apply" }).ToList(),
            };
            Save(s, d);
            StackEvent(s, d, "User Initiated");
            Activate(s, d);
            Save(s, d);
        });
        Kick(account, region);
        return Task.CompletedTask;
    }

    private static List<string> ImportersOf(ServiceStore.Session s, string export, string? exceptStackId)
    {
        var users = new List<string>();
        foreach (var other in s.List<StackDoc>("stack"))
            if (other.StackId != exceptStackId && other.Deleted is null && other.Imports.Contains(export)) users.Add(other.Name);
        return users;
    }

    private static StackSnapshot Snapshot(StackDoc d) => new()
    {
        Template = d.Template, Parameters = d.Parameters.Select(p => new ParameterDoc { Key = p.Key, Value = p.Value, Sealed = p.Sealed, NoEcho = p.NoEcho }).ToList(), Tags = new(d.Tags),
        Capabilities = [.. d.Capabilities], RoleArn = d.RoleArn, Outputs = d.Outputs.Select(o => new OutputDoc { Key = o.Key, Value = o.Value, Description = o.Description, ExportName = o.ExportName }).ToList(),
        Resources = d.Resources.Select(Clone).ToList(), Description = d.Description, Imports = [.. d.Imports], NotificationArns = [.. d.NotificationArns],
    };

    private static ResourceDoc Clone(ResourceDoc r) => JsonSerializer.Deserialize<ResourceDoc>(JsonSerializer.Serialize(r, ServiceStore.Json), ServiceStore.Json)!;

    private Task<object?[]> DeleteStack(AwsContext c)
    {
        var name = c.Query.Required("StackName");
        var retain = c.Query.List("RetainResources");
        var token = c.Query["ClientRequestToken"];
        Store(c).Write(s =>
        {
            var d = Find(s, name);
            if (d is null || d.Deleted is not null) return;
            c.Authorize("cloudformation:DeleteStack", StackArn(c.Region, c.AccountId, d.Name, d.StackId.Split('/')[^1]));
            BeginDelete(s, d, retain, token, c.Principal);
        });
        Kick(c.AccountId, c.Region);
        return Task.FromResult(Array.Empty<object?>());
    }

    private void BeginDelete(ServiceStore.Session s, StackDoc d, List<string> retain, string? token, Principal? principal)
    {
        if (d.Operation is { Phase: not "RollbackFailed" } && d.Status.EndsWith("IN_PROGRESS", StringComparison.Ordinal) && d.Status != "REVIEW_IN_PROGRESS") throw Bad($"Stack [{d.Name}] cannot be deleted while it is in {d.Status}.");
        if (d.TerminationProtection) throw Bad($"Stack [{d.StackId}] cannot be deleted while TerminationProtection is enabled");
        foreach (var o in d.Outputs.Where(o => o.ExportName is not null))
            if (ImportersOf(s, o.ExportName!, d.StackId) is { Count: > 0 } users) throw Bad($"Export {o.ExportName} cannot be deleted as it is in use by {string.Join(", ", users)}");
        var unknown = retain.Where(r => d.Resources.All(x => x.Logical != r)).ToList();
        if (unknown.Count > 0) throw Bad($"RetainResources contains resources that are not part of the stack: {string.Join(", ", unknown)}");
        if (d.Status is "CREATE_COMPLETE" or "UPDATE_COMPLETE" or "ROLLBACK_COMPLETE" or "UPDATE_ROLLBACK_COMPLETE" or "CREATE_FAILED" or "ROLLBACK_FAILED" or "UPDATE_FAILED" or "UPDATE_ROLLBACK_FAILED" or "DELETE_FAILED" or "REVIEW_IN_PROGRESS" or "IMPORT_COMPLETE" or "IMPORT_ROLLBACK_COMPLETE" or "IMPORT_ROLLBACK_FAILED") { }
        else throw Bad($"Stack [{d.Name}] cannot be deleted while it is in {d.Status}.");
        d.Status = "DELETE_IN_PROGRESS";
        d.StatusReason = null;
        d.Updated = _engine.Clock.Now;
        d.Operation = new OperationDoc
        {
            Kind = "Delete", Phase = "Delete", Started = _engine.Clock.Now, Token = token, Retain = retain,
            Tasks = d.Resources.Where(r => r.Status != "DELETE_COMPLETE" && r.Status != "DELETE_SKIPPED").Select(r => new TaskDoc { Logical = r.Logical, Action = "Delete" }).ToList(),
        };
        _ = principal;
        StackEvent(s, d, "User Initiated");
        Activate(s, d);
        Save(s, d);
    }

    private Task<object?[]> UpdateTerminationProtection(AwsContext c)
    {
        var name = c.Query.Required("StackName");
        var enable = c.Query["EnableTerminationProtection"] switch { "true" => true, "false" => false, _ => throw Bad("EnableTerminationProtection is required.") };
        var id = Store(c).Write(s =>
        {
            var d = Require(s, name);
            c.Authorize("cloudformation:UpdateTerminationProtection", StackArn(c.Region, c.AccountId, d.Name, d.StackId.Split('/')[^1]));
            d.TerminationProtection = enable;
            Save(s, d);
            return d.StackId;
        });
        return Task.FromResult<object?[]>([new XElement("StackId", id)]);
    }

    private Task<object?[]> SetStackPolicy(AwsContext c)
    {
        var name = c.Query.Required("StackName");
        var body = c.Query["StackPolicyBody"] ?? (c.Query["StackPolicyURL"] is not null ? throw AwsException.NotBuilt("cloudformation", "StackPolicyURL") : throw Bad("StackPolicyBody is required."));
        ValidatePolicy(body);
        Store(c).Write(s =>
        {
            var d = Require(s, name);
            c.Authorize("cloudformation:SetStackPolicy", StackArn(c.Region, c.AccountId, d.Name, d.StackId.Split('/')[^1]));
            d.StackPolicy = body;
            Save(s, d);
        });
        return Task.FromResult(Array.Empty<object?>());
    }

    private Task<object?[]> GetStackPolicy(AwsContext c)
    {
        var d = Store(c).Read(s => Require(s, c.Query.Required("StackName")));
        c.Authorize("cloudformation:GetStackPolicy", StackArn(c.Region, c.AccountId, d.Name, d.StackId.Split('/')[^1]));
        return Task.FromResult<object?[]>(d.StackPolicy is null ? [] : [new XElement("StackPolicyBody", d.StackPolicy)]);
    }

    private Task<object?[]> CancelUpdateStack(AwsContext c)
    {
        Store(c).Write(s =>
        {
            var d = Require(s, c.Query.Required("StackName"));
            c.Authorize("cloudformation:CancelUpdateStack", StackArn(c.Region, c.AccountId, d.Name, d.StackId.Split('/')[^1]));
            if (d.Status != "UPDATE_IN_PROGRESS" || d.Operation is not { Phase: "Forward" } op) throw Bad($"CancelUpdateStack cannot be called from current stack status");
            op.CancelRequested = true;
            Save(s, d);
        });
        Kick(c.AccountId, c.Region);
        return Task.FromResult(Array.Empty<object?>());
    }

    private Task<object?[]> ContinueUpdateRollback(AwsContext c)
    {
        var skip = c.Query.List("ResourcesToSkip");
        Store(c).Write(s =>
        {
            var d = Require(s, c.Query.Required("StackName"));
            c.Authorize("cloudformation:ContinueUpdateRollback", StackArn(c.Region, c.AccountId, d.Name, d.StackId.Split('/')[^1]));
            if (d.Status != "UPDATE_ROLLBACK_FAILED" || d.Operation is not { Phase: "RollbackFailed" } op) throw Bad($"Stack:{d.StackId} is in {d.Status} state and can not continue update rollback.");
            var failed = op.Tasks.Where(t => t.State == "Failed").Select(t => t.Logical).ToHashSet();
            var bad = skip.Where(x => !failed.Contains(x)).ToList();
            if (bad.Count > 0) throw Bad($"ResourcesToSkip contains resources that did not fail to roll back: {string.Join(", ", bad)}");
            foreach (var t in op.Tasks.Where(t => t.State == "Failed"))
            {
                t.State = skip.Contains(t.Logical) ? "Skipped" : "Pending";
                t.Error = null;
            }
            op.Phase = "Rollback";
            op.Failure = null;
            d.Status = "UPDATE_ROLLBACK_IN_PROGRESS";
            d.StatusReason = null;
            StackEvent(s, d, "User Initiated");
            Activate(s, d);
            Save(s, d);
        });
        Kick(c.AccountId, c.Region);
        return Task.FromResult(Array.Empty<object?>());
    }

    // ---- exports ----

    private Task<object?[]> ListExports(AwsContext c)
    {
        c.Authorize("cloudformation:ListExports", "*");
        var rows = Store(c).Read(s => s.List<StackDoc>("stack")).Where(d => d.Deleted is null && HasExports(d.Status)).SelectMany(d => d.Outputs.Where(o => o.ExportName is not null).Select(o => (d, o)))
            .OrderBy(x => x.o.ExportName, StringComparer.Ordinal).ToList();
        return Task.FromResult(Page(c, "Exports", rows, x => new XElement("member", new XElement("ExportingStackId", x.d.StackId), new XElement("Name", x.o.ExportName), new XElement("Value", x.o.Value))));
    }

    private Task<object?[]> ListImports(AwsContext c)
    {
        c.Authorize("cloudformation:ListImports", "*");
        var export = c.Query.Required("ExportName");
        var (known, users) = Store(c).Read(s => (ExportsOf(s).ContainsKey(export), ImportersOf(s, export, null)));
        if (!known) throw Bad($"Export '{export}' does not exist");
        return Task.FromResult(Page(c, "Imports", users.Order(StringComparer.Ordinal).ToList(), n => new XElement("member", n)));
    }

    private static object?[] Page<T>(AwsContext c, string element, IReadOnlyList<T> items, Func<T, XElement> render, int size = 100)
    {
        var start = 0;
        if (c.Query["NextToken"] is { } token && (!int.TryParse(token, out start) || start < 0)) throw Bad("Invalid NextToken.");
        var page = items.Skip(start).Take(size).ToList();
        var more = start + page.Count < items.Count;
        return [new XElement(element, page.Select(render)), more ? new XElement("NextToken", start + page.Count) : null];
    }
}
