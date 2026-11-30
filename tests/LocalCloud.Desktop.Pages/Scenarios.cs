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
    ];
}
