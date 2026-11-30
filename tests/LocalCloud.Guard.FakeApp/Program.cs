using LocalCloud.Client.Guard;

// A disposable stand-in for the desktop app. It uses the same shared code the real app uses:
// announce itself, beat, mark a clean exit, write crash reports, and keep a guard alive.
string state = "", counter = "", config = "", guardExe = "";
int crashAfter = -1, crashTimes = int.MaxValue, hangAfter = -1, cleanAfter = -1;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--state": state = args[++i]; break;
        case "--counter": counter = args[++i]; break;
        case "--crash-after": crashAfter = int.Parse(args[++i]); break;
        case "--crash-times": crashTimes = int.Parse(args[++i]); break;
        case "--hang-after": hangAfter = int.Parse(args[++i]); break;
        case "--clean-exit-after": cleanAfter = int.Parse(args[++i]); break;
        case "--config": config = args[++i]; break;
        case "--guard-exe": guardExe = args[++i]; break;
    }
}

var files = new GuardFiles(state);
var self = ProcessIdentity.Self()!;
var run = 1;
if (counter.Length > 0)
{
    if (File.Exists(counter)) run = int.Parse(File.ReadAllText(counter)) + 1;
    File.WriteAllText(counter, run.ToString());
}

AppDomain.CurrentDomain.UnhandledException += (_, e) =>
{
    if (e.ExceptionObject is Exception ex) CrashReport.From(ex, "test", "AppDomain").Save(files);
};

files.AnnounceApp(self);
var started = Environment.TickCount64;
var crashes = crashAfter >= 0 && run <= crashTimes;
GuardConfig? cfg = config.Length > 0 ? GuardFiles.ReadJson<GuardConfig>(config) : null;
var lastEnsure = DateTime.MinValue;
while (true)
{
    var age = Environment.TickCount64 - started;
    if (hangAfter >= 0 && age >= hangAfter) Thread.Sleep(Timeout.Infinite);
    if (cleanAfter >= 0 && age >= cleanAfter) { files.MarkCleanExit(self, "test"); return 0; }
    if (crashes && age >= crashAfter) throw new InvalidOperationException("The disposable app crashed on purpose.");
    files.BeatNow(self);
    if (cfg is not null && guardExe.Length > 0 && DateTime.UtcNow - lastEnsure > TimeSpan.FromSeconds(1)) { GuardLauncher.Ensure(files, cfg, guardExe); lastEnsure = DateTime.UtcNow; }
    Thread.Sleep(200);
}
