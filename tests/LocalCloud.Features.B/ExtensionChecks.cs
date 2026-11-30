using System.Text.Json.Nodes;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features.Checks;

public static class ExtensionChecks
{
    private sealed class FakeHost : IExtensionHostApi
    {
        public readonly List<string> Notices = [], Commands = [], Logs = [];
        public void Notify(string id, string text, string kind) { lock (Notices) Notices.Add(id + "|" + kind + "|" + text); }
        public string? ReadSetting(string key) => key == "ext.share.color" ? "teal" : null;
        public void AddCommand(string id, string cid, string title) { lock (Commands) Commands.Add(id + "." + cid + "|" + title); }
        public void Log(string id, string line) { lock (Logs) Logs.Add(line); }
    }

    private const string Manifest = "{\"id\":\"sample.echo\",\"name\":\"Sample echo\",\"version\":\"1.0.0\",\"description\":\"Says hello\",\"entry\":\"run.ps1\",\"permissions\":[\"notifications.post\",\"palette.add\"]}";

    public static void Run(Checker c)
    {
        var dir = Path.Combine(c.Scratch, "ext-src"); Directory.CreateDirectory(dir);
        c.Check("manifest: a valid manifest parses", ManifestRules.Parse(Manifest, dir).Manifest is { Id: "sample.echo", Version: "1.0.0" } m && m.Permissions.Count == 2);
        c.Check("manifest: bad id, version and name are refused", ManifestRules.Parse(Manifest.Replace("sample.echo", "Bad Id"), dir).Error == "id" && ManifestRules.Parse(Manifest.Replace("1.0.0", "v1"), dir).Error == "version" && ManifestRules.Parse(Manifest.Replace("Sample echo", ""), dir).Error == "name");
        c.Check("manifest: an entry cannot leave its folder or be absolute", ManifestRules.Parse(Manifest.Replace("run.ps1", "../evil.exe"), dir).Error == "entry" && ManifestRules.Parse(Manifest.Replace("run.ps1", "C:\\\\Windows\\\\system32\\\\cmd.exe"), dir).Error == "entry");
        c.Check("manifest: unknown or repeated permissions and unknown fields are refused", ManifestRules.Parse(Manifest.Replace("palette.add", "disk.write"), dir).Error == "permissions" && ManifestRules.Parse(Manifest.Replace("\"palette.add\"", "\"notifications.post\""), dir).Error == "permissions" && ManifestRules.Parse(Manifest.Replace("\"entry\"", "\"autorun\":true,\"entry\""), dir).Error == "unknown-field");
        c.Check("manifest: bad JSON and oversize are refused", ManifestRules.Parse("{", dir).Error == "json" && ManifestRules.Parse(new string(' ', ManifestRules.MaxBytes + 1), dir).Error == "too-large");
        c.Check("manifest: scripts run through their interpreter, never a shell", ManifestRules.Launch(Path.Combine(dir, "run.ps1"), []).Program == "powershell.exe" && ManifestRules.Launch(Path.Combine(dir, "x.exe"), ["a"]).Program.EndsWith("x.exe"));

        // The protocol, with a fake host.
        var host = new FakeHost();
        string? Call(string method, JsonObject? p, params string[] granted) => RpcRouter.Handle(RpcRouter.Request(7, method, p), "sample.echo", granted, host);
        var notify = new JsonObject { ["text"] = "hello", ["kind"] = "info" };
        c.Check("rpc: without the permission a method is refused with an error and does nothing", Call("host.notify", notify)!.Contains("-32001") && host.Notices.Count == 0);
        c.Check("rpc: with the permission it runs once and answers ok", Call("host.notify", notify, ExtensionPermissions.Notify)!.Contains("\"ok\":true") && host.Notices.Count == 1 && host.Notices[0] == "sample.echo|info|hello");
        c.Check("rpc: a bad kind or text is refused", Call("host.notify", new JsonObject { ["text"] = "x", ["kind"] = "loud" }, ExtensionPermissions.Notify)!.Contains("-32602") && Call("host.notify", new JsonObject { ["text"] = new string('x', 400) }, ExtensionPermissions.Notify)!.Contains("-32602"));
        c.Check("rpc: only ext.share. settings can be read", Call("host.getSetting", new JsonObject { ["key"] = "ext.share.color" }, ExtensionPermissions.ReadSettings)!.Contains("teal") && Call("host.getSetting", new JsonObject { ["key"] = "lang" }, ExtensionPermissions.ReadSettings)!.Contains("-32001") && Call("host.getSetting", new JsonObject { ["key"] = "ext.share.color" })!.Contains("-32001"));
        c.Check("rpc: a command needs a valid id and title and the permission", Call("host.addCommand", new JsonObject { ["id"] = "go", ["title"] = "Go" }, ExtensionPermissions.AddCommands)!.Contains("ok") && host.Commands.Count == 1 && Call("host.addCommand", new JsonObject { ["id"] = "Bad Id", ["title"] = "x" }, ExtensionPermissions.AddCommands)!.Contains("-32602") && Call("host.addCommand", new JsonObject { ["id"] = "go", ["title"] = "Go" })!.Contains("-32001"));
        c.Check("rpc: an unknown method is not found", Call("host.deleteEverything", null, ExtensionPermissions.All)!.Contains("-32601"));
        c.Check("rpc: garbage, a missing version and an oversize line get an error", RpcRouter.Handle("not json", "x", [], host)!.Contains("-32700") && RpcRouter.Handle("{\"id\":1,\"method\":\"host.notify\"}", "x", [], host)!.Contains("-32600") && RpcRouter.Handle(new string('x', RpcRouter.MaxLine + 1), "x", [], host)!.Contains("-32600"));
        c.Check("rpc: a notification without an id never gets a reply, and a response is ignored", RpcRouter.Handle("{\"jsonrpc\":\"2.0\",\"method\":\"host.notify\",\"params\":{\"text\":\"n\"}}", "x", [ExtensionPermissions.Notify], host) is null && RpcRouter.Handle("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{}}", "x", [], host) is null);

        // End to end with a real child process.
        File.WriteAllText(Path.Combine(dir, "extension.json"), Manifest);
        File.WriteAllText(Path.Combine(dir, "run.ps1"), """
            $ErrorActionPreference = 'Stop'
            while (($line = [Console]::In.ReadLine()) -ne $null) {
              $m = $line | ConvertFrom-Json
              if ($m.method -eq 'ext.initialize') {
                [Console]::Out.WriteLine('{"jsonrpc":"2.0","id":' + $m.id + ',"result":{"ok":true}}')
                [Console]::Out.WriteLine('{"jsonrpc":"2.0","id":100,"method":"host.notify","params":{"text":"hello from the extension","kind":"info"}}')
                [Console]::Out.WriteLine('{"jsonrpc":"2.0","id":101,"method":"host.addCommand","params":{"id":"wave","title":"Wave hello"}}')
                [Console]::Out.Flush()
              }
              if ($m.method -eq 'ext.shutdown') { break }
            }
            """);
        FeaturePaths.Override = Path.Combine(c.Scratch, "profile"); Directory.CreateDirectory(FeaturePaths.Override);
        c.Check("extensions: installing copies a valid folder and it is off by default", ExtensionsFeature.Install(dir) is null && ExtensionsFeature.Installed().Any(x => x.Manifest.Id == "sample.echo") && !ExtensionsFeature.IsEnabled(new Settings(FeaturePaths.Override), "sample.echo"));
        c.Check("extensions: installing the same id twice is refused", ExtensionsFeature.Install(dir) == "exists");
        var (manifest, folder) = ExtensionsFeature.Installed().First(x => x.Manifest.Id == "sample.echo");

        var granted = new FakeHost();
        using (var allowed = new RunningExtension(manifest, folder, [ExtensionPermissions.Notify, ExtensionPermissions.AddCommands], granted))
        {
            var started = allowed.Start();
            var waited = SpinWait(() => { lock (granted.Notices) lock (granted.Commands) return granted.Notices.Count > 0 && granted.Commands.Count > 0; }, 25);
            c.Check("extensions: a real process starts, speaks JSON-RPC over stdio and its permitted calls reach the host", started && waited && granted.Notices[0] == "sample.echo|info|hello from the extension" && granted.Commands[0].StartsWith("sample.echo.wave|Wave hello"));
            allowed.Stop();
            c.Check("extensions: stopping ends the process", allowed.State == ExtensionState.Stopped);
        }
        var denied = new FakeHost();
        using (var none = new RunningExtension(manifest, folder, [], denied))
        {
            none.Start(); SpinWait(() => false, 6);
            c.Check("extensions: with no permissions granted the same extension changes nothing in the host", denied.Notices.Count == 0 && denied.Commands.Count == 0);
        }
        var missing = new RunningExtension(manifest with { Entry = "nope.exe" }, folder, [], new FakeHost());
        c.Check("extensions: a missing entry fails cleanly with a reason", !missing.Start() && missing.State == ExtensionState.Failed && missing.LastError is not null);
        c.Check("extensions: removal deletes the copy", ExtensionsFeature.Remove(new Settings(FeaturePaths.Override), "sample.echo") && !ExtensionsFeature.Installed().Any());
        FeaturePaths.Override = null;
    }

    private static bool SpinWait(Func<bool> done, int seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end) { if (done()) return true; Thread.Sleep(100); }
        return done();
    }
}
