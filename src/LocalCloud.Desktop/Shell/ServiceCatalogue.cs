namespace LocalCloud.Desktop.Shell;

/// <summary>One service in the Services menu. A service with no page is listed but marked unavailable.</summary>
public sealed record ServiceInfo(string Id, string Name, string CategoryKey, int Icon, bool Engine = false);

public static class ServiceCatalogue
{
    // Category keys are registered in ShellStrings. Service names are product names and are never reworded.
    public static readonly IReadOnlyList<ServiceInfo> All =
    [
        new("s3", "S3", "cat.storage", 0xe1db, true),
        new("lambda", "Lambda", "cat.compute", 0xea0b),
        new("dynamodb", "DynamoDB", "cat.database", 0xf20e, true),
        new("sqs", "SQS", "cat.integration", 0xe0ee, true),
        new("sns", "SNS", "cat.integration", 0xe7f5),
        new("eventbridge", "EventBridge", "cat.integration", 0xe9f4, true),
        new("iam", "IAM and STS", "cat.security", 0xe9e0, true),
        new("kms", "KMS", "cat.security", 0xe73c, true),
        new("secrets", "Secrets Manager", "cat.security", 0xe0da),
        new("ssm", "Parameter Store", "cat.management", 0xe429),
        new("cloudwatch", "CloudWatch", "cat.management", 0xe26b, true),
        new("logs", "CloudWatch Logs", "cat.management", 0xe873, true),
        new("cloudformation", "CloudFormation", "cat.management", 0xf720),
    ];

    public static readonly string[] DefaultFavourites = ["s3", "sqs", "dynamodb", "kms", "iam", "logs"];
}
