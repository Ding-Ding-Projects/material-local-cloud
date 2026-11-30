using System.Text.Json.Nodes;
using LocalCloud.Core;
using LocalCloud.Services.CloudFormation.Providers;
using LocalCloud.Services.CloudFormation.Template;

namespace LocalCloud.Services.CloudFormation;

/// <summary>A stack that is a resource of another stack. Its template is read from the local S3 service.</summary>
internal sealed class NestedStackProvider(CloudFormationService service) : ResourceProvider
{
    public override string Type => ProviderRegistry.NestedStack;
    public override IReadOnlyDictionary<string, Prop> Properties => Planner.NestedSchema;

    public override Task<ProviderResult> CreateAsync(ProviderContext c) => service.NestedCreateAsync(c);
    public override Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical) => service.NestedUpdateAsync(c, physical);
    public override Task DeleteAsync(ProviderContext c, string physical, JsonObject properties) => service.NestedDeleteAsync(c, physical);
    public override Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) => service.NestedReadAsync(c, physical);
}

public sealed partial class CloudFormationService
{
    private const int MaxNesting = 5;

    private static List<(string Key, string Value)> NestedParameters(ProviderContext c) =>
        (c.Object("Parameters") ?? new JsonObject()).Select(p => (p.Key, p.Value is JsonArray a ? string.Join(",", a.Select(Evaluator.Text)) : Evaluator.Text(p.Value))).ToList();

    private static Dictionary<string, string> NestedTags(ProviderContext c) =>
        (c.Array("Tags") ?? []).OfType<JsonObject>().ToDictionary(t => Evaluator.Text(t["Key"]), t => Evaluator.Text(t["Value"]), StringComparer.Ordinal);

    private int DepthOf(StackDoc stack, ServiceStore.Session s)
    {
        var depth = 0;
        for (var parent = stack.ParentId; parent is not null && depth <= MaxNesting; depth++)
            parent = s.Get<StackDoc>("stack", parent)?.ParentId;
        return depth;
    }

    internal async Task<ProviderResult> NestedCreateAsync(ProviderContext c)
    {
        var store = Store(c.Account, c.Region);
        var parent = store.Read(s => (Doc: s.Get<StackDoc>("stack", c.StackId)!, Depth: DepthOf(s.Get<StackDoc>("stack", c.StackId)!, s)));
        if (parent.Depth >= MaxNesting) throw Bad($"Nested stacks may be at most {MaxNesting} levels deep.");
        var text = await FetchTemplateAsync(c.Principal, c.Region, c.Text("TemplateURL")!, c.Cancel);
        var id = await CreateStackCoreAsync(new StackRequest
        {
            Name = c.NameHint, TemplateText = text, Parameters = NestedParameters(c).Select(p => new ParameterRequest(p.Key, p.Value, false)).ToList(), Tags = NestedTags(c),
            Capabilities = parent.Doc.Capabilities, RoleArn = parent.Doc.RoleArn, Notifications = parent.Doc.NotificationArns, DisableRollback = false, Timeout = (int?)c.Number("TimeoutInMinutes"),
            ParentId = c.StackId, RootId = parent.Doc.RootId ?? c.StackId, Principal = c.Principal, Account = c.Account, Region = c.Region,
        }, c.Cancel);
        return await NestedResultAsync(c, id, "CREATE_COMPLETE");
    }

    internal async Task<ProviderResult?> NestedReadAsync(ProviderContext c, string nameOrId)
    {
        var child = Store(c.Account, c.Region).Read(s => Find(s, nameOrId));
        if (child is null || child.Deleted is not null) return null;
        return await NestedResultAsync(c, child.StackId, null);
    }

    internal async Task<ProviderResult> NestedUpdateAsync(ProviderContext c, string stackId)
    {
        var store = Store(c.Account, c.Region);
        var child = store.Read(s => s.Get<StackDoc>("stack", stackId)) ?? throw Bad($"Stack {stackId} does not exist");
        var text = await FetchTemplateAsync(c.Principal, c.Region, c.Text("TemplateURL")!, c.Cancel);
        var template = ParseTemplate(text);
        var (parameters, effective) = await ResolveParametersAsync(template, NestedParameters(c).Select(p => new ParameterRequest(p.Key, p.Value, false)).ToList(), child, c.Principal, c.Region, stackId, c.Cancel);
        try
        {
            await StartUpdateAsync(c.Account, c.Region, child.Name, text, template, parameters, effective, NestedTags(c), child.Capabilities, child.RoleArn, child.NotificationArns, null, null, null, null);
        }
        catch (AwsException e) when (e.Message.StartsWith("No updates are to be performed", StringComparison.Ordinal)) { return await NestedResultAsync(c, stackId, null); }
        return await NestedResultAsync(c, stackId, "UPDATE_COMPLETE");
    }

    internal async Task NestedDeleteAsync(ProviderContext c, string nameOrId)
    {
        var store = Store(c.Account, c.Region);
        var child = store.Read(s => Find(s, nameOrId));
        if (child is null || child.Deleted is not null) return;
        await WaitStableAsync(c, child.StackId);
        store.Write(s =>
        {
            var d = Require(s, child.StackId);
            if (d.Deleted is null && d.Status != "DELETE_IN_PROGRESS") BeginDelete(s, d, [], null, null);
        });
        Kick(c.Account, c.Region);
        var final = await WaitStableAsync(c, child.StackId);
        if (final.Status != "DELETE_COMPLETE") throw new AwsException("ResourceFailure", $"Nested stack {child.Name} could not be deleted: {final.StatusReason}");
    }

    private async Task<StackDoc> WaitStableAsync(ProviderContext c, string stackId)
    {
        var store = Store(c.Account, c.Region);
        while (true)
        {
            c.Cancel.ThrowIfCancellationRequested();
            var d = store.Read(s => s.Get<StackDoc>("stack", stackId))!;
            if (!d.Status.EndsWith("IN_PROGRESS", StringComparison.Ordinal) && d.Operation is null) return d;
            await Task.Delay(60, c.Cancel);
        }
    }

    private async Task<ProviderResult> NestedResultAsync(ProviderContext c, string stackId, string? expected)
    {
        var d = await WaitStableAsync(c, stackId);
        if (expected is not null && d.Status != expected)
            throw new AwsException("ResourceFailure", $"Embedded stack {d.StackId} was not successfully {(expected.StartsWith("CREATE", StringComparison.Ordinal) ? "created" : "updated")}: {d.StatusReason}");
        var result = new ProviderResult { Physical = d.StackId };
        foreach (var o in d.Outputs) result.Attributes["Outputs." + o.Key] = o.Value;
        return result;
    }
}
