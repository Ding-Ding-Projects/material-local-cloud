using LocalCloud.Core;

namespace LocalCloud.Services.Iam;

public abstract class Entity
{
    public string Name { get; set; } = "";
    public string Id { get; set; } = "";
    public string Path { get; set; } = "/";
    public DateTimeOffset Created { get; set; }
    public Dictionary<string, string> Tags { get; set; } = new();
    public SortedDictionary<string, string> Inline { get; set; } = new(StringComparer.Ordinal);
    public SortedSet<string> Attached { get; set; } = new(StringComparer.Ordinal);
    public string? Boundary { get; set; }
}

public sealed class UserEntity : Entity
{
    public SortedSet<string> Groups { get; set; } = new(StringComparer.Ordinal);
}

public sealed class GroupEntity : Entity;

public sealed class RoleEntity : Entity
{
    public string Trust { get; set; } = "";
    public string? Description { get; set; }
    public int MaxSession { get; set; } = 3600;
}

public sealed class ManagedPolicy
{
    public string Name { get; set; } = "";
    public string Id { get; set; } = "";
    public string Path { get; set; } = "/";
    public string? Description { get; set; }
    public DateTimeOffset Created { get; set; }
    public DateTimeOffset Updated { get; set; }
    public int Default { get; set; } = 1;
    public int Next { get; set; } = 2;
    public SortedDictionary<int, PolicyVersion> Versions { get; set; } = new();
    public string Document => Versions[Default].Document;
}

public sealed class PolicyVersion
{
    public string Document { get; set; } = "";
    public DateTimeOffset Created { get; set; }
}

public sealed class AccessKey
{
    public string Id { get; set; } = "";
    public string User { get; set; } = "";
    public string Sealed { get; set; } = "";
    public bool Active { get; set; } = true;
    public DateTimeOffset Created { get; set; }
}

public sealed class SessionKey
{
    public string Id { get; set; } = "";
    public string Account { get; set; } = "";
    public string Sealed { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public string SealedToken { get; set; } = "";
    public DateTimeOffset Expires { get; set; }
    public string Arn { get; set; } = "";
    public string UserId { get; set; } = "";
    public string? Role { get; set; }
    public string? User { get; set; }
    public bool Root { get; set; }
    public List<string>? SessionPolicies { get; set; }
    public Dictionary<string, string> Tags { get; set; } = new();
}

/// <summary>Where an access key lives, so a request can find its account before anything else is known.</summary>
public sealed class KeyLocation
{
    public string Account { get; set; } = "";
    public string Kind { get; set; } = "";
    public string? Sealed { get; set; }
}

public static class BuiltInPolicies
{
    public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>
    {
        ["AdministratorAccess"] = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"*","Resource":"*"}]}""",
        ["ReadOnlyAccess"] = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":["*:Get*","*:List*","*:Describe*","*:BatchGet*","*:Head*","dynamodb:Query","dynamodb:Scan"],"Resource":"*"}]}""",
        ["PowerUserAccess"] = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","NotAction":["iam:*","organizations:*","account:*"],"Resource":"*"},{"Effect":"Allow","Action":["iam:ListRoles","iam:GetRole","iam:PassRole"],"Resource":"*"}]}""",
        ["service-role/AWSLambdaBasicExecutionRole"] = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":["logs:CreateLogGroup","logs:CreateLogStream","logs:PutLogEvents"],"Resource":"*"}]}""",
        ["service-role/AWSLambdaSQSQueueExecutionRole"] = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":["sqs:ReceiveMessage","sqs:DeleteMessage","sqs:GetQueueAttributes","logs:CreateLogGroup","logs:CreateLogStream","logs:PutLogEvents"],"Resource":"*"}]}""",
        ["service-role/AWSLambdaDynamoDBExecutionRole"] = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":["dynamodb:DescribeStream","dynamodb:GetRecords","dynamodb:GetShardIterator","dynamodb:ListStreams","logs:CreateLogGroup","logs:CreateLogStream","logs:PutLogEvents"],"Resource":"*"}]}""",
        ["AmazonS3FullAccess"] = Full("s3"), ["AmazonSQSFullAccess"] = Full("sqs"), ["AmazonSNSFullAccess"] = Full("sns"),
        ["AmazonDynamoDBFullAccess"] = Full("dynamodb"), ["AWSLambda_FullAccess"] = Full("lambda"),
        ["AmazonS3ReadOnlyAccess"] = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":["s3:Get*","s3:List*","s3:Describe*"],"Resource":"*"}]}""",
    };

    private static string Full(string service) => $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"{{service}}:*","Resource":"*"}]}""";
    public static string? Find(string arn) => arn.StartsWith("arn:aws:iam::aws:policy/", StringComparison.Ordinal) && All.TryGetValue(arn["arn:aws:iam::aws:policy/".Length..], out var d) ? d : null;
}

public sealed class InstanceProfileEntity : Entity
{
    /// <summary>Names of the roles in the profile. A profile holds at most one.</summary>
    public List<string> Roles { get; set; } = [];
}
