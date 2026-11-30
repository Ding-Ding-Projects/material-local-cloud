using System.Text.RegularExpressions;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.PageChecks;

/// <summary>The shared page kit: policy structure checks and formatting. No engine needed.</summary>
internal static class KitChecks
{
    public static Task Run(EngineRun run)
    {
        const string good = "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Action\":\"s3:GetObject\",\"Resource\":\"*\"}]}";
        T.Check("a good identity policy has no errors", PolicyCheck.Validate(good).All(i => !i.IsError));
        T.Check("broken JSON is an error", PolicyCheck.Validate("{").Any(i => i.IsError && i.Key == "pol.json"));
        T.Check("an array root is an error", PolicyCheck.Validate("[]").Any(i => i.Key == "pol.root"));
        T.Check("missing statements are an error", PolicyCheck.Validate("{\"Version\":\"2012-10-17\"}").Any(i => i.Key == "pol.noStatement"));
        T.Check("bad effect is an error", PolicyCheck.Validate(good.Replace("Allow", "Permit")).Any(i => i.Key == "pol.effect"));
        T.Check("missing action is an error", PolicyCheck.Validate("{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Resource\":\"*\"}]}").Any(i => i.Key == "pol.action"));
        T.Check("identity policy needs a resource", PolicyCheck.Validate("{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Action\":\"s3:*\"}]}").Any(i => i.Key == "pol.resource"));
        T.Check("identity policy refuses a principal", PolicyCheck.Validate(good.Replace("\"Effect\"", "\"Principal\":\"*\",\"Effect\"")).Any(i => i.Key == "pol.principalHere"));
        T.Check("resource policy needs a principal", PolicyCheck.Validate(good, PolicyKind.Resource).Any(i => i.Key == "pol.principal"));
        T.Check("old version is a warning, not an error", PolicyCheck.Validate(good.Replace("2012-10-17", "2001-01-01")).Any(i => !i.IsError && i.Key == "pol.version"));
        T.Check("star on star is flagged", PolicyCheck.Validate(good.Replace("s3:GetObject", "*")).Any(i => i.Key == "pol.wild"));
        T.Check("duplicate Sid is an error", PolicyCheck.Validate("{\"Version\":\"2012-10-17\",\"Statement\":[{\"Sid\":\"a\",\"Effect\":\"Allow\",\"Action\":\"s3:*\",\"Resource\":\"*\"},{\"Sid\":\"a\",\"Effect\":\"Deny\",\"Action\":\"s3:*\",\"Resource\":\"*\"}]}").Any(i => i.Key == "pol.sid"));
        T.Check("a condition must be an object", PolicyCheck.Validate(good.Replace("\"Effect\"", "\"Condition\":[],\"Effect\"")).Any(i => i.Key == "pol.condition"));
        T.Check("a trust policy without AssumeRole is flagged", PolicyCheck.Validate("{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Principal\":{\"AWS\":\"*\"},\"Action\":\"s3:GetObject\"}]}", PolicyKind.Trust).Any(i => i.Key == "pol.trustAction"));
        T.Check("a good trust policy is clean", PolicyCheck.Validate("{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Principal\":{\"AWS\":\"*\"},\"Action\":\"sts:AssumeRole\"}]}", PolicyKind.Trust).Count == 0);
        T.Check("an oversized policy is an error", PolicyCheck.Validate(good.Replace("*", new string('a', 11000))).Any(i => i.Key == "pol.size"));
        T.Check("bytes are shown in units", K.Bytes(512) == "512 B" && K.Bytes(2048) == "2.0 KB" && K.Bytes(5L * 1024 * 1024 * 1024) == "5.0 GB");
        T.Check("pretty and compact JSON round trip", K.Compact(K.Pretty("{\"a\":1}")) == "{\"a\":1}");
        Strings();
        return Task.CompletedTask;
    }

    /// <summary>Every key a page asks for is registered, in both languages, and the two languages differ unless the text is a product word.</summary>
    private static readonly string[] Mine = ["Kit", "Sqs", "DynamoDb", "Kms", "Iam", "Logs", "S3", "Topology", "Simulator"];

    private static void Strings()
    {
        var folder = AppContext.BaseDirectory;
        while (folder is not null && !Directory.Exists(Path.Combine(folder, "src", "LocalCloud.Desktop", "Pages"))) folder = Path.GetDirectoryName(folder);
        if (folder is null) { T.Check("the page sources were found", false); return; }
        var own = new HashSet<string>(StringComparer.Ordinal);
        Loc.Register(LocalCloud.Desktop.Theme.Controls.ControlStrings.All);
        // Pages build WPF objects when they are created, so their string tables are read by reflection instead.
        foreach (var type in typeof(PageBase).Assembly.GetTypes().Where(t => t.Name.EndsWith("Strings", StringComparison.Ordinal) && t.Namespace?.StartsWith("LocalCloud.Desktop.Pages", StringComparison.Ordinal) == true))
        {
            if (type.GetProperty("All", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)?.GetValue(null) is not IReadOnlyDictionary<string, Str> table) continue;
            Loc.Register(table);
            if (type.Name != "KitStrings" && Mine.Any(m => type.Namespace!.EndsWith("." + m, StringComparison.Ordinal))) foreach (var key in table.Keys) own.Add(key);
        }
        var missing = new List<string>();
        var pattern = new Regex(@"Loc\.T\(([^""\)]*)""([^""]+)""(?:[^""\)]*""([^""]+)"")?");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(folder, "src", "LocalCloud.Desktop", "Pages"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.EndsWith("Strings.cs", StringComparison.Ordinal) || !Mine.Any(m => file.Contains(Path.DirectorySeparatorChar + m + Path.DirectorySeparatorChar, StringComparison.Ordinal))) continue;
            foreach (Match m in pattern.Matches(File.ReadAllText(file)))
                foreach (var g in new[] { m.Groups[2].Value, m.Groups[3].Value })
                    if (!g.EndsWith('.') && Regex.IsMatch(g, @"^[a-z]{2,9}\.[A-Za-z]") && !Loc.Has(g) && !g.StartsWith("crumb.", StringComparison.Ordinal)) missing.Add(Path.GetFileName(file) + ": " + g);
        }
        T.Check("every key a page asks for is registered", missing.Count == 0, string.Join("; ", missing.Distinct().Take(8)));
        var same = own.Where(k => Loc.Has(k) && !k.EndsWith(".title", StringComparison.Ordinal)).Where(k => { Loc.Configure(Language.English, 0, true); var en = Loc.T(k); Loc.Configure(Language.Cantonese, 0, true); var yue = Loc.T(k); Loc.Configure(Language.English, 0, true); return yue.Length == 0 || yue == en && en.Any(char.IsLetter) && en.Length > 14; }).ToList();
        T.Check("long strings have their own Cantonese text", same.Count == 0, string.Join(", ", same.Take(8)));
    }
}
