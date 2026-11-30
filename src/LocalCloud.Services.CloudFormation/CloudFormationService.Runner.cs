using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalCloud.Core;
using LocalCloud.Services.CloudFormation.Providers;
using LocalCloud.Services.CloudFormation.Template;

namespace LocalCloud.Services.CloudFormation;

public sealed partial class CloudFormationService
{
    private const int Parallelism = 4;

    private sealed class Run(string account, string region, string stackId, ServiceStore store)
    {
        public string Account { get; } = account;
        public string Region { get; } = region;
        public string StackId { get; } = stackId;
        public ServiceStore Store { get; } = store;
        public TemplatePlan? Plan { get; set; }
        public readonly object Lock = new();
    }

    private sealed class Step
    {
        public bool Finished { get; set; }
        public List<(string Logical, string Action)> Start { get; } = [];
    }

    private async Task RunStackAsync(string account, string region, string stackId)
    {
        var run = new Run(account, region, stackId, Store(account, region));
        run.Store.Write(s => Recover(s, stackId));
        var running = new Dictionary<string, Task>(StringComparer.Ordinal);
        while (true)
        {
            _stop.ThrowIfCancellationRequested();
            foreach (var done in running.Where(r => r.Value.IsCompleted).ToList())
            {
                await done.Value;
                running.Remove(done.Key);
            }
            var step = run.Store.Write(s => Advance(s, stackId));
            if (step.Finished && running.Count == 0) return;
            foreach (var (logical, action) in step.Start)
            {
                var key = logical + "|" + action;
                running[key] = Task.Run(() => ExecuteAsync(run, logical, action), CancellationToken.None);
            }
            if (running.Count > 0) await Task.WhenAny(running.Values.Append(Task.Delay(300, _stop)));
            else if (!step.Finished && step.Start.Count == 0) await Task.Delay(50, _stop);
        }
    }

    /// <summary>After a restart a task marked running may or may not have finished. It runs again and checks for its own earlier work.</summary>
    private static void Recover(ServiceStore.Session s, string stackId)
    {
        var d = s.Get<StackDoc>("stack", stackId);
        if (d?.Operation is not { } op) return;
        foreach (var t in op.Tasks.Where(t => t.State == "Running")) { t.State = "Pending"; t.Resumed = true; }
        Save(s, d);
    }

    // ---- state transitions ----

    private Step Advance(ServiceStore.Session s, string stackId)
    {
        var step = new Step();
        var d = s.Get<StackDoc>("stack", stackId);
        if (d?.Operation is not { } op) { s.Delete("active", stackId); step.Finished = true; return step; }
        var running = op.Tasks.Count(t => t.State == "Running");
        var changed = false;
        switch (op.Phase)
        {
            case "Forward":
                if (op.Failure is null && !op.Tasks.Any(t => t.State == "Failed"))
                {
                    if (op.CancelRequested) op.Failure = "Update cancelled by user request.";
                    else if (d.TimeoutMinutes is { } minutes && _engine.Clock.Now - op.Started > TimeSpan.FromMinutes(minutes)) op.Failure = d.Operation.Kind == "Create" ? "Stack creation timed out." : "Stack update timed out.";
                }
                if (op.Failure is not null || op.Tasks.Any(t => t.State == "Failed"))
                {
                    if (running > 0) { Save(s, d); return step; }
                    BeginRollback(s, d, op);
                    Save(s, d);
                    return step;
                }
                if (op.Tasks.All(t => t.State is "Done" or "Skipped")) { CompleteForward(s, d, op); Save(s, d); step.Finished = d.Operation is null; return step; }
                changed |= StartRunnable(d, op, step, running, forward: true);
                break;
            case "Rollback":
            case "Delete":
                if (op.Tasks.Any(t => t.State == "Failed") && running == 0)
                {
                    FailTerminal(s, d, op);
                    Save(s, d);
                    step.Finished = true;
                    return step;
                }
                if (op.Tasks.All(t => t.State is "Done" or "Skipped")) { CompleteReverse(s, d, op); Save(s, d); step.Finished = d.Operation is null; return step; }
                if (!op.Tasks.Any(t => t.State == "Failed")) changed |= StartRunnable(d, op, step, running, forward: false);
                break;
            case "Cleanup":
                if (op.Tasks.All(t => t.State is "Done" or "Skipped" or "Failed")) { FinishUpdate(s, d, op); Save(s, d); step.Finished = d.Operation is null; return step; }
                foreach (var t in op.Tasks.Where(t => t.State == "Pending").Take(Math.Max(0, Parallelism - running))) { t.State = "Running"; step.Start.Add((t.Logical, t.Action)); changed = true; }
                break;
            default:
                s.Delete("active", stackId);
                step.Finished = true;
                return step;
        }
        if (changed) Save(s, d);
        return step;
    }

    private static bool StartRunnable(StackDoc d, OperationDoc op, Step step, int running, bool forward)
    {
        var changed = false;
        var byName = op.Tasks.ToDictionary(t => t.Logical, StringComparer.Ordinal);
        foreach (var t in op.Tasks.Where(t => t.State == "Pending").ToList())
        {
            if (running + step.Start.Count >= Parallelism) break;
            var resource = d.Resources.First(r => r.Logical == t.Logical);
            bool ready;
            if (forward) ready = resource.DependsOn.All(dep => !byName.TryGetValue(dep, out var x) || x.State is "Done" or "Skipped");
            else ready = d.Resources.Where(r => r.DependsOn.Contains(t.Logical)).All(r => !byName.TryGetValue(r.Logical, out var x) || x.State is "Done" or "Skipped");
            if (!ready) continue;
            t.State = "Running";
            step.Start.Add((t.Logical, t.Action));
            changed = true;
        }
        return changed;
    }

    private void BeginRollback(ServiceStore.Session s, StackDoc d, OperationDoc op)
    {
        var failed = op.Tasks.Where(t => t.State == "Failed").Select(t => t.Logical).ToList();
        var creating = op.Kind == "Create";
        var reason = op.Failure ?? $"The following resource(s) failed to {(creating ? "create" : "update")}: [{string.Join(", ", failed)}]. ";
        if (op.Failure is null) op.Failure = reason;
        if (!op.Rollback)
        {
            d.Status = creating ? "CREATE_FAILED" : "UPDATE_FAILED";
            d.StatusReason = reason;
            d.Operation = null;
            if (op.ChangeSetId is not null) MarkChangeSet(s, d, op.ChangeSetId, "EXECUTE_FAILED");
            StackEvent(s, d, reason);
            s.Delete("active", d.StackId);
            return;
        }
        d.Status = creating ? "ROLLBACK_IN_PROGRESS" : "UPDATE_ROLLBACK_IN_PROGRESS";
        d.StatusReason = reason;
        var tasks = new List<TaskDoc>();
        foreach (var t in op.Tasks.Where(t => t.Decision is "Create" or "Update" or "Replace" || (t.State == "Failed" && t.Decision == "")))
        {
            if (t.Decision == "") continue;
            tasks.Add(new TaskDoc { Logical = t.Logical, Action = t.Decision == "Update" ? "Restore" : "DeleteNew", Decision = t.Decision });
        }
        op.Phase = "Rollback";
        op.Tasks = tasks;
        StackEvent(s, d, reason);
    }

    private void FailTerminal(ServiceStore.Session s, StackDoc d, OperationDoc op)
    {
        var failed = string.Join(", ", op.Tasks.Where(t => t.State == "Failed").Select(t => t.Logical));
        var detail = op.Tasks.FirstOrDefault(t => t.State == "Failed")?.Error;
        var reason = $"The following resource(s) failed to delete: [{failed}]. {detail}".Trim();
        s.Delete("active", d.StackId);
        switch (op.Phase)
        {
            case "Delete":
                d.Status = "DELETE_FAILED";
                d.Operation = null;
                break;
            case "Rollback" when op.Kind == "Create":
                d.Status = "ROLLBACK_FAILED";
                d.Operation = null;
                break;
            default:
                d.Status = "UPDATE_ROLLBACK_FAILED";
                op.Phase = "RollbackFailed";
                break;
        }
        d.StatusReason = reason;
        StackEvent(s, d, reason);
    }

    private void CompleteForward(ServiceStore.Session s, StackDoc d, OperationDoc op)
    {
        var plan = PlanFor(s, ParseTemplate(d.Template), EffectiveOf(d), RegionOf(d), AccountOf(d), d.Name, d.StackId, d.NotificationArns);
        try { d.Outputs = ComputeOutputs(s, d, plan); }
        catch (AwsException e)
        {
            op.Failure = e.Message;
            return;
        }
        if (op.Kind == "Create")
        {
            d.Status = "CREATE_COMPLETE";
            d.StatusReason = null;
            d.Operation = null;
            StackEvent(s, d, null);
            s.Delete("active", d.StackId);
            return;
        }
        var cleanup = new List<TaskDoc>();
        foreach (var r in d.Resources)
        {
            if (!plan.Has(r.Logical)) cleanup.Add(new TaskDoc { Logical = r.Logical, Action = "Cleanup" });
            else if (r.Replaced is not null) cleanup.Add(new TaskDoc { Logical = r.Logical, Action = "Cleanup" });
        }
        if (cleanup.Count == 0) { FinishUpdate(s, d, op); return; }
        op.Phase = "Cleanup";
        op.Tasks = cleanup;
        d.Status = "UPDATE_COMPLETE_CLEANUP_IN_PROGRESS";
        StackEvent(s, d, null);
    }

    private void FinishUpdate(ServiceStore.Session s, StackDoc d, OperationDoc op)
    {
        var plan = PlanFor(s, ParseTemplate(d.Template), EffectiveOf(d), RegionOf(d), AccountOf(d), d.Name, d.StackId, d.NotificationArns);
        d.Resources = d.Resources.Where(r => plan.Has(r.Logical) || r.Status == "DELETE_FAILED").ToList();
        d.Status = "UPDATE_COMPLETE";
        d.StatusReason = null;
        d.Previous = null;
        d.Operation = null;
        StackEvent(s, d, null);
        if (op.ChangeSetId is not null) MarkChangeSet(s, d, op.ChangeSetId, "EXECUTE_COMPLETE");
        s.Delete("active", d.StackId);
    }

    private void CompleteReverse(ServiceStore.Session s, StackDoc d, OperationDoc op)
    {
        s.Delete("active", d.StackId);
        if (op.Phase == "Delete" || (op.Phase == "Rollback" && op.Kind == "Create" && op.DeleteAfterRollback))
        {
            d.Status = "DELETE_COMPLETE";
            d.StatusReason = null;
            d.Deleted = _engine.Clock.Now;
            d.Operation = null;
            d.Outputs = [];
            s.Delete("stackname", d.Name);
            foreach (var r in d.Resources.Where(r => r.Status != "DELETE_SKIPPED")) r.Status = "DELETE_COMPLETE";
            StackEvent(s, d, null);
            return;
        }
        if (op.Kind == "Create")
        {
            d.Status = "ROLLBACK_COMPLETE";
            d.Operation = null;
            StackEvent(s, d, d.StatusReason);
            return;
        }
        var previous = d.Previous!;
        d.Template = previous.Template;
        d.Parameters = previous.Parameters;
        d.Tags = previous.Tags;
        d.Capabilities = previous.Capabilities;
        d.RoleArn = previous.RoleArn;
        d.Outputs = previous.Outputs;
        d.Resources = previous.Resources;
        d.Description = previous.Description;
        d.Imports = previous.Imports;
        d.NotificationArns = previous.NotificationArns;
        d.Status = "UPDATE_ROLLBACK_COMPLETE";
        d.Previous = null;
        d.Operation = null;
        StackEvent(s, d, null);
        if (op.ChangeSetId is not null) MarkChangeSet(s, d, op.ChangeSetId, "EXECUTE_FAILED");
    }

    private static void MarkChangeSet(ServiceStore.Session s, StackDoc d, string id, string execution)
    {
        if (s.Get<ChangeSetDoc>("changeset", id) is { } cs) { cs.ExecutionStatus = execution; s.Put("changeset", id, cs); }
    }

    private static string AccountOf(StackDoc d) => d.StackId.Split(':')[4];
    private static string RegionOf(StackDoc d) => d.StackId.Split(':')[3];

    private List<OutputDoc> ComputeOutputs(ServiceStore.Session s, StackDoc d, TemplatePlan plan)
    {
        var evaluator = EvaluatorFor(d, plan, s);
        var outputs = new List<OutputDoc>();
        var secrets = d.Parameters.Where(p => p.NoEcho).Select(p => ValueOf(p, d.StackId)).SelectMany(v => new[] { v.Value, v.Effective }).Where(v => v.Length > 0).Distinct().ToList();
        foreach (var (name, body) in plan.Template.Outputs)
        {
            var output = (JsonObject)body!;
            if (output["Condition"] is { } cond && !evaluator.Condition(Evaluator.Text(cond))) continue;
            var value = evaluator.Evaluate(output["Value"]);
            var plain = value is JsonArray many ? string.Join(",", many.Select(Evaluator.Text)) : Evaluator.Text(value);
            if (secrets.Any(x => plain.Contains(x, StringComparison.Ordinal))) value = JsonValue.Create(Masked);
            var export = output["Export"] is JsonObject e ? Evaluator.Text(evaluator.Evaluate(e["Name"])) : null;
            outputs.Add(new OutputDoc { Key = name, Value = value is JsonArray list ? string.Join(",", list.Select(Evaluator.Text)) : Evaluator.Text(value), Description = output["Description"]?.ToString(), ExportName = export });
        }
        foreach (var old in d.Outputs.Where(o => o.ExportName is not null))
        {
            var now = outputs.FirstOrDefault(o => o.ExportName == old.ExportName);
            if (now is not null && now.Value == old.Value) continue;
            if (ImportersOf(s, old.ExportName!, d.StackId) is { Count: > 0 } users) throw Bad($"Cannot update value of export {old.ExportName} as it is in use by {string.Join(", ", users)}");
        }
        return outputs;
    }

    private Evaluator EvaluatorFor(StackDoc d, TemplatePlan plan, ServiceStore.Session? s)
    {
        var exports = s is null ? null : ExportsOf(s, d.StackId);
        return new Evaluator
        {
            Template = plan.Template, Parameters = plan.Values, Region = RegionOf(d), Account = AccountOf(d), StackName = d.Name, StackId = d.StackId, NotificationArns = d.NotificationArns,
            ResourceId = name => d.Resources.FirstOrDefault(r => r.Logical == name)?.Physical,
            ResourceAttribute = (name, attribute) => AttributeOf(d, name, attribute),
            ImportValue = export => exports?.GetValueOrDefault(export) ?? Store(AccountOf(d), RegionOf(d)).Read(x => ExportsOf(x, d.StackId).GetValueOrDefault(export)),
        };
    }

    private JsonNode AttributeOf(StackDoc d, string logical, string attribute)
    {
        var r = d.Resources.FirstOrDefault(x => x.Logical == logical);
        if (r is null || !r.Attributes.TryGetValue(attribute, out var value)) throw Bad($"Template error: attribute {attribute} of resource {logical} is not available.");
        return JsonValue.Create(value.StartsWith("sealed:", StringComparison.Ordinal) ? Unseal(value[7..], d.StackId) : value)!;
    }

    private JsonObject OpenProps(StackDoc d, ResourceDoc r) =>
        r.PropertiesSealed is null ? new JsonObject() : JsonNode.Parse(Unseal(r.PropertiesSealed, d.StackId)) as JsonObject ?? new JsonObject();

    private static ResourceProvider ProviderOf(CloudFormationService svc, string type) => type == Planner.NestedType ? svc._nested : ProviderRegistry.All[type];

    // ---- executing one task ----

    private async Task ExecuteAsync(Run run, string logical, string action)
    {
        try
        {
            switch (action)
            {
                case "Apply": await ApplyAsync(run, logical); break;
                case "Restore": await RestoreAsync(run, logical); break;
                default: await RemoveAsync(run, logical, action); break;
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is not OutOfMemoryException) { RecordFailure(run, logical, action, e); }
    }

    private void RecordFailure(Run run, string logical, string action, Exception e)
    {
        var message = e is AwsException ? e.Message : "Internal failure: " + e.Message;
        run.Store.Write(s =>
        {
            var d = s.Get<StackDoc>("stack", run.StackId)!;
            var op = d.Operation!;
            var task = op.Tasks.First(t => t.Logical == logical && t.Action == action);
            var r = d.Resources.First(x => x.Logical == logical);
            if (action == "Cleanup")
            {
                task.State = "Done";
                task.Error = message;
                Event(s, d, logical, r.Physical, r.Type, "DELETE_FAILED", message);
                Save(s, d);
                return;
            }
            task.State = "Failed";
            task.Error = message;
            if (task.Decision == "") task.Decision = r.Physical is null ? "Create" : "Update";
            r.Status = action switch { "Apply" => task.Decision == "Create" ? "CREATE_FAILED" : "UPDATE_FAILED", "Restore" => "UPDATE_FAILED", _ => "DELETE_FAILED" };
            r.Reason = message;
            r.Updated = _engine.Clock.Now;
            Event(s, d, logical, r.Physical, r.Type, r.Status, message);
            if (action == "Apply") op.Failure ??= $"The following resource(s) failed to {(op.Kind == "Create" ? "create" : "update")}: [{logical}]. ";
            Save(s, d);
        });
    }

    private TemplatePlan PlanOf(Run run, StackDoc d)
    {
        lock (run.Lock)
            return run.Plan ??= run.Store.Read(s => PlanFor(s, ParseTemplate(d.Template), EffectiveOf(d), run.Region, run.Account, d.Name, d.StackId, d.NotificationArns));
    }

    private ProviderContext ContextFor(StackDoc d, Principal principal, string logical, string hint, JsonObject properties) => new()
    {
        Caller = Caller, Principal = principal, Region = RegionOf(d), Account = AccountOf(d), StackName = d.Name, StackId = d.StackId, Logical = logical, NameHint = hint,
        Cancel = _stop, Properties = properties, Now = _engine.Clock.Now,
    };

    private Dictionary<string, string> SealAttributes(ResourceProvider provider, Dictionary<string, string> attributes, string stackId) =>
        attributes.ToDictionary(a => a.Key, a => provider.Sensitive.Contains(a.Key) ? "sealed:" + Seal(a.Value, stackId) : a.Value);

    private async Task ApplyAsync(Run run, string logical)
    {
        var store = run.Store;
        var d = store.Read(s => s.Get<StackDoc>("stack", run.StackId))!;
        var plan = PlanOf(run, d);
        var def = plan.Resource(logical);
        var evaluator = EvaluatorFor(d, plan, null);
        var props = evaluator.Evaluate(def.Properties) as JsonObject ?? new JsonObject();
        if (Evaluator.HasUnknown(props)) throw Bad("A resource attribute was not available when its value was needed.");
        Planner.ValidateProperties(def, props);
        var res = d.Resources.First(r => r.Logical == logical);
        var provider = ProviderOf(this, def.Type);
        JsonObject? oldProps = null;
        string decision;
        if (res.Physical is null) decision = "Create";
        else
        {
            oldProps = OpenProps(d, res);
            decision = Planner.Decide(res.Type, oldProps, def, props).Decision switch { Decision.None => "None", Decision.Update => "Update", _ => "Replace" };
        }
        if (decision == "None")
        {
            store.Write(s =>
            {
                var x = s.Get<StackDoc>("stack", run.StackId)!;
                var t = x.Operation!.Tasks.First(t => t.Logical == logical && t.Action == "Apply");
                t.State = "Done";
                t.Decision = "None";
                Save(s, x);
            });
            return;
        }
        if (decision != "Create")
        {
            var denied = Planner.PolicyDenies(d.Operation!.PolicyOverride ?? d.StackPolicy, decision == "Update" ? "Update:Modify" : "Update:Replace", logical, def.Type);
            if (denied is not null) throw Bad(denied);
        }
        var hint = decision == "Replace" ? NameFor(d.Name, logical) : res.NameHint;
        var creating = decision is "Create" or "Replace";
        store.Write(s =>
        {
            var x = s.Get<StackDoc>("stack", run.StackId)!;
            var r = x.Resources.First(q => q.Logical == logical);
            var t = x.Operation!.Tasks.First(q => q.Logical == logical && q.Action == "Apply");
            t.Decision = decision;
            if (decision == "Replace")
            {
                var old = Clone(r);
                old.Replaced = null;
                r.Replaced = old;
                r.NameHint = hint;
                r.Physical = null;
                r.Attributes = new();
            }
            if (creating) r.PropertiesSealed = Seal(props.ToJsonString(Wire.Options), x.StackId);
            else r.PendingSealed = Seal(props.ToJsonString(Wire.Options), x.StackId);
            r.Status = creating ? "CREATE_IN_PROGRESS" : "UPDATE_IN_PROGRESS";
            r.Reason = creating ? "Resource creation Initiated" : "Resource update Initiated";
            r.Updated = _engine.Clock.Now;
            Event(s, x, logical, r.Physical, r.Type, r.Status, r.Reason);
            Save(s, x);
        });
        if (BeforeResource is { } hook) await hook(d.Name, logical, _stop);
        _stop.ThrowIfCancellationRequested();

        var principal = PrincipalOf(d.Caller, d.RoleArn);
        var resolved = await ResolveDynamicAsync(props, principal, RegionOf(d), _stop);
        var context = ContextFor(d, principal, logical, hint, resolved);
        var resumed = d.Operation!.Tasks.First(t => t.Logical == logical && t.Action == "Apply").Resumed;
        ProviderResult result;
        if (creating)
        {
            try { result = await provider.CreateAsync(context); }
            catch (AwsException e) when (resumed && IsAlreadyThere(e)) { result = await provider.ReadAsync(context, provider.GuessPhysical(context), props) ?? throw new AwsException(e.Code, e.Message, e.Status); }
        }
        else result = await provider.UpdateAsync(context, oldProps!, res.Physical!);
        if (AfterResource is { } after) await after(d.Name, logical, _stop);

        store.Write(s =>
        {
            var x = s.Get<StackDoc>("stack", run.StackId)!;
            var r = x.Resources.First(q => q.Logical == logical);
            var t = x.Operation!.Tasks.First(q => q.Logical == logical && q.Action == "Apply");
            r.Physical = result.Physical;
            r.Attributes = SealAttributes(provider, result.Attributes, x.StackId);
            r.PropertiesSealed = Seal(props.ToJsonString(Wire.Options), x.StackId);
            r.PendingSealed = null;
            r.Status = decision == "Create" ? "CREATE_COMPLETE" : "UPDATE_COMPLETE";
            r.Reason = null;
            r.Updated = _engine.Clock.Now;
            t.State = "Done";
            Event(s, x, logical, r.Physical, r.Type, decision == "Update" ? "UPDATE_COMPLETE" : "CREATE_COMPLETE", null);
            Save(s, x);
        });
    }

    private static bool IsAlreadyThere(AwsException e) =>
        e.Code.Contains("AlreadyExists", StringComparison.Ordinal) || e.Code is "ResourceInUseException" or "ResourceConflictException" or "ResourceExistsException" or "BucketAlreadyOwnedByYou" or "QueueNameExists";

    private async Task RestoreAsync(Run run, string logical)
    {
        var store = run.Store;
        var d = store.Read(s => s.Get<StackDoc>("stack", run.StackId))!;
        var old = d.Previous!.Resources.First(r => r.Logical == logical);
        var res = d.Resources.First(r => r.Logical == logical);
        var provider = ProviderOf(this, res.Type);
        var principal = PrincipalOf(d.Caller, d.RoleArn);
        var oldProps = OpenPrevious(d, old);
        var current = res.PendingSealed is not null ? JsonNode.Parse(Unseal(res.PendingSealed, d.StackId)) as JsonObject ?? new JsonObject() : OpenProps(d, res);
        store.Write(s =>
        {
            var x = s.Get<StackDoc>("stack", run.StackId)!;
            var r = x.Resources.First(q => q.Logical == logical);
            r.Status = "UPDATE_IN_PROGRESS";
            r.Reason = "Resource update rollback initiated";
            Event(s, x, logical, r.Physical, r.Type, "UPDATE_IN_PROGRESS", r.Reason);
            Save(s, x);
        });
        var context = ContextFor(d, principal, logical, old.NameHint, await ResolveDynamicAsync(oldProps, principal, RegionOf(d), _stop));
        await provider.UpdateAsync(context, current, old.Physical!);
        store.Write(s =>
        {
            var x = s.Get<StackDoc>("stack", run.StackId)!;
            var r = x.Resources.First(q => q.Logical == logical);
            r.Status = "UPDATE_COMPLETE";
            r.Reason = null;
            x.Operation!.Tasks.First(q => q.Logical == logical && q.Action == "Restore").State = "Done";
            Event(s, x, logical, r.Physical, r.Type, "UPDATE_COMPLETE", null);
            Save(s, x);
        });
    }

    private JsonObject OpenPrevious(StackDoc d, ResourceDoc old) => OpenProps(d, old);

    private async Task RemoveAsync(Run run, string logical, string action)
    {
        var store = run.Store;
        var d = store.Read(s => s.Get<StackDoc>("stack", run.StackId))!;
        var op = d.Operation!;
        var res = d.Resources.First(r => r.Logical == logical);
        var task = op.Tasks.First(t => t.Logical == logical && t.Action == action);
        var target = action == "Cleanup" && res.Replaced is not null ? res.Replaced : res;
        var skip = action switch
        {
            "Delete" => op.Retain.Contains(logical) || target.DeletionPolicy == "Retain",
            "DeleteNew" => task.Decision == "Create" && target.DeletionPolicy == "Retain",
            _ => res.Replaced is not null ? target.UpdateReplacePolicy == "Retain" : target.DeletionPolicy == "Retain",
        };
        store.Write(s =>
        {
            var x = s.Get<StackDoc>("stack", run.StackId)!;
            var r = x.Resources.First(q => q.Logical == logical);
            if (action != "Cleanup") { r.Status = "DELETE_IN_PROGRESS"; r.Reason = null; }
            r.Updated = _engine.Clock.Now;
            Event(s, x, logical, target.Physical, target.Type, "DELETE_IN_PROGRESS", null);
            Save(s, x);
        });
        if (!skip)
        {
            if (BeforeResource is { } before) await before(d.Name, logical, _stop);
            var provider = ProviderOf(this, target.Type);
            var principal = PrincipalOf(d.Caller, d.RoleArn);
            var props = OpenProps(d, target);
            JsonObject resolved;
            try { resolved = await ResolveDynamicAsync(props, principal, RegionOf(d), _stop); }
            catch (AwsException) { resolved = props; }
            var context = ContextFor(d, principal, logical, target.NameHint, resolved);
            var physical = target.Physical;
            if (physical is null)
            {
                try { physical = (await provider.ReadAsync(context, provider.GuessPhysical(context), props))?.Physical; }
                catch (AwsException e) when (e.Code == "NotImplemented" || e.Status is 400 or 404) { physical = null; }
            }
            if (physical is not null) await provider.DeleteAsync(context, physical, props);
            if (AfterResource is { } after) await after(d.Name, logical, _stop);
        }
        store.Write(s =>
        {
            var x = s.Get<StackDoc>("stack", run.StackId)!;
            var r = x.Resources.First(q => q.Logical == logical);
            var t = x.Operation!.Tasks.First(q => q.Logical == logical && q.Action == action);
            var status = skip ? "DELETE_SKIPPED" : "DELETE_COMPLETE";
            if (action == "Cleanup" && r.Replaced is not null) r.Replaced = null;
            else r.Status = status;
            r.Reason = null;
            t.State = "Done";
            Event(s, x, logical, target.Physical, target.Type, status, skip ? "Resource retained by policy" : null);
            Save(s, x);
        });
    }

    // ---- dynamic references ----

    private static readonly Regex DynamicPattern = new(@"\{\{resolve:(ssm|ssm-secure|secretsmanager):([^}]+)\}\}", RegexOptions.Compiled);

    internal async Task<JsonObject> ResolveDynamicAsync(JsonObject properties, Principal principal, string region, CancellationToken cancel) =>
        (JsonObject)(await ResolveNodeAsync(properties, principal, region, cancel, 0))!;

    private async Task<JsonNode?> ResolveNodeAsync(JsonNode? node, Principal principal, string region, CancellationToken cancel, int depth)
    {
        if (depth > 90) throw Bad("The properties are nested too deeply.");
        switch (node)
        {
            case JsonObject o:
                var copy = new JsonObject();
                foreach (var (k, v) in o) copy[k] = await ResolveNodeAsync(v, principal, region, cancel, depth + 1);
                return copy;
            case JsonArray a:
                var list = new JsonArray();
                foreach (var v in a) list.Add(await ResolveNodeAsync(v, principal, region, cancel, depth + 1));
                return list;
            case JsonValue v when v.TryGetValue<string>(out var text) && text.Contains("{{resolve:", StringComparison.Ordinal):
                var builder = new System.Text.StringBuilder();
                var last = 0;
                foreach (Match m in DynamicPattern.Matches(text))
                {
                    builder.Append(text, last, m.Index - last).Append(await ResolveReferenceAsync(m.Groups[1].Value, m.Groups[2].Value, principal, region, cancel));
                    last = m.Index + m.Length;
                }
                builder.Append(text, last, text.Length - last);
                return JsonValue.Create(builder.ToString());
            default: return node?.DeepClone();
        }
    }

    private async Task<string> ResolveReferenceAsync(string kind, string spec, Principal principal, string region, CancellationToken cancel)
    {
        var parts = spec.Split(':');
        if (kind == "secretsmanager")
        {
            if (!Caller.Has("secretsmanager")) throw AwsException.NotBuilt("cloudformation", "secretsmanager dynamic references (they need the local Secrets Manager service)");
            var request = new JsonObject { ["SecretId"] = parts[0] };
            if (parts.Length > 3 && parts[3].Length > 0) request["VersionStage"] = parts[3];
            if (parts.Length > 4 && parts[4].Length > 0) request["VersionId"] = parts[4];
            var secret = (await Caller.CallJsonAsync(principal, region, "secretsmanager", "GetSecretValue", request, cancel)).Text("SecretString") ?? "";
            if (parts.Length > 2 && parts[2].Length > 0) return Evaluator.Text((JsonNode.Parse(secret) as JsonObject)?[parts[2]]);
            return secret;
        }
        if (!Caller.Has("ssm")) throw AwsException.NotBuilt("cloudformation", "ssm dynamic references (they need the local Systems Manager service)");
        var name = parts.Length > 1 && int.TryParse(parts[^1], out _) ? string.Join(':', parts[..^1]) : spec;
        var version = parts.Length > 1 && int.TryParse(parts[^1], out _) ? ":" + parts[^1] : "";
        var response = await Caller.CallJsonAsync(principal, region, "ssm", "GetParameter", new JsonObject { ["Name"] = name + version, ["WithDecryption"] = kind == "ssm-secure" }, cancel);
        return response.Object("Parameter")?.Text("Value") ?? "";
    }
}
