using LocalCloud.Desktop.Features.Checks;

// Plain checks for the account-level features. Exit code 1 when any check fails.
var c = new Checker();
var code = 1;
var shots = Array.IndexOf(args, "--shots");
var thread = new Thread(() =>
{
    if (shots >= 0) { code = LocalCloud.Desktop.Features.Checks.Shots.Run(Path.GetFullPath(args[shots + 1])); return; }
    NotificationChecks.Run(c);
    PaletteChecks.Run(c);
    SoundChecks.Run(c);
    AdhdChecks.Run(c);
    SchoolChecks.Run(c);
    HistoryChecks.Run(c);
    LockChecks.Run(c);
    AuthenticatorChecks.Run(c);
    ScheduleChecks.Run(c);
    TourChecks.Run(c);
    AccessibilityChecks.Run(c);
    ProgressFormsChecks.Run(c);
    DimSumChecks.Run(c);
    ExtensionChecks.Run(c);
    ForgeChecks.Run(c);
    MinecraftChecks.Run(c);
    code = c.Finish();
});
thread.SetApartmentState(ApartmentState.STA);
thread.Start(); thread.Join();
return code;

namespace LocalCloud.Desktop.Features.Checks
{
    public sealed class Checker
    {
        private int _failures;
        public string Scratch { get; } = Path.Combine(Path.GetTempPath(), "mlc-features-b-" + Guid.NewGuid().ToString("N")[..8]);
        public Checker() { Directory.CreateDirectory(Scratch); }
        public void Check(string name, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name); if (!ok) _failures++; }
        public int Finish()
        {
            FolderMover.RemoveOld(Scratch);
            Console.WriteLine(_failures == 0 ? "all checks passed" : _failures + " checks failed");
            return _failures == 0 ? 0 : 1;
        }
    }
}
