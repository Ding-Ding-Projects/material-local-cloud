using LocalCloud.Features.A;

// Plain checks for the features-A logic. Each group lives in its own file. Exit code 1 when any check fails.
var failures = 0;
void Check(string name, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name); if (!ok) failures++; }
var only = args.FirstOrDefault();
foreach (var (name, run) in Groups.All)
{
    if (only is not null && !name.Equals(only, StringComparison.OrdinalIgnoreCase)) continue;
    try { await run(Check); }
    catch (Exception e) { Check(name + " threw " + e.GetType().Name + ": " + e.Message, false); }
}
Console.WriteLine(failures == 0 ? "ALL PASSED" : failures + " FAILED");
return failures == 0 ? 0 : 1;
