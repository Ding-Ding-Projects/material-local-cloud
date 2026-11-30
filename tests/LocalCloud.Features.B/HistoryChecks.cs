using LocalCloud.Desktop.Pages.History;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features.Checks;

public static class HistoryChecks
{
    public static void Run(Checker c)
    {
        var root = Path.Combine(c.Scratch, "profile");
        var s = new Settings(root);
        s.Set("lang", "en"); s.Set("funny", 1);
        File.WriteAllText(Path.Combine(root, "wording.bin"), "SECRET-BYTES");
        Directory.CreateDirectory(Path.Combine(root, "webview")); File.WriteAllText(Path.Combine(root, "webview", "cache.dat"), "cache");
        File.WriteAllText(Path.Combine(root, "app.log"), "log");
        var h = new HistoryStore(root);
        c.Check("history: first settled change makes a revision", h.RecordSettled("settings", "changed lang"));
        c.Check("history: nothing changed, no empty revision", !h.RecordSettled("settings", "again"));
        var tracked = h.Tracked();
        c.Check("history: settings are recorded", tracked.Contains("settings.json") && tracked.Contains(".gitignore"));
        c.Check("history: secrets, caches and logs are never recorded", !tracked.Any(t => t.Contains("wording.bin") || t.Contains("webview") || t.EndsWith(".log")));
        c.Check("history: ignore file lists the secret stores", File.ReadAllText(Path.Combine(root, ".gitignore")).Contains("wording.bin"));

        s.Set("lang", "yue"); h.RecordSettled("settings", "changed lang to yue");
        var list = h.List();
        c.Check("history: newest first with action and paths", list.Count >= 3 && list[0].Action == "settings" && list[0].Paths.Contains("settings.json"));
        c.Check("history: filter by text and by action", h.List("yue").Count == 1 && h.List("", "init").Count == 1);
        var first = list.First(e => e.Summary == "changed lang");
        c.Check("history: a revision can be read back", h.ReadAt(first.Sha, "settings.json")!.Contains("\"lang\":\"en\""));
        var before = h.List().Count;
        s.Set("lang", "both");
        h.RestoreFile(first.Sha, "settings.json");
        var after = h.List();
        c.Check("history: restore is a new revision and keeps every old one", after.Count == before + 1 && after.Any(e => e.Sha == first.Sha) && after[0].Action == "restore");
        var values = h.SettingsAt(first.Sha)!;
        var s2 = new Settings(Path.Combine(c.Scratch, "p2"));
        HistoryPage.ApplySettings(s2, values);
        c.Check("history: stored settings apply through the store", s2.GetString("lang", "") == "en" && s2.GetInt("funny", 0) == 1);
        c.Check("history: restore refuses a path that escapes", !h.RestoreFile(first.Sha, "../outside.txt"));
        c.Check("history: verify finds it intact", h.Verify(out var head) && head is not null);

        // Folder rules.
        var install = Path.Combine(c.Scratch, "install"); Directory.CreateDirectory(install);
        var good = Path.Combine(c.Scratch, "elsewhere");
        c.Check("folder: a fresh writable folder passes", FolderRules.Validate(good, root, Path.Combine(c.Scratch, "save"), install, 1000) is null);
        c.Check("folder: empty refused", FolderRules.Validate("", root, null, install, 0)?.Key == "folder.err.empty");
        c.Check("folder: relative path refused", FolderRules.Validate("relative\\x", root, null, install, 0)?.Key == "folder.err.path");
        c.Check("folder: a whole drive refused", FolderRules.Validate(Path.GetPathRoot(c.Scratch), root, null, install, 0)?.Key == "folder.err.root");
        c.Check("folder: inside the install folder refused", FolderRules.Validate(Path.Combine(install, "data"), root, null, install, 0)?.Key == "folder.err.install");
        c.Check("folder: a system folder refused", FolderRules.Validate(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "x"), root, null, install, 0)?.Key == "folder.err.system");
        c.Check("folder: the folder already in use refused", FolderRules.Validate(root, root, null, install, 0)?.Key == "folder.err.same");
        c.Check("folder: nested inside the live folder refused", FolderRules.Validate(Path.Combine(root, "sub"), root, null, install, 0)?.Key == "folder.err.nestedCurrent");
        var save = Path.Combine(c.Scratch, "savefolder");
        c.Check("folder: profile and save cannot nest", FolderRules.Validate(Path.Combine(save, "in"), root, save, install, 0)?.Key == "folder.err.other");
        c.Check("folder: too little space refused", FolderRules.Validate(Path.Combine(c.Scratch, "big"), root, null, install, long.MaxValue / 4)?.Key == "folder.err.space");

        // Move with verification, history kept intact at the new place.
        var target = Path.Combine(c.Scratch, "moved");
        var result = FolderMover.CopyAndVerify(root, target);
        c.Check("move: every file copied and verified", result.Ok && result.Files > 3);
        c.Check("move: the old folder is untouched until removal", Directory.Exists(root) && File.Exists(Path.Combine(root, "settings.json")));
        c.Check("move: history is intact at the new place", new HistoryStore(target).Verify(out _) && new HistoryStore(target).List().Count >= after.Count);
        File.WriteAllText(Path.Combine(target, "settings.json"), "tampered");
        c.Check("move: a mismatching copy is caught by hash", FolderMover.Hash(Path.Combine(target, "settings.json")) != FolderMover.Hash(Path.Combine(root, "settings.json")));
        c.Check("move: the old folder can be removed as its own step", FolderMover.RemoveOld(root) && !Directory.Exists(root));

        var ptr = Path.Combine(c.Scratch, "ptr");
        c.Check("location: default when no pointer", ProfileLocation.Resolve(ptr, "D:\\def", "D:\\sav") is { Profile: "D:\\def", ProfileMoved: false });
        ProfileLocation.Write(target, null, ptr);
        var r = ProfileLocation.Resolve(ptr, "D:\\def", "D:\\sav");
        c.Check("location: pointer is honoured on the next start", r.Profile == target && r.ProfileMoved && !r.ProfileMissing && r.Save == "D:\\sav");
        FolderMover.RemoveOld(target);
        c.Check("location: an unreachable folder is reported, not replaced", ProfileLocation.Resolve(ptr, "D:\\def", "D:\\sav").ProfileMissing);
    }
}
