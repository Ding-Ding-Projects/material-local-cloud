using System.Text.Json.Nodes;
using System.Xml.Linq;
using LocalCloud.Core;
using LocalCloud.Services.CloudFormation.Providers;

namespace LocalCloud.Services.CloudFormation;

public sealed partial class CloudFormationService
{
    private static readonly HashSet<string> Settled = ["CREATE_COMPLETE", "UPDATE_COMPLETE", "UPDATE_ROLLBACK_COMPLETE", "UPDATE_FAILED", "UPDATE_ROLLBACK_FAILED", "IMPORT_COMPLETE"];

    private static bool SupportsDrift(ResourceProvider provider) =>
        provider.GetType().GetMethod(nameof(ResourceProvider.ActualAsync))!.DeclaringType != typeof(ResourceProvider);

    /// <summary>Compares one resource with its stored properties. Only keys the provider can read back are compared.</summary>
    private async Task CheckResourceDriftAsync(StackDoc d, ResourceDoc r, CancellationToken cancel)
    {
        r.Drift = [];
        r.DriftTime = _engine.Clock.Now;
        if (r.Type == Planner.NestedType || r.Physical is null || !ProviderRegistry.All.TryGetValue(r.Type, out var provider) || !SupportsDrift(provider)) { r.DriftStatus = "NOT_CHECKED"; return; }
        var principal = PrincipalOf(d.Caller, d.RoleArn);
        var expected = await ResolveDynamicAsync(OpenProps(d, r), principal, RegionOf(d), cancel);
        var context = ContextFor(d, principal, r.Logical, r.NameHint, expected);
        if (await provider.ReadAsync(context, r.Physical, expected) is null)
        {
            r.DriftStatus = "DELETED";
            return;
        }
        var actual = await provider.ActualAsync(context, r.Physical, expected);
        if (actual is null) { r.DriftStatus = "IN_SYNC"; return; }
        foreach (var (key, live) in actual.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var want = expected[key];
            if (want is null) continue;
            if (ResourceProvider.Normalize(want)?.ToJsonString() == ResourceProvider.Normalize(live)?.ToJsonString()) continue;
            r.Drift.Add(new DriftDifference
            {
                Path = "/" + key, Expected = want?.ToJsonString(Wire.Options), Actual = live?.ToJsonString(Wire.Options),
                Type = live is null ? "REMOVE" : "NOT_EQUAL",
            });
        }
        r.DriftStatus = r.Drift.Count == 0 ? "IN_SYNC" : "MODIFIED";
    }

    private static string StackDrift(IEnumerable<ResourceDoc> resources)
    {
        var all = resources.Where(r => r.DriftStatus is not null and not "NOT_CHECKED").ToList();
        if (all.Count == 0) return "IN_SYNC";
        return all.Any(r => r.DriftStatus is "MODIFIED" or "DELETED") ? "DRIFTED" : "IN_SYNC";
    }

    private async Task<object?[]> DetectStackDrift(AwsContext c)
    {
        var name = c.Query.Required("StackName");
        var only = c.Query.List("LogicalResourceIds");
        var d = Store(c).Read(s => Require(s, name));
        c.Authorize("cloudformation:DetectStackDrift", StackArn(c.Region, c.AccountId, d.Name, StackIdPart(d)));
        if (!Settled.Contains(d.Status)) throw Bad($"Drift detection cannot run while the stack is in {d.Status}.");
        var targets = d.Resources.Where(r => r.Status.Length > 0 && (only.Count == 0 || only.Contains(r.Logical))).ToList();
        foreach (var r in targets) await CheckResourceDriftAsync(d, r, c.Cancel);
        var id = Guid.NewGuid().ToString();
        Store(c).Write(s =>
        {
            var fresh = Require(s, d.StackId);
            foreach (var r in targets)
                if (fresh.Resources.FirstOrDefault(x => x.Logical == r.Logical) is { } x) { x.DriftStatus = r.DriftStatus; x.DriftTime = r.DriftTime; x.Drift = r.Drift; }
            fresh.DriftStatus = StackDrift(fresh.Resources);
            fresh.DriftTime = _engine.Clock.Now;
            Save(s, fresh);
            s.Put("drift", id, new DriftDetectionDoc
            {
                Id = id, StackId = d.StackId, Status = fresh.DriftStatus == "DRIFTED" ? "DRIFTED" : "IN_SYNC", Drifted = fresh.Resources.Count(x => x.DriftStatus is "MODIFIED" or "DELETED"), Time = fresh.DriftTime.Value,
            });
        });
        return [new XElement("StackDriftDetectionId", id)];
    }

    private Task<object?[]> DescribeDriftStatus(AwsContext c)
    {
        var id = c.Query.Required("StackDriftDetectionId");
        var doc = Store(c).Read(s => s.Get<DriftDetectionDoc>("drift", id)) ?? throw Bad($"Stack drift detection {id} does not exist");
        c.Authorize("cloudformation:DescribeStackDriftDetectionStatus", doc.StackId);
        return Task.FromResult<object?[]>([new XElement("StackId", doc.StackId), new XElement("StackDriftDetectionId", doc.Id), new XElement("StackDriftStatus", doc.Status),
            new XElement("DetectionStatus", doc.Detection), new XElement("DriftedStackResourceCount", doc.Drifted), new XElement("Timestamp", Iso(doc.Time))]);
    }

    private XElement DriftElement(StackDoc d, ResourceDoc r, string wrapper)
    {
        var expected = new JsonObject();
        var actual = new JsonObject();
        foreach (var x in r.Drift)
        {
            if (x.Expected is not null) expected[x.Path.TrimStart('/')] = JsonNode.Parse(x.Expected);
            if (x.Actual is not null) actual[x.Path.TrimStart('/')] = JsonNode.Parse(x.Actual);
        }
        return new XElement(wrapper, new XElement("StackId", d.StackId), new XElement("LogicalResourceId", r.Logical), r.Physical is null ? null : new XElement("PhysicalResourceId", r.Physical),
            new XElement("ResourceType", r.Type), r.Drift.Count > 0 ? new XElement("ExpectedProperties", expected.ToJsonString(Wire.Options)) : null,
            r.Drift.Count > 0 && r.DriftStatus != "DELETED" ? new XElement("ActualProperties", actual.ToJsonString(Wire.Options)) : null,
            new XElement("PropertyDifferences", r.Drift.Select(x => new XElement("member", new XElement("PropertyPath", x.Path), new XElement("ExpectedValue", x.Expected ?? ""),
                new XElement("ActualValue", x.Actual ?? ""), new XElement("DifferenceType", x.Type)))),
            new XElement("StackResourceDriftStatus", r.DriftStatus ?? "NOT_CHECKED"), new XElement("Timestamp", Iso(r.DriftTime ?? d.Created)));
    }

    private Task<object?[]> DescribeStackResourceDrifts(AwsContext c)
    {
        var d = Store(c).Read(s => Require(s, c.Query.Required("StackName")));
        c.Authorize("cloudformation:DescribeStackResourceDrifts", StackArn(c.Region, c.AccountId, d.Name, StackIdPart(d)));
        var filter = c.Query.List("StackResourceDriftStatusFilters");
        var rows = d.Resources.Where(r => r.DriftStatus is not null && (filter.Count == 0 || filter.Contains(r.DriftStatus))).ToList();
        return Task.FromResult(Page(c, "StackResourceDrifts", rows, r => DriftElement(d, r, "member")));
    }

    private async Task<object?[]> DetectStackResourceDrift(AwsContext c)
    {
        var name = c.Query.Required("StackName");
        var logical = c.Query.Required("LogicalResourceId");
        var d = Store(c).Read(s => Require(s, name));
        c.Authorize("cloudformation:DetectStackResourceDrift", StackArn(c.Region, c.AccountId, d.Name, StackIdPart(d)));
        var r = d.Resources.FirstOrDefault(x => x.Logical == logical && x.Status.Length > 0) ?? throw Bad($"Resource {logical} does not exist for stack {name}");
        await CheckResourceDriftAsync(d, r, c.Cancel);
        Store(c).Write(s =>
        {
            var fresh = Require(s, d.StackId);
            if (fresh.Resources.FirstOrDefault(x => x.Logical == logical) is { } x) { x.DriftStatus = r.DriftStatus; x.DriftTime = r.DriftTime; x.Drift = r.Drift; }
            fresh.DriftStatus = StackDrift(fresh.Resources);
            fresh.DriftTime = _engine.Clock.Now;
            Save(s, fresh);
        });
        return [DriftElement(d, r, "StackResourceDrift")];
    }
}
