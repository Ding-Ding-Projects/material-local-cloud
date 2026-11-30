using System.Text;
using LocalCloud.Client;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Pages.S3;
using LocalCloud.Desktop.Pages.Sqs;

namespace LocalCloud.Desktop.PageChecks;

internal static class S3Checks
{
    public static async Task Run(EngineRun run)
    {
        var ops = new S3Ops(run.Root);

        // Names and helpers that need no engine.
        T.Check("bucket names follow the rules", S3Ops.ValidBucketName("my-bucket.01") && !S3Ops.ValidBucketName("Ab") && !S3Ops.ValidBucketName("UPPER") && !S3Ops.ValidBucketName("a..b") && !S3Ops.ValidBucketName("192.168.0.1") && !S3Ops.ValidBucketName("-start"));
        T.Check("object paths are encoded per segment", S3Ops.ObjectPath("b", "a b/c#d.txt") == "/b/a%20b/c%23d.txt");
        T.Check("content types come from the extension", S3Ops.ContentTypeOf("a.json") == "application/json" && S3Ops.ContentTypeOf("a.PNG") == "image/png" && S3Ops.ContentTypeOf("a.zzz") == "application/octet-stream");
        T.Check("text and image previews are told apart", S3Ops.IsText("text/plain", [1]) && S3Ops.IsText("application/octet-stream", Encoding.UTF8.GetBytes("hello")) && !S3Ops.IsText("application/octet-stream", [0, 1, 2]) && S3Ops.IsImage("image/png") && !S3Ops.IsImage("image/svg+xml"));
        T.Check("the static site policy passes the structure check", PolicyCheck.Validate(S3Ops.StaticSitePolicy("site"), PolicyKind.Resource).All(i => !i.IsError));

        // An engine without S3 must answer in a way the page can word clearly.
        EngineException? absent = null;
        try { await ops.BucketsAsync(); } catch (EngineException e) { absent = e; }
        if (absent is not null)
        {
            T.Check("an engine without S3 answers NotImplemented, and the page words it", absent.Code == "NotImplemented" && ConsolePage.Describe(absent) == LocalCloud.Desktop.Services.Loc.T("kit.notBuilt"));
            Console.WriteLine("NOTE this engine has no S3 service; the live S3 checks were not run. Set MLC_ENGINE to an engine that has it.");
            return;
        }

        T.Check("no buckets at first", (await ops.BucketsAsync()).Count == 0);
        await ops.CreateBucketAsync("orders-data", run.Connection.Region);
        T.Check("a created bucket is listed with a time", (await ops.BucketsAsync()).Single() is { Name: "orders-data" } b && b.Created.Year > 2000);
        T.Check("a duplicate bucket is refused", await T.Throws(() => ops.CreateBucketAsync("orders-data", run.Connection.Region), "BucketAlready"));
        T.Check("a bad bucket name is refused by the engine", await T.Throws(() => ops.CreateBucketAsync("Bad_Name", run.Connection.Region)));
        T.Check("versioning starts off", await ops.VersioningAsync("orders-data") == "Off");

        // Objects and folders.
        await ops.PutAsync("orders-data", "readme.txt", Encoding.UTF8.GetBytes("hello s3"), "text/plain", new Dictionary<string, string> { ["owner"] = "shop" });
        await ops.PutAsync("orders-data", "reports/2026/jan.csv", Encoding.UTF8.GetBytes("a,b\n1,2"), "text/csv");
        await ops.PutAsync("orders-data", "reports/2026/feb.csv", Encoding.UTF8.GetBytes("a,b\n3,4"), "text/csv");
        await ops.PutAsync("orders-data", "reports/notes space.txt", Encoding.UTF8.GetBytes("spaces in names"), "text/plain");
        await ops.CreateFolderAsync("orders-data", "empty-folder");
        var root = await ops.ListAsync("orders-data", "");
        T.Check("the top level shows folders and files", root.Items.Where(i => i.Folder).Select(i => i.Name).Order().SequenceEqual(["empty-folder", "reports"]) && root.Items.Any(i => !i.Folder && i.Key == "readme.txt" && i.Size == 8));
        var reports = await ops.ListAsync("orders-data", "reports/");
        T.Check("a folder lists its own folders and files", reports.Items.Any(i => i.Folder && i.Key == "reports/2026/") && reports.Items.Any(i => i.Key == "reports/notes space.txt"));
        T.Check("a file name is the last part of its key", reports.Items.First(i => !i.Folder).Name == "notes space.txt");
        T.Check("listing without a delimiter finds everything below", (await ops.AllUnderAsync("orders-data", "reports/")).Count == 3);
        var data = await ops.GetAsync("orders-data", "readme.txt");
        T.Check("an object comes back with type, tag and metadata", Encoding.UTF8.GetString(data.Bytes) == "hello s3" && data.ContentType.StartsWith("text/plain", StringComparison.Ordinal) && data.ETag.Length > 10 && data.Metadata.GetValueOrDefault("owner") == "shop");
        T.Check("a key with spaces round trips", Encoding.UTF8.GetString((await ops.GetAsync("orders-data", "reports/notes space.txt")).Bytes) == "spaces in names");
        T.Check("a missing key is NoSuchKey", await T.Throws(() => ops.GetAsync("orders-data", "nothing.txt"), "NoSuchKey"));
        T.Check("a missing bucket is NoSuchBucket", await T.Throws(() => ops.ListAsync("no-such-bucket", ""), "NoSuchBucket"));
        T.Check("existence is checked with a head request", await ops.ExistsAsync("orders-data", "readme.txt") && !await ops.ExistsAsync("orders-data", "nope"));
        for (var i = 0; i < 25; i++) await ops.PutAsync("orders-data", $"many/item-{i:00}.txt", [(byte)i]);
        var seen = 0; string? token = null; var pages = 0;
        do { var page = await ops.ListAsync("orders-data", "many/", token, 10); seen += page.Items.Count; token = page.Next; pages++; } while (token is not null && pages < 10);
        T.Check("paging with a continuation token reaches every key once", seen == 25 && pages == 3, $"seen {seen} pages {pages}");
        await ops.CopyAsync("orders-data", "readme.txt", "copies/readme-copy.txt");
        T.Check("an object can be copied", Encoding.UTF8.GetString((await ops.GetAsync("orders-data", "copies/readme-copy.txt")).Bytes) == "hello s3");
        T.Check("one tag set per object", await Tagged(ops));
        await ops.DeleteAsync("orders-data", "copies/readme-copy.txt");
        T.Check("an object can be deleted", !await ops.ExistsAsync("orders-data", "copies/readme-copy.txt"));
        T.Check("deleting a folder deletes what is under it", await ops.DeleteFolderAsync("orders-data", "many/") == 25 && (await ops.AllUnderAsync("orders-data", "many/")).Count == 0);
        T.Check("a bucket with objects cannot be deleted", await T.Throws(() => ops.DeleteBucketAsync("orders-data"), "BucketNotEmpty"));

        // Multipart upload with progress.
        var big = Path.Combine(Path.GetTempPath(), "mlc-big-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            var bytes = new byte[18 * 1024 * 1024]; new Random(7).NextBytes(bytes); await File.WriteAllBytesAsync(big, bytes);
            var marks = new List<long>();
            await ops.UploadAsync("orders-data", "big/archive.bin", big, "application/octet-stream", marks.Add);
            var stored = (await ops.AllUnderAsync("orders-data", "big/")).Single();
            T.Check("a large file goes up in parts and arrives whole", stored.Size == bytes.Length && marks.Count == 3 && marks[^1] == bytes.Length);
            T.Check("its content is intact", (await ops.GetAsync("orders-data", "big/archive.bin")).Bytes.AsSpan().SequenceEqual(bytes));
        }
        finally { File.Delete(big); }

        // Versions.
        await ops.SetVersioningAsync("orders-data", true);
        T.Check("versioning can be turned on", await ops.VersioningAsync("orders-data") == "Enabled");
        await ops.PutAsync("orders-data", "doc.txt", Encoding.UTF8.GetBytes("one"));
        await ops.PutAsync("orders-data", "doc.txt", Encoding.UTF8.GetBytes("two"));
        var versions = (await ops.VersionsAsync("orders-data", "doc.txt"));
        T.Check("each write is a version and the newest is latest", versions.Count == 2 && versions[0].Latest && !versions[1].Latest);
        await ops.DeleteAsync("orders-data", "doc.txt");
        var afterDelete = await ops.VersionsAsync("orders-data", "doc.txt");
        T.Check("a delete adds a delete marker and hides the object", afterDelete.Count == 3 && afterDelete.Any(v => v.DeleteMarker && v.Latest) && !(await ops.ListAsync("orders-data", "")).Items.Any(i => i.Key == "doc.txt"));
        var older = afterDelete.First(v => !v.DeleteMarker && v.Size == 3);
        await ops.RestoreVersionAsync("orders-data", "doc.txt", afterDelete.First(v => !v.DeleteMarker).VersionId);
        T.Check("an old version can be restored", await ops.ExistsAsync("orders-data", "doc.txt"));
        var old = await ops.GetAsync("orders-data", "doc.txt", older.VersionId);
        T.Check("a version can be read by its id", old.Bytes.Length == 3);
        await ops.DeleteAsync("orders-data", "doc.txt", older.VersionId);
        T.Check("one version can be erased for good", (await ops.VersionsAsync("orders-data", "doc.txt")).All(v => v.VersionId != older.VersionId));
        await ops.SetVersioningAsync("orders-data", false);
        T.Check("versioning can be suspended", await ops.VersioningAsync("orders-data") == "Suspended");

        // Properties and permissions.
        await ops.SetTagsAsync("orders-data", null, [("team", "shop"), ("env", "dev")]);
        T.Check("bucket tags are stored", (await ops.TagsAsync("orders-data")).Count == 2);
        await ops.SetTagsAsync("orders-data", null, []);
        T.Check("no tags means no tag set", (await ops.TagsAsync("orders-data")).Count == 0);
        T.Check("no policy at first", await ops.PolicyAsync("orders-data") is null);
        await ops.SetPolicyAsync("orders-data", S3Ops.ReadOnlyPolicy("orders-data", run.Connection.Account));
        T.Check("a bucket policy is stored and read back", (await ops.PolicyAsync("orders-data"))?.Contains("s3:GetObject", StringComparison.Ordinal) == true);
        T.Check("a broken policy is refused", await T.Throws(() => ops.SetPolicyAsync("orders-data", "{nope")));
        await ops.DeletePolicyAsync("orders-data");
        T.Check("a bucket policy can be deleted", await ops.PolicyAsync("orders-data") is null);
        await ops.SetPublicAccessAsync("orders-data", new PublicAccess(true, true, true, true));
        T.Check("block public access is stored", await ops.PublicAccessAsync("orders-data") is { BlockAcls: true, RestrictBuckets: true });
        await ops.SetCorsAsync("orders-data", [new CorsRule(["https://example.test"], ["GET", "PUT"], ["*"], ["ETag"], 600)]);
        var cors = (await ops.CorsAsync("orders-data")).Single();
        T.Check("CORS rules are stored", cors.Origins.Single() == "https://example.test" && cors.Methods.Contains("PUT") && cors.MaxAge == 600);
        await ops.SetCorsAsync("orders-data", []);
        T.Check("CORS rules can be removed", (await ops.CorsAsync("orders-data")).Count == 0);

        // Management, website, notifications.
        await ops.SetLifecycleAsync("orders-data", [new LifecycleRule("expire-logs", "logs/", true, 30, 7, 3)]);
        var rule = (await ops.LifecycleAsync("orders-data")).Single();
        T.Check("a lifecycle rule is stored", rule is { Id: "expire-logs", Prefix: "logs/", Enabled: true, ExpireDays: 30, NoncurrentDays: 7, AbortUploadDays: 3 });
        await ops.SetLifecycleAsync("orders-data", []);
        T.Check("lifecycle rules can be removed", (await ops.LifecycleAsync("orders-data")).Count == 0);
        await ops.SetWebsiteAsync("orders-data", new WebsiteConfig("index.html", "error.html"));
        T.Check("a static website is configured", await ops.WebsiteAsync("orders-data") is { Index: "index.html", Error: "error.html" });
        await ops.SetWebsiteAsync("orders-data", null);
        T.Check("a static website can be turned off", await ops.WebsiteAsync("orders-data") is null);
        var queueUrl = await new SqsOps(run.Root).CreateAsync("s3-events", new Dictionary<string, string>());
        var queueArn = (await new SqsOps(run.Root).DescribeAsync(queueUrl)).Arn;
        await new SqsOps(run.Root).SetAttributesAsync(queueUrl, new Dictionary<string, string> { ["Policy"] = "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Principal\":\"*\",\"Action\":\"sqs:SendMessage\",\"Resource\":\"" + queueArn + "\"}]}" });
        await ops.SetNotificationsAsync("orders-data", [new NotificationRule("new-csv", "Queue", queueArn, ["s3:ObjectCreated:*"], "reports/", ".csv")]);
        var note = (await ops.NotificationsAsync("orders-data")).Single();
        T.Check("an event notification is stored", note.Id == "new-csv" && note.Arn == queueArn && note.Events.Single() == "s3:ObjectCreated:*" && note.Prefix == "reports/" && note.Suffix == ".csv");
        await ops.PutAsync("orders-data", "reports/new.csv", Encoding.UTF8.GetBytes("x"));
        T.Check("a matching upload sends a message", await T.Until(async () => (await new SqsOps(run.Root).DescribeAsync(queueUrl)).Available >= 1));
        await ops.SetNotificationsAsync("orders-data", []);

        // Empty and delete.
        var removed = await ops.EmptyBucketAsync("orders-data");
        T.Check("emptying removes every key, version and marker", removed > 5 && (await ops.VersionsAsync("orders-data", null)).Count == 0 && (await ops.AllUnderAsync("orders-data", "")).Count == 0);
        await ops.DeleteBucketAsync("orders-data");
        T.Check("an empty bucket can be deleted", (await ops.BucketsAsync()).Count == 0);

        // Denied.
        await ops.CreateBucketAsync("private-data", run.Connection.Region);
        using var nobody = await run.NobodyAsync();
        var denied = await T.Failure(() => new S3Ops(nobody).ListAsync("private-data", ""));
        T.Check("a user without permission is denied", denied is not null && denied.Code.StartsWith("AccessDenied", StringComparison.Ordinal), denied?.Code);
        T.Check("the page words the denial", denied is not null && ConsolePage.Describe(denied).StartsWith(LocalCloud.Desktop.Services.Loc.T("kit.denied"), StringComparison.Ordinal));
    }

    private static async Task<bool> Tagged(S3Ops ops)
    {
        await ops.SetTagsAsync("orders-data", "readme.txt", [("kind", "doc")]);
        var tags = await ops.TagsAsync("orders-data", "readme.txt");
        await ops.SetTagsAsync("orders-data", "readme.txt", []);
        return tags.Count == 1 && tags["kind"] == "doc" && (await ops.TagsAsync("orders-data", "readme.txt")).Count == 0;
    }
}
