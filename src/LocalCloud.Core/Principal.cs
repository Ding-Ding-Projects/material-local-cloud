namespace LocalCloud.Core;

/// <summary>The caller after its credentials were resolved.</summary>
public sealed record Principal
{
    public required string AccountId { get; init; }
    public required string Arn { get; init; }
    public required string UserId { get; init; }
    public bool IsRoot { get; init; }
    public bool IsAnonymous { get; init; }
    public IReadOnlyList<Policy> IdentityPolicies { get; init; } = [];
    public Policy? Boundary { get; init; }

    /// <summary>Null when the caller has no session policy; an empty list is never used.</summary>
    public IReadOnlyList<Policy>? SessionPolicies { get; init; }
    public IReadOnlyDictionary<string, string> Tags { get; init; } = new Dictionary<string, string>();
    public string? UserName { get; init; }

    /// <summary>The role behind an assumed-role session, used when matching resource policies.</summary>
    public string? RoleArn { get; init; }

    public static Principal Anonymous { get; } = new() { AccountId = "", Arn = "*", UserId = "anonymous", IsAnonymous = true };

    public static Principal Root(string account) =>
        new() { AccountId = account, Arn = $"arn:aws:iam::{account}:root", UserId = account, IsRoot = true };

    /// <summary>A service acting inside the engine, such as a topic delivering to a queue.</summary>
    public static Principal Service(string name, string account) =>
        new() { AccountId = account, Arn = name + ".amazonaws.com", UserId = name, IsAnonymous = true };
}

public sealed record ResolvedCredential(string SecretKey, string? SessionToken, Principal Principal);

public interface ICredentialStore
{
    /// <summary>Returns null when the access key does not exist, is inactive or has expired.</summary>
    ResolvedCredential? Resolve(string accessKeyId);
}
