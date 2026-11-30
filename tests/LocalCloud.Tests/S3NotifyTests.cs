using System.Text.Json.Nodes;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.SQS;
using Amazon.SQS.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class S3NotifyTests : S3TestBase
{
    private AmazonSQSClient Sqs() => new(Engine.Root, Engine.Configure(new AmazonSQSConfig()));

    private async Task<(AmazonS3Client S3, string Bucket, string QueueUrl)> SetupAsync(Action<QueueConfiguration>? tweak = null, bool versioned = false, bool allowS3 = true)
    {
        var sqs = Sqs();
        var queueUrl = (await sqs.CreateQueueAsync(new CreateQueueRequest { QueueName = "events-" + Guid.NewGuid().ToString("N")[..8] })).QueueUrl;
        var arn = (await sqs.GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = queueUrl, AttributeNames = ["QueueArn"] })).Attributes["QueueArn"];
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        if (allowS3)
        {
            var policy = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"Service":"s3.amazonaws.com"},"Action":"sqs:SendMessage","Resource":"QUEUE","Condition":{"ArnEquals":{"aws:SourceArn":"arn:aws:s3:::BUCKET"}}}]}""".Replace("QUEUE", arn).Replace("BUCKET", bucket);
            await sqs.SetQueueAttributesAsync(new SetQueueAttributesRequest { QueueUrl = queueUrl, Attributes = new() { ["Policy"] = policy } });
        }
        if (versioned) await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = bucket, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled } });
        var configuration = new QueueConfiguration { Id = "cfg", Queue = arn, Events = [EventType.ObjectCreatedAll, EventType.ObjectRemovedAll, EventType.FindValue("s3:LifecycleExpiration:*")] };
        tweak?.Invoke(configuration);
        await s3.PutBucketNotificationAsync(new PutBucketNotificationRequest { BucketName = bucket, QueueConfigurations = [configuration] });
        return (s3, bucket, queueUrl);
    }

    private async Task<List<JsonObject>> RecordsAsync(string queueUrl, int expected)
    {
        await Service.WaitForDeliveriesAsync();
        var sqs = Sqs();
        var records = new List<JsonObject>();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (records.Count < expected && DateTime.UtcNow < deadline)
        {
            ReceiveMessageResponse batch;
            try { batch = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = queueUrl, MaxNumberOfMessages = 10, WaitTimeSeconds = 1 }); }
            catch (AmazonSQSException e) { throw new Exception(e.Message + string.Join(" | ", Engine.Engine.Services.Log.Recent(8).Select(r => r.Operation + ":" + r.ErrorCode))); }
            foreach (var message in batch.Messages ?? [])
                foreach (var record in JsonNode.Parse(message.Body)!["Records"]!.AsArray())
                    records.Add(record!.AsObject());
        }
        return records;
    }

    [Fact]
    public async Task A_put_sends_the_published_event_shape_to_a_queue()
    {
        var (s3, bucket, queue) = await SetupAsync();
        var put = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "folder/with space+plus", ContentBody = "hello" });
        var record = Assert.Single(await RecordsAsync(queue, 1));
        Assert.Equal("2.1", (string?)record["eventVersion"]);
        Assert.Equal("aws:s3", (string?)record["eventSource"]);
        Assert.Equal("ObjectCreated:Put", (string?)record["eventName"]);
        Assert.Equal("us-east-1", (string?)record["awsRegion"]);
        var s3Part = record["s3"]!;
        Assert.Equal("1.0", (string?)s3Part["s3SchemaVersion"]);
        Assert.Equal("cfg", (string?)s3Part["configurationId"]);
        Assert.Equal(bucket, (string?)s3Part["bucket"]!["name"]);
        Assert.Equal($"arn:aws:s3:::{bucket}", (string?)s3Part["bucket"]!["arn"]);
        Assert.Equal("folder/with+space%2Bplus", (string?)s3Part["object"]!["key"]);
        Assert.Equal(5, (int?)s3Part["object"]!["size"]);
        Assert.Equal(put.ETag.Trim('"'), (string?)s3Part["object"]!["eTag"]);
        Assert.NotNull(s3Part["object"]!["sequencer"]);
        Assert.NotNull(record["eventTime"]);
        Assert.NotNull(record["responseElements"]!["x-amz-request-id"]);
    }

    [Fact]
    public async Task Each_kind_of_write_and_delete_has_its_own_event_name()
    {
        var (s3, bucket, queue) = await SetupAsync(versioned: true);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "a", ContentBody = "1" });
        await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "a", DestinationBucket = bucket, DestinationKey = "b" });
        var upload = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "m" });
        var part = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "m", UploadId = upload.UploadId, PartNumber = 1, InputStream = new MemoryStream([1, 2]), PartSize = 2 });
        await s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest { BucketName = bucket, Key = "m", UploadId = upload.UploadId, PartETags = [new PartETag(1, part.ETag)] });
        var marker = await s3.DeleteObjectAsync(bucket, "a");
        var version = (await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket, Prefix = "b" })).Versions.Single().VersionId;
        await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "b", VersionId = version });
        var records = await RecordsAsync(queue, 6);
        var names = records.Select(r => (string?)r["eventName"]).ToList();
        Assert.Equal(["ObjectCreated:Put", "ObjectCreated:Copy", "ObjectCreated:CompleteMultipartUpload", "ObjectRemoved:DeleteMarkerCreated", "ObjectRemoved:Delete"], names.Distinct().OrderBy(n => Array.IndexOf(new[] { "ObjectCreated:Put", "ObjectCreated:Copy", "ObjectCreated:CompleteMultipartUpload", "ObjectRemoved:DeleteMarkerCreated", "ObjectRemoved:Delete" }, n)).ToList());
        var created = records.First(r => (string?)r["eventName"] == "ObjectCreated:Put");
        Assert.NotNull(created["s3"]!["object"]!["versionId"]);
        var markerRecord = records.First(r => (string?)r["eventName"] == "ObjectRemoved:DeleteMarkerCreated");
        Assert.Equal(marker.VersionId, (string?)markerRecord["s3"]!["object"]!["versionId"]);
        Assert.Null(markerRecord["s3"]!["object"]!["size"]);
    }

    [Fact]
    public async Task Prefix_and_suffix_filters_decide_what_is_sent()
    {
        var (s3, bucket, queue) = await SetupAsync(c => c.Filter = new Filter { S3KeyFilter = new S3KeyFilter { FilterRules = [new FilterRule("prefix", "in/"), new FilterRule("suffix", ".png")] } });
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "in/a.png", ContentBody = "x" });
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "in/a.txt", ContentBody = "x" });
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "out/a.png", ContentBody = "x" });
        var records = await RecordsAsync(queue, 1);
        Assert.Equal("in/a.png", (string?)Assert.Single(records)["s3"]!["object"]!["key"]);
    }

    [Fact]
    public async Task Only_the_chosen_event_types_are_sent()
    {
        var (s3, bucket, queue) = await SetupAsync(c => c.Events = [EventType.ObjectRemovedAll]);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "x" });
        await s3.DeleteObjectAsync(bucket, "k");
        var records = await RecordsAsync(queue, 1);
        Assert.Equal("ObjectRemoved:Delete", (string?)Assert.Single(records)["eventName"]);
    }

    [Fact]
    public async Task A_failed_request_sends_nothing()
    {
        var (s3, bucket, queue) = await SetupAsync();
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "x" });
        await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "y", ChecksumAlgorithm = ChecksumAlgorithm.SHA256, ChecksumSHA256 = Convert.ToBase64String(new byte[32]) }));
        Assert.Single(await RecordsAsync(queue, 2));
    }

    [Fact]
    public async Task Lifecycle_expiry_sends_its_own_event()
    {
        var (s3, bucket, queue) = await SetupAsync();
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "old", ContentBody = "x" });
        await s3.PutLifecycleConfigurationAsync(new PutLifecycleConfigurationRequest
        {
            BucketName = bucket,
            Configuration = new LifecycleConfiguration { Rules = [new LifecycleRule { Id = "r", Status = LifecycleRuleStatus.Enabled, Filter = new LifecycleFilter { LifecycleFilterPredicate = new LifecyclePrefixPredicate { Prefix = "" } }, Expiration = new LifecycleRuleExpiration { Date = DateTime.UtcNow.Date.AddDays(-1) } }] },
        });
        // A date in the past is already due, so no clock move is needed and the queue keeps real timestamps.
        Assert.Equal(1, await Service.RunLifecycleAsync());
        var records = await RecordsAsync(queue, 2);
        Assert.True(records.Any(r => (string?)r["eventName"] == "LifecycleExpiration:Delete"), string.Join(" | ", Engine.Engine.Services.Log.Recent(8).Select(x => x.Operation + ":" + x.ErrorCode)));
    }

    [Fact]
    public async Task Configurations_are_validated_and_read_back()
    {
        var (s3, bucket, _) = await SetupAsync();
        var got = await s3.GetBucketNotificationAsync(new GetBucketNotificationRequest { BucketName = bucket });
        Assert.Equal("cfg", Assert.Single(got.QueueConfigurations).Id);
        var raw = Raw();
        var badArn = await raw.SendAsync("PUT", $"/{bucket}?notification", body: System.Text.Encoding.UTF8.GetBytes("<NotificationConfiguration><QueueConfiguration><Queue>nonsense</Queue><Event>s3:ObjectCreated:*</Event></QueueConfiguration></NotificationConfiguration>"));
        Assert.Equal(400, badArn.Status);
        var badEvent = await raw.SendAsync("PUT", $"/{bucket}?notification", body: System.Text.Encoding.UTF8.GetBytes("<NotificationConfiguration><QueueConfiguration><Queue>arn:aws:sqs:us-east-1:000000000000:q</Queue><Event>s3:Nope</Event></QueueConfiguration></NotificationConfiguration>"));
        Assert.Equal(400, badEvent.Status);
        var badFilter = await raw.SendAsync("PUT", $"/{bucket}?notification", body: System.Text.Encoding.UTF8.GetBytes("<NotificationConfiguration><QueueConfiguration><Queue>arn:aws:sqs:us-east-1:000000000000:q</Queue><Event>s3:ObjectCreated:*</Event><Filter><S3Key><FilterRule><Name>middle</Name><Value>x</Value></FilterRule></S3Key></Filter></QueueConfiguration></NotificationConfiguration>"));
        Assert.Equal(400, badFilter.Status);
        // The refused attempts left the good configuration in place.
        Assert.Equal("cfg", Assert.Single((await s3.GetBucketNotificationAsync(new GetBucketNotificationRequest { BucketName = bucket })).QueueConfigurations).Id);
    }

    [Fact]
    public async Task A_queue_that_does_not_allow_s3_receives_nothing_and_the_failure_is_logged()
    {
        var (s3, bucket, queue) = await SetupAsync(allowS3: false);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "x" });
        await Service.WaitForDeliveriesAsync();
        Assert.Empty(await RecordsAsync(queue, 1).WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Contains(Engine.Engine.Services.Log.Recent(50), r => r.Operation == "NotificationDelivery" && r.ErrorCode!.Contains("not authorized"));
    }

    [Fact]
    public async Task A_missing_destination_never_breaks_the_write()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await s3.PutBucketNotificationAsync(new PutBucketNotificationRequest { BucketName = bucket, QueueConfigurations = [new QueueConfiguration { Id = "gone", Queue = "arn:aws:sqs:us-east-1:000000000000:does-not-exist", Events = [EventType.ObjectCreatedAll] }] });
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "still stored" });
        await Service.WaitForDeliveriesAsync();
        Assert.Equal("still stored", await ReadAsync(await s3.GetObjectAsync(bucket, "k")));
    }
}
