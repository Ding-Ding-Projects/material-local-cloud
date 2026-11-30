using System.Security.Cryptography;
using System.Text;
using LocalCloud.Client.Guard;
using LocalCloud.Guard;

// mlc-guard --state <folder>
// A small helper started by the app. No window, no service, no scheduled task, no startup entry, no listener.
string? state = null;
for (var i = 0; i < args.Length; i++) if (args[i] == "--state" && i + 1 < args.Length) state = Path.GetFullPath(args[++i]);
if (state is null) { Console.Error.WriteLine("Usage: mlc-guard --state <folder>"); return 2; }

var files = new GuardFiles(state);
var name = @"Local\mlc-guard-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(files.Folder.ToLowerInvariant())))[..24];
using var mutex = new Mutex(false, name);
bool owned;
try { owned = mutex.WaitOne(0); } catch (AbandonedMutexException) { owned = true; }
if (!owned) return 0; // another guard already watches this folder

var self = ProcessIdentity.Self();
if (self is not null) GuardFiles.WriteJson(files.GuardRecord, self);
try { return await new GuardRunner(files).RunAsync(CancellationToken.None); }
finally
{
    if (GuardFiles.ReadJson<ProcessIdentity>(files.GuardRecord)?.Pid == Environment.ProcessId) GuardFiles.Delete(files.GuardRecord);
    try { mutex.ReleaseMutex(); } catch (ApplicationException) { }
}
