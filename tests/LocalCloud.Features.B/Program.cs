using LocalCloud.Desktop.Features.Checks;

// Plain checks for the account-level features. Exit code 1 when any check fails.
var c = new Checker();
NotificationChecks.Run(c);
return c.Finish();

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
            try { Directory.Delete(Scratch, true); } catch (IOException) { }
            Console.WriteLine(_failures == 0 ? "all checks passed" : _failures + " checks failed");
            return _failures == 0 ? 0 : 1;
        }
    }
}
