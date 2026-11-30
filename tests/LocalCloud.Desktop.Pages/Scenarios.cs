namespace LocalCloud.Desktop.PageChecks;

/// <summary>What the UI smoke run does on each page: open details, walk tabs, open wizards, switch sections, and take a PNG at each stop.</summary>
internal static class Scenarios
{
    public static readonly IReadOnlyList<Scenario> All =
    [
        new("sqs", s =>
        {
            s.Expect("orders", "the seeded queue is listed"); s.Shot("list");
            s.Click("orders"); s.Wait(); s.Shot("details");
            foreach (var tab in new[] { s.L("sqs.tab.policy"), s.L("sqs.tab.redrive"), s.L("sqs.tab.encryption"), s.L("sqs.tab.tags"), s.L("sqs.tab.monitoring") }) { s.Click(tab, false); s.Wait(500); }
            s.Shot("monitoring");
            s.Click(s.L("sqs.tab.tags"), false); s.Wait(900); s.Shot("tags");
            s.Click(s.L("sqs.create")); s.Wait(); s.Shot("wizard-1");
            s.Type(s.L("sqs.w.name"), "new-queue"); s.Click(s.L("wiz.next")); s.Wait(); s.Shot("wizard-2");
            s.Click(s.L("wiz.next")); s.Wait(); s.Click(s.L("sqs.w.accessAdv"), false); s.Wait(); s.Shot("wizard-3");
            s.Click(s.L("wiz.next")); s.Wait(); s.Shot("wizard-4");
            s.Click(s.L("wiz.cancel"));
            s.Nav("messages"); s.Expect(s.L("sqs.m.send"), "the send card"); s.Type(s.L("sqs.m.body"), "hello from the console"); s.Click(s.L("sqs.m.sendBtn"), false); s.Wait(); s.Click(s.L("sqs.m.poll"), false); s.Wait(900); s.Shot("messages");
            s.Nav("moves"); s.Wait(); s.Shot("moves");
        }),
        new("sns", s =>
        {
            s.Expect("order-events", "the seeded topic is listed"); s.Shot("list");
            s.Click("order-events"); s.Wait(); s.Shot("details");
            s.Click(s.L("sns.tab.subscriptions"), false); s.Wait(900); s.Shot("subscriptions");
            s.Click(s.L("sns.s.add"), false); s.Wait(); s.Shot("subscribe"); s.Click(s.L("wiz.cancel"));
            s.Click(s.L("sns.tab.policy"), false); s.Wait(600); s.Shot("policy");
            s.Click(s.L("sns.tab.delivery"), false); s.Wait(1500); s.Shot("delivery");
            s.Click(s.L("sns.tab.tags"), false); s.Wait(900); s.Shot("tags");
            s.Click(s.L("sns.create")); s.Wait(); s.Shot("wizard-1");
            s.Type(s.L("sns.w.name"), "new-topic"); s.Click(s.L("wiz.next")); s.Wait(); s.Shot("wizard-2");
            s.Click(s.L("wiz.next")); s.Wait(); s.Click(s.L("sns.w.accessAdv"), false); s.Wait(); s.Shot("wizard-3");
            s.Click(s.L("wiz.next")); s.Wait(); s.Shot("wizard-4"); s.Click(s.L("wiz.cancel"));
            s.Nav("subscriptions"); s.Wait(1200); s.Shot("all-subscriptions"); s.Click("shipping-events", false); s.Wait(1500); s.Shot("subscription-details"); s.Click(s.L("sns.s.edit"), false); s.Wait(1800); s.Shot("filter-editor"); s.Click(s.L("wiz.cancel"), false);
            s.Nav("publish"); s.Expect(s.L("sns.p.card"), "the publish card"); s.Type(s.L("sns.p.message"), "{\"order\":4}"); s.Click(s.L("sns.p.send"), false); s.Wait(900); s.Shot("publish");
            s.Nav("filters"); s.Wait(1200); s.Shot("filters");
        }),
        new("dynamodb", s =>
        {
            s.Expect("orders", "the seeded table is listed"); s.Shot("list");
            s.Click("orders"); s.Wait(); s.Shot("overview");
            foreach (var tab in new[] { "ddb.tab.indexes", "ddb.tab.streams", "ddb.tab.ttl", "ddb.tab.tags" }) { s.Click(s.L(tab), false); s.Wait(900); s.Shot(tab.Split('.')[^1]); }
            s.Click(s.L("ddb.create")); s.Wait(); s.Type(s.L("ddb.col.name"), "inventory"); s.Type(s.L("ddb.col.pk"), "sku"); s.Shot("wizard-1");
            s.Click(s.L("wiz.next")); s.Wait(); s.Shot("wizard-2"); s.Click(s.L("wiz.next")); s.Wait(); s.Click(s.L("ddb.addGsi"), false); s.Wait(); s.Shot("wizard-3");
            s.Click(s.L("wiz.next")); s.Wait(); s.Shot("wizard-4"); s.Click(s.L("wiz.cancel"));
            s.Nav("items"); s.Expect(s.L("ddb.items.run"), "the explorer form"); s.Shot("explorer");
            s.Type(s.L("ddb.items.pkValue", "customer"), "cust-0002"); s.Click(s.L("ddb.items.run")); s.Wait(1200); s.Shot("results");
            s.Click(s.L("ddb.items.addFilter")); s.Type(s.L("ddb.items.fAttr"), "state"); s.Type(s.L("ddb.items.fValue"), "paid"); s.Click(s.L("ddb.items.showExpression")); s.Wait(); s.Shot("expression"); s.Click(s.L("super.close"));
            s.Click(s.L("ddb.items.run")); s.Wait(1200); s.Click("cust-0002"); s.Wait(); s.Shot("inspect");
            s.Click(s.L("kit.edit"), false); s.Wait(); s.Shot("editor"); s.Click(s.L("wiz.cancel"), false);
        }),
        new("kms", s =>
        {
            s.Expect("alias/orders", "the seeded key is listed"); s.Shot("list");
            s.Click("alias/orders"); s.Wait(); s.Shot("general");
            foreach (var tab in new[] { "kms.tab.policy", "kms.tab.aliases", "kms.tab.rotation", "kms.tab.grants", "kms.tab.tags" }) { s.Click(s.L(tab), false); s.Wait(900); s.Shot(tab.Split('.')[^1]); }
            s.Click(s.L("kms.create")); s.Wait(); s.Shot("wizard-1");
            s.Click(s.L("kms.w.asymmetric"), false); s.Wait(); s.Shot("wizard-1b"); s.Click(s.L("wiz.next")); s.Wait(); s.Click(s.L("wiz.next")); s.Wait(); s.Click(s.L("wiz.next")); s.Wait(); s.Shot("wizard-4"); s.Click(s.L("wiz.cancel"));
            s.Nav("aliases"); s.Expect("alias/orders", "the alias list"); s.Shot("alias-list");
            s.Nav("tools"); s.Wait(); s.Type(s.L("kms.tools.input"), "attack at dawn"); s.Click(s.L("kms.tools.run")); s.Wait(900); s.Shot("tools-encrypt");
            s.Click(s.L("kms.tools.sign")); s.Wait(); s.Shot("tools-sign");
        }),
        new("secrets", s =>
        {
            s.Expect("shop/db-password", "the seeded secret is listed"); s.Shot("list");
            s.Click("shop/db-password"); s.Wait(); s.Shot("general");
            s.Click(s.L("sec.act.reveal"), false); s.Wait(); s.Shot("reveal-ask");
            s.Click(s.L("rev.show", 30), false); s.Wait(600); s.Shot("reveal-shown"); s.Click(s.L("super.close"), false);
            foreach (var tab in new[] { "sec.tab.versions", "sec.tab.rotation", "sec.tab.policy", "sec.tab.tags" }) { s.Click(s.L(tab), false); s.Wait(1000); s.Shot(tab.Split('.')[^1]); }
            s.Click(s.L("sec.create")); s.Wait(); s.Type(s.L("sec.col.name"), "shop/new-secret"); s.Shot("wizard-1");
            s.Click(s.L("wiz.next")); s.Wait(); s.Type(s.L("sec.w.value"), "a value"); s.Shot("wizard-2");
            s.Click(s.L("wiz.next")); s.Wait(); s.Shot("wizard-3"); s.Click(s.L("wiz.cancel"));
            s.Nav("tools"); s.Wait(); s.Click(s.L("sec.tool.run")); s.Wait(900); s.Shot("password");
        }),
        new("parameters", s =>
        {
            s.Expect("/shop/prod/color", "the seeded parameter is listed"); s.Shot("list");
            s.Click("/shop/prod/color"); s.Wait(); s.Shot("general");
            s.Click(s.L("par.act.reveal"), false); s.Wait(); s.Click(s.L("rev.show", 30), false); s.Wait(600); s.Shot("reveal"); s.Click(s.L("super.close"), false);
            foreach (var tab in new[] { "par.tab.versions", "par.tab.policies", "par.tab.tags" }) { s.Click(s.L(tab), false); s.Wait(1000); s.Shot(tab.Split('.')[^1]); }
            s.Click(s.L("par.create")); s.Wait(); s.Type(s.L("par.col.name"), "/shop/prod/new"); s.Shot("wizard-1");
            s.Click(s.L("wiz.next")); s.Wait(); s.Type(s.L("par.w.value"), "a value"); s.Shot("wizard-2");
            s.Click(s.L("wiz.next")); s.Wait(); s.Shot("wizard-3"); s.Click(s.L("wiz.cancel"));
            s.Nav("tree"); s.Wait(); s.Type(s.L("par.tree.path"), "/shop"); s.Click(s.L("par.tree.run")); s.Wait(1200); s.Shot("tree");
        }),
        new("iam", s =>
        {
            s.Expect("alice", "the seeded user is listed"); s.Shot("users");
            s.Click("alice"); s.Wait(); s.Shot("user-summary");
            foreach (var tab in new[] { "iam.tab.permissions", "iam.tab.groups", "iam.tab.keys" }) { s.Click(s.L(tab), false); s.Wait(1200); s.Shot(tab.Split('.')[^1]); }
            s.Click(s.L("iam.keys.create"), false); s.Wait(900); s.Shot("secret"); s.Click(s.L("super.close"), false);
            s.Click(s.L("iam.create.users")); s.Wait(1200); s.Type(s.L("iam.col.name"), "carol"); s.Shot("wizard-1"); s.Click(s.L("wiz.next")); s.Wait(); s.Shot("wizard-2"); s.Click(s.L("wiz.next")); s.Wait(); s.Shot("wizard-3"); s.Click(s.L("wiz.cancel"));
            s.Nav("groups"); s.Expect("admins", "groups"); s.Click("admins"); s.Wait(); s.Click(s.L("iam.tab.members"), false); s.Wait(1000); s.Shot("group");
            s.Nav("roles"); s.Expect("deployer", "roles"); s.Click("deployer"); s.Wait(); s.Click(s.L("iam.tab.trust"), false); s.Wait(1000); s.Shot("role-trust");
            s.Nav("policies"); s.Expect("s3-reader", "policies"); s.Click("s3-reader"); s.Wait(1200); s.Shot("policy"); s.Click(s.L("iam.tab.versions"), false); s.Wait(1000); s.Shot("versions");
            s.Click(s.L("iam.create.policies")); s.Wait(); s.Type(s.L("iam.col.name"), "new-policy"); s.Click(s.L("wiz.next")); s.Wait(); s.Shot("policy-wizard"); s.Click(s.L("wiz.cancel"));
            s.Nav("profiles"); s.Expect("deploy-profile", "profiles"); s.Click("deploy-profile"); s.Wait(1000); s.Shot("profile");
        }),
        new("simulator", s =>
        {
            s.Expect(s.L("sim.run"), "the form"); s.Shot("form");
            s.Click(s.L("sim.run")); s.Wait(1500); s.ScrollEnd(); s.Shot("trace");
        }),
        new("logs", s =>
        {
            s.Expect("/app/orders", "the seeded group is listed"); s.Shot("groups");
            s.Click("/app/orders"); s.Wait(); s.Shot("details");
            foreach (var tab in new[] { "logs.tab.streams", "logs.tab.metric", "logs.tab.subscription" }) { s.Click(s.L(tab), false); s.Wait(1000); s.Shot(tab.Split('.')[^1]); }
            s.Click(s.L("logs.create")); s.Wait(); s.Shot("create"); s.Click(s.L("wiz.cancel"));
            s.Nav("events"); s.Wait(1500); s.Shot("events"); s.Type(s.L("logs.filter.pattern"), "ERROR"); s.Click(s.L("logs.events.run")); s.Wait(1200); s.Shot("events-filtered");
            s.Nav("insights"); s.Wait(); s.Type(s.L("logs.insights.query"), "stats count(*) as events by @logStream"); s.Click(s.L("logs.insights.run")); s.Wait(1500); s.ScrollEnd(); s.Shot("insights");
        }),
        new("s3", s =>
        {
            s.Expect("orders-data", "the seeded bucket is listed"); s.Shot("buckets");
            s.Click("orders-data"); s.Wait(); s.Shot("bucket-details");
            s.Click(s.L("s3.create")); s.Wait(); s.Type(s.L("s3.col.name"), "new-bucket"); s.Shot("wizard-1"); s.Click(s.L("wiz.next")); s.Wait(); s.Shot("wizard-2"); s.Click(s.L("wiz.next")); s.Wait(); s.Shot("wizard-3"); s.Click(s.L("wiz.cancel"));
            s.Click(s.L("s3.act.open"), false); s.Wait(1500); s.Shot("objects");
            s.Click("reports"); s.Wait(1500); s.Shot("folder");
            s.Click("summary.json"); s.Wait(1500); s.Shot("preview");
            var file = Path.Combine(Path.GetTempPath(), "mlc-upload-" + Guid.NewGuid().ToString("N") + ".txt"); File.WriteAllText(file, new string('x', 5000));
            ((LocalCloud.Desktop.Pages.S3.S3Page)s.Page).Enqueue([(file, "reports/uploaded.txt")]); s.Wait(1800); s.Shot("uploaded");
            s.Nav("b.versions"); s.Wait(1200); s.Shot("versions");
            s.Nav("b.properties"); s.Wait(1500); s.Shot("properties");
            s.Nav("b.permissions"); s.Wait(1500); s.Shot("permissions");
            s.Nav("b.management"); s.Wait(1500); s.Shot("management");
        }),
        new("cloudwatch", s =>
        {
            s.Expect("Latency", "the seeded metrics are listed"); s.Shot("metrics");
            s.Click("Orders"); s.Wait(1800); s.Shot("chart");
            s.Type(s.L("cw.expression"), "m1 * 2"); s.Click(s.L("cw.expression.apply")); s.Wait(1500); s.Shot("math");
            s.Nav("alarms"); s.Wait(1500); s.Shot("alarms");
            s.Click("latency-high"); s.Wait(2000); s.Shot("alarm-details");
            s.Click(s.L("cw.tab.history"), false); s.Wait(1200); s.Shot("alarm-history");
            s.Click(s.L("cw.tab.actions"), false); s.Wait(600); s.Shot("alarm-actions");
            s.Click(s.L("cw.alarm.create")); s.Wait(); s.Shot("wizard-1"); s.Click(s.L("wiz.next"), false); s.Wait(); s.Shot("wizard-2"); s.Click(s.L("wiz.cancel"), false);
            s.Click(s.L("cw.composite.create")); s.Wait(); s.Shot("composite"); s.Click(s.L("wiz.cancel"), false);
            s.Nav("dashboards"); s.Wait(1500); s.Shot("dashboards");
            s.Click("shop"); s.Wait(2500); s.Shot("dashboard-preview");
            s.Click(s.L("cw.dash.source"), false); s.Wait(900); s.Shot("dashboard-source");
        }),
        new("eventbridge", s =>
        {
            s.Expect("heartbeat", "the seeded rules are listed"); s.Shot("rules");
            s.Nav("buses"); s.Wait(1200); s.Shot("buses");
            s.Click("orders"); s.Wait(); s.Shot("bus-details");
            s.Nav("rules"); s.Wait(1200); s.Shot("rules-default");
            s.Click("heartbeat"); s.Wait(1500); s.Shot("rule-schedule");
            s.Click(s.L("ev.rule.create")); s.Wait(1500); s.Shot("create-rule"); s.Click(s.L("wiz.cancel"), false);
            s.Nav("schedules"); s.Wait(1500); s.Shot("schedules");
            s.Click("nightly-report"); s.Wait(); s.Shot("schedule-runs");
            s.Click(s.L("ev.schedule.create")); s.Wait(); s.Shot("create-schedule"); s.Click(s.L("wiz.cancel"), false);
            s.Nav("lab"); s.Wait(2200); s.Shot("lab-match");
            s.Type(s.L("ev.lab.pattern"), "{\"detail\":{\"state\":[\"Open\"]}}"); s.Wait(1600); s.Shot("lab-nomatch");
            s.Type(s.L("ev.lab.pattern"), "{\"source\":\"broken\"}"); s.Wait(1600); s.Shot("lab-invalid");
            s.Nav("archives"); s.Wait(1500); s.Shot("archives");
            s.Click("orders-log"); s.Wait(); s.Shot("archive-details");
            s.Nav("replays"); s.Wait(1500); s.Shot("replays");
        }),
        new("topology", s =>
        {
            s.Wait(2500); s.Shot("map");
            s.Click("SQS: orders"); s.Wait(); s.Shot("selected");
            s.Click("125%", false); s.Wait(); s.Shot("zoomed");
        }),
    ];
}
