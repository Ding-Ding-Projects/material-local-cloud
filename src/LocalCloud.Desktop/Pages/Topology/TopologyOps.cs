using System.Text.Json.Nodes;
using LocalCloud.Client;
using LocalCloud.Desktop.Pages.DynamoDb;
using LocalCloud.Desktop.Pages.Iam;
using LocalCloud.Desktop.Pages.Kms;
using LocalCloud.Desktop.Pages.Logs;
using LocalCloud.Desktop.Pages.S3;
using LocalCloud.Desktop.Pages.Sqs;

namespace LocalCloud.Desktop.Pages.Topology;

public sealed record TopoNode(string Id, string Service, string Label, string Arn, string Detail)
{
    public bool External => Service == "external";
}

/// <summary>One relation. <see cref="Kind"/> is a short key such as redrive, encrypts, notifies, subscribes, attached, member or profile.</summary>
public sealed record TopoEdge(string From, string To, string Kind);

public sealed record TopoGraph(IReadOnlyList<TopoNode> Nodes, IReadOnlyList<TopoEdge> Edges, IReadOnlyList<string> Skipped);

public sealed record Placed(TopoNode Node, double X, double Y);

/// <summary>Reads the resources of every service the engine has and the relations between them. No drawing in here.</summary>
public static class TopologyOps
{
    public const double NodeWidth = 190, NodeHeight = 46, ColumnGap = 90, RowGap = 18, Margin = 24, HeaderHeight = 30;
    public static readonly string[] Services = ["s3", "sqs", "dynamodb", "kms", "iam", "logs", "external"];

    public static async Task<TopoGraph> CollectAsync(EngineClient client)
    {
        var nodes = new Dictionary<string, TopoNode>(StringComparer.Ordinal);
        var edges = new List<TopoEdge>();
        var skipped = new List<string>();
        var byArn = new Dictionary<string, string>(StringComparer.Ordinal);
        var pendingKey = new List<(string From, string KeyRef)>();
        var pendingArn = new List<(string From, string Arn, string Kind)>();

        void Add(TopoNode n) { nodes[n.Id] = n; if (n.Arn.Length > 0) byArn[n.Arn] = n.Id; }

        async Task Part(string name, Func<Task> work)
        {
            try { await work(); }
            catch (EngineException e) when (e.Code == "NotImplemented") { skipped.Add(name); }
            catch (EngineException e) { skipped.Add(name + ": " + e.Code); }
        }

        await Part("sqs", async () =>
        {
            var queues = await new SqsOps(client).ListAsync();
            foreach (var q in queues) Add(new TopoNode("sqs:" + q.Name, "sqs", q.Name, q.Arn, $"{q.Available} available, {q.InFlight} in flight"));
            foreach (var q in queues)
            {
                if (SqsOps.ParseRedrive(q.RedrivePolicy) is { } r) pendingArn.Add(("sqs:" + q.Name, r.Arn, "redrive"));
                if (q.KmsKey.Length > 0) pendingKey.Add(("sqs:" + q.Name, q.KmsKey));
            }
        });
        await Part("dynamodb", async () =>
        {
            foreach (var t in await new DynamoDbOps(client).ListAsync())
                Add(new TopoNode("dynamodb:" + t.Name, "dynamodb", t.Name, t.Arn, $"{t.Items} items" + (t.StreamEnabled ? ", stream " + t.StreamView : "")));
        });
        await Part("kms", async () =>
        {
            var ops = new KmsOps(client);
            var aliases = await ops.AliasesAsync();
            foreach (var k in await ops.ListAsync())
            {
                var alias = aliases.FirstOrDefault(a => a.KeyId == k.Id)?.Name;
                Add(new TopoNode("kms:" + k.Id, "kms", alias ?? k.Id[..Math.Min(8, k.Id.Length)], k.Arn, k.State + ", " + k.Spec));
                if (alias is not null) byArn[alias] = "kms:" + k.Id;
                byArn[k.Id] = "kms:" + k.Id;
            }
        });
        await Part("logs", async () =>
        {
            var ops = new LogsOps(client);
            foreach (var g in await ops.GroupsAsync())
            {
                var id = "logs:" + g.Name;
                Add(new TopoNode(id, "logs", g.Name, g.Arn, g.Retention is { } d ? $"{d} days" : "never expires"));
                if (g.KmsKey.Length > 0) pendingKey.Add((id, g.KmsKey));
                foreach (var f in await ops.SubscriptionsAsync(g.Name)) pendingArn.Add((id, f.Destination, "subscribes"));
            }
        });
        await Part("s3", async () =>
        {
            var ops = new S3Ops(client);
            foreach (var b in await ops.BucketsAsync())
            {
                var id = "s3:" + b.Name;
                Add(new TopoNode(id, "s3", b.Name, "arn:aws:s3:::" + b.Name, "bucket"));
                try { foreach (var n in await ops.NotificationsAsync(b.Name)) pendingArn.Add((id, n.Arn, "notifies")); }
                catch (EngineException) { }
            }
        });
        await Part("iam", async () =>
        {
            var ops = new IamOps(client);
            var policies = (await ops.PoliciesAsync("Local")).ToDictionary(p => p.Arn, p => p);
            foreach (var p in policies.Values) Add(new TopoNode("iam:policy:" + p.Name, "iam", p.Name, p.Arn, "policy"));
            var groups = await ops.GroupsAsync();
            foreach (var g in groups) Add(new TopoNode("iam:group:" + g.Name, "iam", g.Name, g.Arn, "group"));
            var users = await ops.UsersAsync(); var roles = await ops.RolesAsync();
            foreach (var u in users) Add(new TopoNode("iam:user:" + u.Name, "iam", u.Name, u.Arn, "user"));
            foreach (var r in roles) Add(new TopoNode("iam:role:" + r.Name, "iam", r.Name, r.Arn, "role"));
            foreach (var (kind, list) in new[] { (IamKind.User, users), (IamKind.Role, roles), (IamKind.Group, groups) })
                foreach (var e in list.Take(40))
                {
                    var id = $"iam:{kind.ToString().ToLowerInvariant()}:{e.Name}";
                    foreach (var p in await ops.AttachedAsync(kind, e.Name)) if (policies.ContainsKey(p.Arn)) edges.Add(new TopoEdge(id, "iam:policy:" + p.Name, "attached"));
                    if (kind == IamKind.User) foreach (var g in await ops.GroupsForUserAsync(e.Name)) edges.Add(new TopoEdge(id, "iam:group:" + g, "member"));
                }
            foreach (var p in await ops.InstanceProfilesAsync())
            {
                Add(new TopoNode("iam:profile:" + p.Name, "iam", p.Name, p.Arn, "instance profile"));
                foreach (var r in await ops.ProfileRolesAsync(p.Name)) edges.Add(new TopoEdge("iam:profile:" + p.Name, "iam:role:" + r, "profile"));
            }
        });

        foreach (var (from, arn, kind) in pendingArn)
        {
            if (!byArn.TryGetValue(arn, out var to))
            {
                to = "external:" + arn;
                nodes[to] = new TopoNode(to, "external", arn[(arn.LastIndexOf(':') + 1)..], arn, arn);
            }
            edges.Add(new TopoEdge(from, to, kind));
        }
        foreach (var (from, keyRef) in pendingKey)
        {
            var id = byArn.GetValueOrDefault(keyRef) ?? byArn.GetValueOrDefault(keyRef[(keyRef.LastIndexOf('/') + 1)..]);
            if (id is not null) edges.Add(new TopoEdge(from, id, "encrypts"));
        }
        return new TopoGraph(nodes.Values.OrderBy(n => n.Service).ThenBy(n => n.Label, StringComparer.Ordinal).ToList(), edges.Distinct().ToList(), skipped);
    }

    /// <summary>Puts each service in its own column and its nodes one under another. Only services that have nodes get a column.</summary>
    public static (List<Placed> Nodes, double Width, double Height) Layout(TopoGraph graph, ISet<string>? hidden = null)
    {
        var placed = new List<Placed>();
        var x = Margin; var tallest = 0.0;
        foreach (var service in Services)
        {
            if (hidden?.Contains(service) == true) continue;
            var column = graph.Nodes.Where(n => n.Service == service).ToList();
            if (column.Count == 0) continue;
            var y = Margin + HeaderHeight;
            foreach (var n in column) { placed.Add(new Placed(n, x, y)); y += NodeHeight + RowGap; }
            tallest = Math.Max(tallest, y);
            x += NodeWidth + ColumnGap;
        }
        return (placed, Math.Max(x - ColumnGap + Margin, 400), Math.Max(tallest + Margin, 240));
    }

    /// <summary>The control-channel service names that count as a service node's service.</summary>
    public static string ServiceOf(string requestService) => requestService switch { "sts" => "iam", "logs" => "logs", var s => s };
}
