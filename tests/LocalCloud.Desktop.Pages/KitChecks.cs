using LocalCloud.Desktop.Pages.Kit;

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
        return Task.CompletedTask;
    }
}
