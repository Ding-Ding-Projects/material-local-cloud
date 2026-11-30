using System.Net;
using System.Text;

namespace LocalCloud.Desktop.Features.Checks;

public static class MinecraftChecks
{
    public static void Run(Checker c)
    {
        var text = "# Minecraft server properties\nserver-port=25565\nmotd=Hello there\nunknown-key=keep me\n\npvp=true\n";
        var p = new PropertiesFile(text);
        c.Check("properties: values are read", p.Get("server-port") == "25565" && p.Get("motd") == "Hello there" && p.Get("missing") is null);
        p.Set("server-port", "25570"); p.Set("brand-new", "1");
        var written = p.ToString();
        c.Check("properties: comments, blank lines and unknown keys survive a save", written.Contains("# Minecraft server properties") && written.Contains("unknown-key=keep me") && written.Contains("\n\n") && written.Contains("server-port=25570") && written.Contains("brand-new=1"));
        var rules = PropertyRules.Common.ToDictionary(r => r.Key);
        c.Check("properties: ports, counts, choices, booleans and text are each validated", PropertyRules.Check(rules["server-port"], "80") == "range" && PropertyRules.Check(rules["server-port"], "abc") == "number" && PropertyRules.Check(rules["server-port"], "25565") is null && PropertyRules.Check(rules["difficulty"], "nightmare") == "choice" && PropertyRules.Check(rules["pvp"], "yes") == "bool" && PropertyRules.Check(rules["motd"], "ok") is null && PropertyRules.Check(rules["motd"], new string('x', 300)) == "text");
        c.Check("properties: every default passes its own rule", PropertyRules.Common.All(r => PropertyRules.Check(r, r.Default) is null));

        var list = "{\"versions\":[{\"id\":\"1.21\",\"type\":\"release\",\"url\":\"https://piston-meta.mojang.com/v1/packages/a/1.21.json\"},{\"id\":\"evil\",\"type\":\"release\",\"url\":\"https://example.invalid/x.json\"},{\"id\":\"http\",\"type\":\"release\",\"url\":\"http://piston-meta.mojang.com/x.json\"}]}";
        c.Check("versions: only https links on the official host are kept", VersionManifest.ParseList(list).Select(v => v.Id).SequenceEqual(["1.21"]));
        var sha = new string('a', 40);
        c.Check("versions: the server download needs an official host and a real SHA-1", VersionManifest.ParseServer("{\"downloads\":{\"server\":{\"url\":\"https://piston-data.mojang.com/v1/objects/x/server.jar\",\"sha1\":\"" + sha + "\",\"size\":10}}}") is { Sha1: var h } && h == sha && VersionManifest.ParseServer("{\"downloads\":{\"server\":{\"url\":\"https://evil.invalid/s.jar\",\"sha1\":\"" + sha + "\"}}}") is null && VersionManifest.ParseServer("{\"downloads\":{\"server\":{\"url\":\"https://piston-data.mojang.com/s.jar\",\"sha1\":\"nothex\"}}}") is null && VersionManifest.ParseServer("{\"downloads\":{}}") is null && VersionManifest.ParseList("nonsense").Count == 0);

        c.Check("launch: memory is bounded and the command is a program with arguments", LaunchRules.MemoryProblem(256) is not null && LaunchRules.MemoryProblem(2048) is null && LaunchRules.Command("java", 4096, "server.jar") is { Program: "java" } cmd && cmd.Args.SequenceEqual(["-Xms1024M", "-Xmx4096M", "-jar", "server.jar", "nogui"]));
        c.Check("launch: server names are safe folder names", LaunchRules.ValidName("survival-1") && !LaunchRules.ValidName("../x") && !LaunchRules.ValidName("a b") && !LaunchRules.ValidName(""));
        c.Check("launch: the Java version is read from its banner", LaunchRules.ParseJavaVersion("openjdk version \"21.0.4\" 2024-07-16").Version == "21.0.4" && LaunchRules.ParseJavaVersion("no java here").Version is null);

        // Files, the jar hash and the EULA.
        FeaturePaths.Override = Path.Combine(c.Scratch, "mcprofile"); Directory.CreateDirectory(FeaturePaths.Override);
        c.Check("server: a bad or duplicate name is refused, a good one creates a folder", MinecraftFeature.Create("../x") == "name" && MinecraftFeature.Create("s1") is null && MinecraftFeature.Create("s1") == "exists" && MinecraftFeature.Servers().SequenceEqual(["s1"]));
        var jar = Path.Combine(c.Scratch, "fake.jar"); File.WriteAllBytes(jar, Encoding.ASCII.GetBytes("pretend jar"));
        var (err, jarSha) = MinecraftFeature.AddJar("s1", jar);
        c.Check("server: a jar is added with its SHA-1 recorded, a non-jar is refused", err is null && MinecraftFeature.JarHash("s1") == jarSha && jarSha == FileHash.Sha1(jar) && MinecraftFeature.AddJar("s1", Path.Combine(c.Scratch, "x.txt")).Error == "jar");
        c.Check("server: the EULA is written only when accepted and can be taken back", !MinecraftFeature.EulaAccepted("s1") && MinecraftFeature.AcceptEula("s1", true) && MinecraftFeature.EulaAccepted("s1") && !MinecraftFeature.AcceptEula("s1", false) && !MinecraftFeature.EulaAccepted("s1"));

        // Download with hash check against a local listener (the official host list is only for the real manifest).
        var bytes = Encoding.ASCII.GetBytes("a downloaded server jar");
        var port = 49600 + Random.Shared.Next(300);
        using var listener = new HttpListener(); listener.Prefixes.Add($"http://127.0.0.1:{port}/"); listener.Start();
        var serving = Task.Run(() => { for (var i = 0; i < 2; i++) { var ctx = listener.GetContext(); ctx.Response.OutputStream.Write(bytes); ctx.Response.Close(); } });
        var good = new ServerDownload($"http://127.0.0.1:{port}/server.jar", Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes)).ToLowerInvariant(), bytes.Length);
        c.Check("download: a jar whose hash matches is kept", MinecraftFeature.DownloadAsync("s1", good, null, CancellationToken.None).GetAwaiter().GetResult() is null && FileHash.Sha1(Path.Combine(MinecraftFeature.Folder("s1"), "server.jar")) == good.Sha1);
        var before = FileHash.Sha1(Path.Combine(MinecraftFeature.Folder("s1"), "server.jar"));
        c.Check("download: a jar whose hash differs is discarded and the old jar stays", MinecraftFeature.DownloadAsync("s1", good with { Sha1 = new string('0', 40) }, null, CancellationToken.None).GetAwaiter().GetResult() == "hash" && FileHash.Sha1(Path.Combine(MinecraftFeature.Folder("s1"), "server.jar")) == before && !File.Exists(Path.Combine(MinecraftFeature.Folder("s1"), "server.jar.part")));
        listener.Stop();

        // Backups: make, verify, restore without deleting, tamper detection.
        var folder = MinecraftFeature.Folder("s1"); var world = Path.Combine(folder, "world"); Directory.CreateDirectory(Path.Combine(world, "region"));
        File.WriteAllText(Path.Combine(world, "level.dat"), "level one"); File.WriteAllText(Path.Combine(world, "region", "r.0.0.mca"), "chunks");
        c.Check("backup: no world means a clear error", Throws(() => WorldBackups.Make(Path.Combine(c.Scratch, "empty"))));
        var zip = WorldBackups.Make(folder, now: new DateTime(2026, 11, 30, 10, 0, 0));
        var backup = WorldBackups.List(folder).Single();
        c.Check("backup: a zip is made with a recorded hash that verifies", File.Exists(zip) && backup.Sha256.Length == 64 && WorldBackups.Verify(backup));
        File.WriteAllText(Path.Combine(world, "level.dat"), "level two");
        var moved = WorldBackups.Restore(folder, backup, now: new DateTime(2026, 11, 30, 11, 0, 0));
        c.Check("backup: restore brings the old world back and moves the current one aside, never deleting it", File.ReadAllText(Path.Combine(world, "level.dat")) == "level one" && moved is not null && File.ReadAllText(Path.Combine(moved, "level.dat")) == "level two");
        File.AppendAllText(zip, "tamper");
        c.Check("backup: a changed backup fails its hash and is refused", !WorldBackups.Verify(WorldBackups.List(folder).Single()) && Throws(() => WorldBackups.Restore(folder, WorldBackups.List(folder).Single())));
        c.Check("backup: delete removes the zip and its hash", WorldBackups.Delete(WorldBackups.List(folder).Single()) && WorldBackups.List(folder).Count == 0);

        // The process: a stand-in program that behaves like a console server.
        var script = Path.Combine(c.Scratch, "fake-server.ps1");
        File.WriteAllText(script, "[Console]::Out.WriteLine('Starting fake server'); [Console]::Out.WriteLine('Done (1.0s)! For help, type \"help\"'); [Console]::Out.Flush()\nwhile (($l = [Console]::In.ReadLine()) -ne $null) { if ($l -eq 'stop') { [Console]::Out.WriteLine('Stopping'); [Console]::Out.Flush(); break } ; [Console]::Out.WriteLine('echo: ' + $l); [Console]::Out.Flush() }\n");
        var proc = new GameServerProcess("fake");
        var started = proc.Start("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script], c.Scratch);
        c.Check("process: a started server reaches Running when it prints its ready line", started && Wait(() => proc.State == GameServerState.Running, 25));
        c.Check("process: a second start while running is refused", !proc.Start("powershell.exe", [], c.Scratch));
        c.Check("process: a command is sent and its reply appears in the console", proc.Send("say hello") && Wait(() => proc.Console.Any(l => l == "echo: say hello"), 10));
        c.Check("process: blank and multi-line commands are refused", !proc.Send("  ") && !proc.Send("a\nb"));
        proc.StopAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        c.Check("process: stop sends the game's own stop command and ends cleanly", proc.State == GameServerState.Stopped && proc.Console.Any(l => l == "Stopping"));
        var crashing = new GameServerProcess("crash");
        crashing.Start("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", "exit 3"], c.Scratch);
        c.Check("process: a non-zero exit is reported as stopped unexpectedly", Wait(() => crashing.State == GameServerState.Crashed, 15) && crashing.ExitCode == 3);
        var missing = new GameServerProcess("missing");
        c.Check("process: a missing program fails cleanly", !missing.Start(Path.Combine(c.Scratch, "no.exe"), [], c.Scratch) && missing.State == GameServerState.Crashed);
        c.Check("server: deleting removes the folder", MinecraftFeature.Remove("s1") && !Directory.Exists(MinecraftFeature.Folder("s1")));
        FeaturePaths.Override = null;
    }

    private static bool Throws(Action a) { try { a(); return false; } catch (Exception e) when (e is IOException or InvalidDataException or DirectoryNotFoundException) { return true; } }

    private static bool Wait(Func<bool> done, int seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end) { if (done()) return true; Thread.Sleep(100); }
        return done();
    }
}
