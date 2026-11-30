using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features.Checks;

public static class DimSumChecks
{
    public static void Run(Checker c)
    {
        var ok = new SurpriseContext(true, false, false, false, false, false, false, false, false);
        c.Check("dim sum: appears for an idle, settled app", DimSumRules.MayAppear(ok));
        c.Check("dim sum: never in first-run setup", !DimSumRules.MayAppear(ok with { SetupComplete = false }) && !DimSumRules.MayAppear(ok with { FirstRun = true }));
        c.Check("dim sum: never in School mode, a busy operation, after an error, during an update, in quiet hours or a capture", new[] { ok with { SchoolMode = true }, ok with { Busy = true }, ok with { ErrorShown = true }, ok with { UpdatePending = true }, ok with { QuietHours = true }, ok with { Capture = true } }.All(x => !DimSumRules.MayAppear(x)));
        c.Check("dim sum: at most once per launch", !DimSumRules.MayAppear(ok with { AlreadyShownThisLaunch = true }));
        c.Check("dim sum: the draw is ten in a hundred", DimSumRules.Wins(0.0) && DimSumRules.Wins(0.099) && !DimSumRules.Wins(0.10) && !DimSumRules.Wins(0.9) && DimSumRules.Chance == 0.10);
        var wins = Enumerable.Range(0, 20000).Count(i => DimSumRules.Wins(new Random(i).NextDouble()));
        c.Check("dim sum: a fresh draw wins about one launch in ten", wins is > 1600 and < 2400);
        var dish = new DimSumDish("d", "Egg tart", "蛋撻", "egg.png", "A tray of egg tarts", "一盤蛋撻");
        c.Check("dim sum: the caption follows the language mode and names stay exact", DimSumRules.Caption(dish, "English") == "Egg tart" && DimSumRules.Caption(dish, "Cantonese") == "蛋撻" && DimSumRules.Caption(dish, "Bilingual") == "Egg tart · 蛋撻");
        c.Check("dim sum: alt text names the dish in both languages", DimSumRules.Alt(dish, "English") == "A tray of egg tarts" && DimSumRules.Alt(dish, "Cantonese") == "一盤蛋撻");
        c.Check("dim sum: image URLs come only from the public release assets and refuse path tricks", DimSumRules.ImageUrls(dish).All(u => u.StartsWith(DimSumRules.ReleaseBase)) && DimSumRules.ImageUrls(dish with { ImageFile = "../x.png" }).Count == 0 && DimSumRules.ImageUrls(dish with { ImageFile = "" }).Count == 0);
        var json = "{\"dishes\":[{\"id\":\"a\",\"name\":{\"en\":\"Egg tart\",\"zhHant\":\"蛋撻\"},\"image\":{\"path\":\"img/egg.png\"}},{\"id\":\"b\",\"name\":{\"en\":\"No picture\",\"zhHant\":\"無圖\"}}]}";
        var parsed = DimSumRules.ParseCatalog(json);
        c.Check("dim sum: a catalogue record without a picture is left out, never filled locally", parsed.Count == 1 && parsed[0].ImageFile == "egg.png");
        c.Check("dim sum: a bad catalogue gives nothing", DimSumRules.ParseCatalog("not json").Count == 0);
        c.Check("dim sum: the picture check wants a real PNG", !DimSumRules.LooksLikePng(new byte[40]) && DimSumRules.LooksLikePng([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]));
        c.Check("dim sum: the offline names are names only and carry no picture", DimSumRules.OfflineNames.Count >= 4 && DimSumFeature.PickOffline(new Random(3)).ImageFile.Length == 0);
        var tracked = Directory.EnumerateFiles(AppContext.BaseDirectory, "*.png", SearchOption.AllDirectories).Any(f => f.Contains("dim", StringComparison.OrdinalIgnoreCase));
        c.Check("dim sum: no dim sum image ships with the app", !tracked);
    }
}
