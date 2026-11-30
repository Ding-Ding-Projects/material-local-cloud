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
    ];
}
