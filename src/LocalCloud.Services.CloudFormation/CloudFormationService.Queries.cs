using System.Xml.Linq;
using LocalCloud.Core;
using LocalCloud.Services.CloudFormation.Providers;
using LocalCloud.Services.CloudFormation.Template;

namespace LocalCloud.Services.CloudFormation;

public sealed partial class CloudFormationService
{
    private const string Masked = "****";

    private static string StackIdPart(StackDoc d) => d.StackId.Split('/')[^1];

    private static string Resolve(AwsContext c, StackDoc d, string action) => StackArn(c.Region, c.AccountId, d.Name, StackIdPart(d));

    private static XElement Drift(string? status, DateTimeOffset? time) =>
        new("DriftInformation", new XElement("StackDriftStatus", status ?? "NOT_CHECKED"), time is null ? null : new XElement("LastCheckTimestamp", Iso(time.Value)));

    private static XElement ResourceDrift(string? status, DateTimeOffset? time) =>
        new("DriftInformation", new XElement("StackResourceDriftStatus", status ?? "NOT_CHECKED"), time is null ? null : new XElement("LastCheckTimestamp", Iso(time.Value)));

    private XElement StackElement(StackDoc d)
    {
        var parameters = d.Parameters.Select(p =>
        {
            var (value, effective) = ValueOf(p, d.StackId);
            return new XElement("member", new XElement("ParameterKey", p.Key), new XElement("ParameterValue", p.NoEcho ? Masked : value),
                !p.NoEcho && effective != value ? new XElement("ResolvedValue", effective) : null);
        });
        return new XElement("member",
            new XElement("StackId", d.StackId), new XElement("StackName", d.Name), d.Description is null ? null : new XElement("Description", d.Description),
            new XElement("Parameters", parameters),
            new XElement("CreationTime", Iso(d.Created)), d.Updated is null ? null : new XElement("LastUpdatedTime", Iso(d.Updated.Value)),
            d.Deleted is null ? null : new XElement("DeletionTime", Iso(d.Deleted.Value)),
            new XElement("RollbackConfiguration"),
            new XElement("StackStatus", d.Status), d.StatusReason is null ? null : new XElement("StackStatusReason", d.StatusReason),
            new XElement("DisableRollback", d.DisableRollback ? "true" : "false"),
            new XElement("NotificationARNs", d.NotificationArns.Select(n => new XElement("member", n))),
            d.TimeoutMinutes is null ? null : new XElement("TimeoutInMinutes", d.TimeoutMinutes),
            new XElement("Capabilities", d.Capabilities.Select(n => new XElement("member", n))),
            new XElement("Outputs", d.Outputs.Select(o => new XElement("member", new XElement("OutputKey", o.Key), new XElement("OutputValue", o.Value),
                o.Description is null ? null : new XElement("Description", o.Description), o.ExportName is null ? null : new XElement("ExportName", o.ExportName)))),
            d.RoleArn is null ? null : new XElement("RoleARN", d.RoleArn),
            new XElement("Tags", d.Tags.Select(t => new XElement("member", new XElement("Key", t.Key), new XElement("Value", t.Value)))),
            new XElement("EnableTerminationProtection", d.TerminationProtection ? "true" : "false"),
            d.ParentId is null ? null : new XElement("ParentId", d.ParentId), d.RootId is null ? null : new XElement("RootId", d.RootId),
            Drift(d.DriftStatus, d.DriftTime));
    }

    private Task<object?[]> DescribeStacks(AwsContext c)
    {
        var name = c.Query["StackName"];
        var stacks = Store(c).Read(s => name is not null ? [Require(s, name)] : s.List<StackDoc>("stack").Where(d => d.Deleted is null).OrderBy(d => d.Created).ThenBy(d => d.Name, StringComparer.Ordinal).ToList());
        foreach (var d in stacks) c.Authorize("cloudformation:DescribeStacks", Resolve(c, d, ""));
        return Task.FromResult(Page(c, "Stacks", stacks, StackElement));
    }

    private Task<object?[]> ListStacks(AwsContext c)
    {
        c.Authorize("cloudformation:ListStacks", "*");
        var filter = c.Query.List("StackStatusFilter");
        var stacks = Store(c).Read(s => s.List<StackDoc>("stack")).Where(d => filter.Count == 0 || filter.Contains(d.Status)).OrderBy(d => d.Created).ThenBy(d => d.Name, StringComparer.Ordinal).ToList();
        return Task.FromResult(Page(c, "StackSummaries", stacks, d => new XElement("member",
            new XElement("StackId", d.StackId), new XElement("StackName", d.Name), d.Description is null ? null : new XElement("TemplateDescription", d.Description),
            new XElement("CreationTime", Iso(d.Created)), d.Updated is null ? null : new XElement("LastUpdatedTime", Iso(d.Updated.Value)),
            d.Deleted is null ? null : new XElement("DeletionTime", Iso(d.Deleted.Value)), new XElement("StackStatus", d.Status),
            d.StatusReason is null ? null : new XElement("StackStatusReason", d.StatusReason), d.ParentId is null ? null : new XElement("ParentId", d.ParentId),
            d.RootId is null ? null : new XElement("RootId", d.RootId), Drift(d.DriftStatus, d.DriftTime))));
    }

    private Task<object?[]> DescribeStackEvents(AwsContext c)
    {
        var name = c.Query.Required("StackName");
        var events = Store(c).Read(s =>
        {
            var d = Require(s, name);
            c.Authorize("cloudformation:DescribeStackEvents", Resolve(c, d, ""));
            return s.List<EventDoc>("event", d.StackId + "/").OrderByDescending(e => e.Time).ThenByDescending(e => e.EventId, StringComparer.Ordinal).ToList();
        });
        return Task.FromResult(Page(c, "StackEvents", events, e => new XElement("member",
            new XElement("StackId", e.StackId), new XElement("EventId", e.EventId), new XElement("StackName", e.StackName), new XElement("LogicalResourceId", e.Logical),
            e.Physical is null ? null : new XElement("PhysicalResourceId", e.Physical), new XElement("ResourceType", e.Type), new XElement("Timestamp", Iso(e.Time)),
            new XElement("ResourceStatus", e.Status), e.Reason is null ? null : new XElement("ResourceStatusReason", e.Reason), e.Token is null ? null : new XElement("ClientRequestToken", e.Token))));
    }

    private static IEnumerable<ResourceDoc> Visible(StackDoc d) => d.Resources.Where(r => r.Status.Length > 0);

    private XElement ResourceElement(StackDoc d, ResourceDoc r, bool detail) => new(detail ? "StackResourceDetail" : "member",
        detail ? new XElement("StackName", d.Name) : null, detail ? new XElement("StackId", d.StackId) : null,
        new XElement("LogicalResourceId", r.Logical), r.Physical is null ? null : new XElement("PhysicalResourceId", r.Physical), new XElement("ResourceType", r.Type),
        new XElement(detail ? "LastUpdatedTimestamp" : "Timestamp", Iso(r.Updated)), new XElement("ResourceStatus", r.Status),
        r.Reason is null ? null : new XElement("ResourceStatusReason", r.Reason), ResourceDrift(r.DriftStatus, r.DriftTime));

    private Task<object?[]> DescribeStackResource(AwsContext c)
    {
        var name = c.Query.Required("StackName");
        var logical = c.Query.Required("LogicalResourceId");
        var (d, r) = Store(c).Read(s =>
        {
            var stack = Require(s, name);
            return (stack, stack.Resources.FirstOrDefault(x => x.Logical == logical && x.Status.Length > 0) ?? throw Bad($"Resource {logical} does not exist for stack {name}"));
        });
        c.Authorize("cloudformation:DescribeStackResource", Resolve(c, d, ""));
        return Task.FromResult<object?[]>([ResourceElement(d, r, true)]);
    }

    private Task<object?[]> DescribeStackResources(AwsContext c)
    {
        var name = c.Query["StackName"];
        var physical = c.Query["PhysicalResourceId"];
        if ((name is null) == (physical is null)) throw Bad("Exactly one of StackName or PhysicalResourceId must be specified.");
        var logical = c.Query["LogicalResourceId"];
        var (d, rows) = Store(c).Read(s =>
        {
            var stack = name is not null ? Require(s, name) : s.List<StackDoc>("stack").FirstOrDefault(x => x.Deleted is null && x.Resources.Any(r => r.Physical == physical)) ?? throw Bad($"Stack for {physical} does not exist");
            return (stack, Visible(stack).Where(r => (logical is null || r.Logical == logical)).ToList());
        });
        c.Authorize("cloudformation:DescribeStackResources", Resolve(c, d, ""));
        return Task.FromResult<object?[]>([new XElement("StackResources", rows.Select(r => new XElement("member",
            new XElement("StackName", d.Name), new XElement("StackId", d.StackId), new XElement("LogicalResourceId", r.Logical), r.Physical is null ? null : new XElement("PhysicalResourceId", r.Physical),
            new XElement("ResourceType", r.Type), new XElement("Timestamp", Iso(r.Updated)), new XElement("ResourceStatus", r.Status), r.Reason is null ? null : new XElement("ResourceStatusReason", r.Reason),
            ResourceDrift(r.DriftStatus, r.DriftTime))))]);
    }

    private Task<object?[]> ListStackResources(AwsContext c)
    {
        var d = Store(c).Read(s => Require(s, c.Query.Required("StackName")));
        c.Authorize("cloudformation:ListStackResources", Resolve(c, d, ""));
        return Task.FromResult(Page(c, "StackResourceSummaries", Visible(d).ToList(), r => ResourceElement(d, r, false)));
    }

    private Task<object?[]> GetTemplate(AwsContext c)
    {
        var name = c.Query["StackName"];
        var changeSet = c.Query["ChangeSetName"];
        if (name is null && changeSet is null) throw Bad("Either StackName or ChangeSetName must be specified.");
        var text = Store(c).Read(s =>
        {
            if (changeSet is not null)
            {
                var cs = FindChangeSet(s, changeSet, name) ?? throw new AwsException("ChangeSetNotFound", $"ChangeSet [{changeSet}] does not exist", 404);
                c.Authorize("cloudformation:GetTemplate", cs.StackId);
                return cs.Template;
            }
            var d = Require(s, name!);
            c.Authorize("cloudformation:GetTemplate", Resolve(c, d, ""));
            return d.Template;
        });
        return Task.FromResult<object?[]>([new XElement("TemplateBody", text), new XElement("StagesAvailable", new XElement("member", "Original"), new XElement("member", "Processed"))]);
    }

    private static readonly HashSet<string> IamResourceTypes = new(StringComparer.Ordinal) { "AWS::IAM::Role", "AWS::IAM::User", "AWS::IAM::Group", "AWS::IAM::Policy", "AWS::IAM::ManagedPolicy" };

    private static (List<string> Capabilities, string? Reason) CapabilitiesOf(ParsedTemplate template)
    {
        var iam = template.Resources.Values.Where(r => IamResourceTypes.Contains(r.Type)).ToList();
        if (iam.Count == 0) return ([], null);
        var named = iam.Any(r => r.Properties.Any(p => p.Key is "RoleName" or "UserName" or "GroupName" or "ManagedPolicyName"));
        return ([named ? "CAPABILITY_NAMED_IAM" : "CAPABILITY_IAM"],
            $"The following resource(s) require capabilities: [{string.Join(", ", iam.Select(r => r.Type).Distinct())}]");
    }

    private async Task<(ParsedTemplate Template, string Text)> TemplateForInspectionAsync(AwsContext c)
    {
        var stack = c.Query["StackName"];
        if (stack is not null && c.Query["TemplateBody"] is null && c.Query["TemplateURL"] is null)
        {
            var d = Store(c).Read(s => Require(s, stack));
            c.Authorize("cloudformation:GetTemplateSummary", Resolve(c, d, ""));
            return (ParseTemplate(d.Template), d.Template);
        }
        c.Authorize("cloudformation:GetTemplateSummary", "*");
        var text = await TemplateTextAsync(c, null);
        return (ParseTemplate(text), text);
    }

    private static XElement ParameterDeclaration(ParameterDefinition p) => new("member",
        new XElement("ParameterKey", p.Name), p.Default is null ? null : new XElement("DefaultValue", Evaluator.Text(p.Default)), new XElement("ParameterType", p.Type),
        new XElement("NoEcho", p.NoEcho ? "true" : "false"), p.Description is null ? null : new XElement("Description", p.Description),
        new XElement("ParameterConstraints", p.AllowedValues is null ? null : new XElement("AllowedValues", p.AllowedValues.Select(v => new XElement("member", v)))));

    private async Task<object?[]> GetTemplateSummary(AwsContext c)
    {
        var (template, _) = await TemplateForInspectionAsync(c);
        var (capabilities, reason) = CapabilitiesOf(template);
        return
        [
            new XElement("Parameters", template.Parameters.Values.Select(ParameterDeclaration)),
            template.Description is null ? null : new XElement("Description", template.Description),
            new XElement("Capabilities", capabilities.Select(x => new XElement("member", x))), reason is null ? null : new XElement("CapabilitiesReason", reason),
            new XElement("ResourceTypes", template.Resources.Values.Select(r => r.Type).Distinct().Order(StringComparer.Ordinal).Select(x => new XElement("member", x))),
            new XElement("Version", template.Root["AWSTemplateFormatVersion"]?.ToString() ?? "2010-09-09"),
        ];
    }

    private async Task<object?[]> ValidateTemplate(AwsContext c)
    {
        c.Authorize("cloudformation:ValidateTemplate", "*");
        var text = await TemplateTextAsync(c, null);
        var template = ParseTemplate(text);
        var unknown = template.Resources.Values.Where(r => !Planner.IsKnownType(r.Type) && !r.Type.StartsWith("Custom::", StringComparison.Ordinal) && r.Type != "AWS::CloudFormation::CustomResource")
            .Select(r => r.Type).Distinct().ToList();
        if (unknown.Count > 0) throw Bad($"Template format error: Unrecognized resource types: [{string.Join(", ", unknown)}]");
        foreach (var r in template.Resources.Values)
            foreach (var dep in r.DependsOn)
                if (!template.Resources.ContainsKey(dep)) throw Bad($"Template format error: Unresolved resource dependencies [{dep}] in the Resources block of the template");
        var (capabilities, reason) = CapabilitiesOf(template);
        return
        [
            new XElement("Parameters", template.Parameters.Values.Select(ParameterDeclaration)),
            template.Description is null ? null : new XElement("Description", template.Description),
            new XElement("Capabilities", capabilities.Select(x => new XElement("member", x))), reason is null ? null : new XElement("CapabilitiesReason", reason),
        ];
    }
}
