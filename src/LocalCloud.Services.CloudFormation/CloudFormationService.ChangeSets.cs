using System.Text.Json.Nodes;
using System.Xml.Linq;
using LocalCloud.Core;
using LocalCloud.Services.CloudFormation.Providers;
using LocalCloud.Services.CloudFormation.Template;

namespace LocalCloud.Services.CloudFormation;

public sealed partial class CloudFormationService
{
    /// <summary>
    /// Compares the stack as it stands with a plan. A resource that is added or replaced has new values that later resources cannot know yet,
    /// so everything that reads from it is reported as dynamic.
    /// </summary>
    private List<ChangeDoc> Preview(ServiceStore.Session s, StackDoc d, TemplatePlan plan)
    {
        var changes = new List<ChangeDoc>();
        var current = d.Resources.Where(r => r.Status.Length > 0 && r.Physical is not null).ToDictionary(r => r.Logical, StringComparer.Ordinal);
        var volatileNames = new HashSet<string>(StringComparer.Ordinal);
        var exports = ExportsOf(s, d.StackId);
        var evaluator = new Evaluator
        {
            Template = plan.Template, Parameters = plan.Values, Region = RegionOf(d), Account = AccountOf(d), StackName = d.Name, StackId = d.StackId, NotificationArns = d.NotificationArns,
            ResourceId = name => volatileNames.Contains(name) || !current.ContainsKey(name) ? Evaluator.Unknown : current[name].Physical,
            ResourceAttribute = (name, attribute) => volatileNames.Contains(name) || !current.TryGetValue(name, out var r) || !r.Attributes.TryGetValue(attribute, out var v)
                ? JsonValue.Create(Evaluator.Unknown) : JsonValue.Create(v.StartsWith("sealed:", StringComparison.Ordinal) ? Unseal(v[7..], d.StackId) : v),
            ImportValue = e => exports.GetValueOrDefault(e),
        };
        foreach (var def in plan.Included)
        {
            var properties = evaluator.Evaluate(def.Properties) as JsonObject ?? new JsonObject();
            if (!current.TryGetValue(def.Logical, out var existing))
            {
                changes.Add(new ChangeDoc { Action = "Add", Logical = def.Logical, Type = def.Type, Replacement = null });
                volatileNames.Add(def.Logical);
                continue;
            }
            var change = Planner.Decide(existing.Type, OpenProps(d, existing), def, properties);
            if (change.Decision == Decision.None) continue;
            changes.Add(new ChangeDoc
            {
                Action = "Modify", Logical = def.Logical, Physical = existing.Physical, Type = def.Type, Replacement = change.Replacement,
                Scope = ["Properties"], Details = change.Details,
            });
            if (change.Decision == Decision.Replace) volatileNames.Add(def.Logical);
        }
        foreach (var gone in d.Resources.Where(r => r.Status.Length > 0 && !plan.Has(r.Logical)))
            changes.Add(new ChangeDoc { Action = "Remove", Logical = gone.Logical, Physical = gone.Physical, Type = gone.Type });
        return changes;
    }

    private static ChangeSetDoc? FindChangeSet(ServiceStore.Session s, string nameOrId, string? stackName)
    {
        if (nameOrId.StartsWith("arn:aws:cloudformation:", StringComparison.Ordinal)) return s.Get<ChangeSetDoc>("changeset", nameOrId);
        if (stackName is null) throw Bad("StackName must be specified when ChangeSetName is not an ARN.");
        var stack = Find(s, stackName);
        return stack is null ? null : s.List<ChangeSetDoc>("changeset").FirstOrDefault(x => x.StackId == stack.StackId && x.Name == nameOrId);
    }

    private static ChangeSetDoc RequireChangeSet(ServiceStore.Session s, string nameOrId, string? stackName) =>
        FindChangeSet(s, nameOrId, stackName) ?? throw new AwsException("ChangeSetNotFoundException", $"ChangeSet [{nameOrId}] does not exist", 404);

    private async Task<object?[]> CreateChangeSet(AwsContext c)
    {
        var stackName = c.Query.Required("StackName");
        var name = c.Query.Required("ChangeSetName");
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z][-A-Za-z0-9]{0,127}$")) throw Bad($"1 validation error detected: Value '{name}' at 'changeSetName' failed to satisfy constraint: Member must satisfy regular expression pattern: [a-zA-Z][-a-zA-Z0-9]*");
        var type = c.Query["ChangeSetType"] ?? "UPDATE";
        if (type is not ("CREATE" or "UPDATE")) throw type == "IMPORT" ? AwsException.NotBuilt("cloudformation", "ChangeSetType IMPORT") : Bad("ChangeSetType must be CREATE, UPDATE or IMPORT.");
        var existing = Store(c).Read(s => Find(s, stackName));
        if (type == "CREATE" && existing is not null && existing.Status != "REVIEW_IN_PROGRESS") throw new AwsException("AlreadyExistsException", $"Stack [{stackName}] already exists");
        if (type == "UPDATE" && existing is null) throw Bad($"Stack [{stackName}] does not exist");
        if (existing is not null) c.Authorize("cloudformation:CreateChangeSet", StackArn(c.Region, c.AccountId, existing.Name, StackIdPart(existing)));
        else c.Authorize("cloudformation:CreateChangeSet", StackArn(c.Region, c.AccountId, stackName));
        var text = await TemplateTextAsync(c, existing);
        var supplied = ReadParameters(c);
        var capabilities = ReadCapabilities(c);
        var role = c.Query["RoleARN"];
        if (role is not null) c.Authorize("iam:PassRole", role, conditions: [("iam:PassedToService", "cloudformation.amazonaws.com")]);
        var tags = ReadTags(c);
        var notifications = c.Query.List("NotificationARNs");
        var token = c.Query["ClientToken"];

        string stackId;
        if (existing is null)
        {
            stackId = await CreateStackCoreAsync(new StackRequest
            {
                Name = stackName, TemplateText = text, Parameters = supplied, Tags = tags, Capabilities = capabilities, RoleArn = role, Notifications = notifications, Review = true,
                Principal = c.Principal, Account = c.AccountId, Region = c.Region,
            }, c.Cancel);
            existing = Store(c).Read(s => Require(s, stackId));
        }
        stackId = existing.StackId;

        var template = ParseTemplate(text);
        var (parameters, effective) = await ResolveParametersAsync(template, supplied, existing, c.Principal, c.Region, stackId, c.Cancel);
        var created = _engine.Clock.Now;
        var id = $"arn:aws:cloudformation:{c.Region}:{c.AccountId}:changeSet/{name}/{Guid.NewGuid()}";
        var doc = new ChangeSetDoc
        {
            Id = id, Name = name, StackId = stackId, StackName = existing.Name, Type = type, Description = c.Query["Description"], Template = text, Parameters = parameters,
            Tags = tags.Count > 0 ? tags : existing.Tags, Capabilities = capabilities, RoleArn = role ?? existing.RoleArn, NotificationArns = notifications, Created = created,
        };
        Store(c).Write(s =>
        {
            if (s.List<ChangeSetDoc>("changeset").Any(x => x.StackId == stackId && x.Name == name)) throw new AwsException("AlreadyExistsException", $"ChangeSet [{name}] already exists in Stack [{existing.Name}]");
            if (s.List<ChangeSetDoc>("changeset").Count(x => x.StackId == stackId) >= 1000) throw new AwsException("LimitExceededException", "Too many change sets for this stack.");
            var stack = Require(s, stackId);
            var plan = PlanFor(s, template, effective, c.Region, c.AccountId, stack.Name, stackId, notifications.Count > 0 ? notifications : stack.NotificationArns);
            CheckCapabilities(plan, capabilities.Count > 0 ? capabilities : stack.Capabilities);
            if (type == "CREATE") doc.Changes = plan.Included.Select(r => new ChangeDoc { Action = "Add", Logical = r.Logical, Type = r.Type }).ToList();
            else
            {
                doc.Changes = Preview(s, stack, plan);
                if (doc.Changes.Count == 0)
                {
                    doc.Status = "FAILED";
                    doc.ExecutionStatus = "UNAVAILABLE";
                    doc.StatusReason = "The submitted information didn't contain changes. Submit different information to create a change set.";
                }
            }
            s.Put("changeset", id, doc);
        });
        return [new XElement("Id", id), new XElement("StackId", stackId)];
    }

    private Task<object?[]> DescribeChangeSet(AwsContext c)
    {
        var cs = Store(c).Read(s => RequireChangeSet(s, c.Query.Required("ChangeSetName"), c.Query["StackName"]));
        c.Authorize("cloudformation:DescribeChangeSet", cs.StackId);
        return Task.FromResult<object?[]>(
        [
            new XElement("ChangeSetName", cs.Name), new XElement("ChangeSetId", cs.Id), new XElement("StackId", cs.StackId), new XElement("StackName", cs.StackName),
            cs.Description is null ? null : new XElement("Description", cs.Description),
            new XElement("Parameters", cs.Parameters.Select(p => new XElement("member", new XElement("ParameterKey", p.Key), new XElement("ParameterValue", p.NoEcho ? Masked : ValueOf(p, cs.StackId).Value)))),
            new XElement("CreationTime", Iso(cs.Created)), new XElement("ExecutionStatus", cs.ExecutionStatus), new XElement("Status", cs.Status),
            cs.StatusReason is null ? null : new XElement("StatusReason", cs.StatusReason),
            new XElement("NotificationARNs", cs.NotificationArns.Select(n => new XElement("member", n))),
            new XElement("Capabilities", cs.Capabilities.Select(n => new XElement("member", n))),
            new XElement("Tags", cs.Tags.Select(t => new XElement("member", new XElement("Key", t.Key), new XElement("Value", t.Value)))),
            new XElement("Changes", cs.Changes.Select(ch => new XElement("member", new XElement("Type", "Resource"), new XElement("ResourceChange",
                new XElement("Action", ch.Action), new XElement("LogicalResourceId", ch.Logical), ch.Physical is null ? null : new XElement("PhysicalResourceId", ch.Physical),
                new XElement("ResourceType", ch.Type), ch.Replacement is null ? null : new XElement("Replacement", ch.Replacement),
                new XElement("Scope", ch.Scope.Select(x => new XElement("member", x))),
                new XElement("Details", ch.Details.Select(x => new XElement("member", new XElement("Target", new XElement("Attribute", "Properties"), new XElement("Name", x.Name),
                    new XElement("RequiresRecreation", x.Requires)), new XElement("Evaluation", x.Evaluation), new XElement("ChangeSource", "DirectModification")))))))),
        ]);
    }

    private Task<object?[]> ListChangeSets(AwsContext c)
    {
        var (d, sets) = Store(c).Read(s =>
        {
            var stack = Require(s, c.Query.Required("StackName"));
            return (stack, s.List<ChangeSetDoc>("changeset").Where(x => x.StackId == stack.StackId).OrderBy(x => x.Created).ToList());
        });
        c.Authorize("cloudformation:ListChangeSets", Resolve(c, d, ""));
        return Task.FromResult(Page(c, "Summaries", sets, x => new XElement("member", new XElement("StackId", x.StackId), new XElement("StackName", x.StackName),
            new XElement("ChangeSetId", x.Id), new XElement("ChangeSetName", x.Name), new XElement("ExecutionStatus", x.ExecutionStatus), new XElement("Status", x.Status),
            x.StatusReason is null ? null : new XElement("StatusReason", x.StatusReason), new XElement("CreationTime", Iso(x.Created)), x.Description is null ? null : new XElement("Description", x.Description))));
    }

    private Task<object?[]> DeleteChangeSet(AwsContext c)
    {
        Store(c).Write(s =>
        {
            var cs = RequireChangeSet(s, c.Query.Required("ChangeSetName"), c.Query["StackName"]);
            c.Authorize("cloudformation:DeleteChangeSet", cs.StackId);
            if (cs.ExecutionStatus == "EXECUTE_IN_PROGRESS") throw Bad($"ChangeSet [{cs.Name}] cannot be deleted while it is executing.");
            s.Delete("changeset", cs.Id);
        });
        return Task.FromResult(Array.Empty<object?>());
    }

    private async Task<object?[]> ExecuteChangeSet(AwsContext c)
    {
        var token = c.Query["ClientRequestToken"];
        var found = Store(c).Read(s =>
        {
            var cs = RequireChangeSet(s, c.Query.Required("ChangeSetName"), c.Query["StackName"]);
            return (cs, Require(s, cs.StackId));
        });
        var (change, stack) = found;
        c.Authorize("cloudformation:ExecuteChangeSet", StackArn(c.Region, c.AccountId, stack.Name, StackIdPart(stack)));
        if (change.ExecutionStatus == "EXECUTE_IN_PROGRESS" && token is not null && stack.Operation?.Token == token) return [];
        if (change.Status != "CREATE_COMPLETE" || change.ExecutionStatus != "AVAILABLE")
            throw new AwsException("InvalidChangeSetStatus", $"ChangeSet [{change.Id}] cannot be executed in its current status of [{change.Status}] and execution status of [{change.ExecutionStatus}]", 400);
        var template = ParseTemplate(change.Template);
        var effective = change.Parameters.ToDictionary(p => p.Key, p => ValueOf(p, change.StackId).Effective, StringComparer.Ordinal);
        if (change.Type == "CREATE")
        {
            Store(c).Write(s =>
            {
                var d = Require(s, change.StackId);
                if (d.Status != "REVIEW_IN_PROGRESS") throw Bad($"Stack [{d.Name}] is not in REVIEW_IN_PROGRESS.");
                var cs = s.Get<ChangeSetDoc>("changeset", change.Id)!;
                if (cs.ExecutionStatus != "AVAILABLE") throw new AwsException("InvalidChangeSetStatus", "The change set was already used.", 400);
                var plan = PlanFor(s, template, effective, RegionOf(d), AccountOf(d), d.Name, d.StackId, change.NotificationArns);
                CheckCapabilities(plan, change.Capabilities);
                d.Template = change.Template;
                d.Parameters = change.Parameters;
                d.Tags = change.Tags;
                d.Capabilities = change.Capabilities;
                d.RoleArn = change.RoleArn;
                d.NotificationArns = change.NotificationArns;
                d.Description = template.Description;
                d.Imports = plan.Imports;
                BeginCreate(s, d, plan, token);
                d.Operation!.ChangeSetId = change.Id;
                cs.ExecutionStatus = "EXECUTE_IN_PROGRESS";
                s.Put("changeset", cs.Id, cs);
                foreach (var other in s.List<ChangeSetDoc>("changeset").Where(x => x.StackId == d.StackId && x.Id != cs.Id && x.ExecutionStatus == "AVAILABLE")) { other.ExecutionStatus = "OBSOLETE"; s.Put("changeset", other.Id, other); }
                Save(s, d);
            });
            Kick(c.AccountId, c.Region);
            return [];
        }
        await StartUpdateAsync(AccountOf(stack), RegionOf(stack), stack.Name, change.Template, template, change.Parameters, effective, change.Tags, change.Capabilities, change.RoleArn, change.NotificationArns, null, null, token, change);
        Store(c).Write(s =>
        {
            var cs = s.Get<ChangeSetDoc>("changeset", change.Id)!;
            cs.ExecutionStatus = "EXECUTE_IN_PROGRESS";
            s.Put("changeset", cs.Id, cs);
            foreach (var other in s.List<ChangeSetDoc>("changeset").Where(x => x.StackId == stack.StackId && x.Id != cs.Id && x.ExecutionStatus == "AVAILABLE")) { other.ExecutionStatus = "OBSOLETE"; s.Put("changeset", other.Id, other); }
        });
        return [];
    }
}
