using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalCloud.Core;

/// <summary>A parsed policy document. Parsing is strict: an unknown shape is an error, never an allow.</summary>
public sealed class Policy
{
    public sealed record Statement(
        string? Sid, bool Allow,
        IReadOnlyList<string> Actions, bool NotAction,
        IReadOnlyList<string> Resources, bool NotResource,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? Principals, bool NotPrincipal,
        IReadOnlyList<(string Operator, string Key, IReadOnlyList<string> Values)> Conditions);

    public required string Name { get; init; }
    public required IReadOnlyList<Statement> Statements { get; init; }

    public static Policy Parse(string name, string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Malformed("The policy must be an object.");
            foreach (var p in root.EnumerateObject())
                if (p.Name is not ("Version" or "Id" or "Statement")) throw Malformed($"Unknown element {p.Name}.");
            if (root.TryGetProperty("Version", out var version) && version.GetString() is not ("2012-10-17" or "2008-10-17"))
                throw Malformed("The policy version is not supported.");
            if (!root.TryGetProperty("Statement", out var statement)) throw Malformed("Statement is required.");
            var list = statement.ValueKind == JsonValueKind.Array ? statement.EnumerateArray().ToList() : [statement];
            return new Policy { Name = name, Statements = list.Select(ParseStatement).ToList() };
        }
        catch (JsonException e) { throw Malformed(e.Message); }
        catch (InvalidOperationException e) { throw Malformed(e.Message); }
    }

    private static AwsException Malformed(string message) => new("MalformedPolicyDocument", message);

    private static Statement ParseStatement(JsonElement s)
    {
        if (s.ValueKind != JsonValueKind.Object) throw Malformed("A statement must be an object.");
        foreach (var p in s.EnumerateObject())
            if (p.Name is not ("Sid" or "Effect" or "Action" or "NotAction" or "Resource" or "NotResource" or "Principal" or "NotPrincipal" or "Condition"))
                throw Malformed($"Unknown statement element {p.Name}.");
        var effect = s.TryGetProperty("Effect", out var e) ? e.GetString() : null;
        if (effect is not ("Allow" or "Deny")) throw Malformed("Effect must be Allow or Deny.");
        var notAction = s.TryGetProperty("NotAction", out var na);
        if (!notAction && !s.TryGetProperty("Action", out na)) throw Malformed("Action is required.");
        var notResource = s.TryGetProperty("NotResource", out var nr);
        if (!notResource) s.TryGetProperty("Resource", out nr);
        var notPrincipal = s.TryGetProperty("NotPrincipal", out var pr);
        if (!notPrincipal) s.TryGetProperty("Principal", out pr);
        Dictionary<string, IReadOnlyList<string>>? principals = null;
        if (pr.ValueKind == JsonValueKind.String) principals = new() { ["*"] = [pr.GetString()!] };
        else if (pr.ValueKind == JsonValueKind.Object) principals = pr.EnumerateObject().ToDictionary(x => x.Name, x => Strings(x.Value));
        else if (pr.ValueKind != JsonValueKind.Undefined) throw Malformed("Principal has an unsupported shape.");
        var conditions = new List<(string, string, IReadOnlyList<string>)>();
        if (s.TryGetProperty("Condition", out var c))
            foreach (var op in c.EnumerateObject())
                foreach (var key in op.Value.EnumerateObject())
                {
                    if (!Conditions.IsKnown(op.Name)) throw Malformed($"Unknown condition operator {op.Name}.");
                    conditions.Add((op.Name, key.Name, Strings(key.Value)));
                }
        return new Statement(s.TryGetProperty("Sid", out var sid) ? sid.GetString() : null, effect == "Allow",
            Strings(na), notAction, nr.ValueKind == JsonValueKind.Undefined ? [] : Strings(nr), notResource, principals, notPrincipal, conditions);
    }

    private static IReadOnlyList<string> Strings(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Array => e.EnumerateArray().Select(Scalar).ToList(),
        _ => [Scalar(e)],
    };

    private static string Scalar(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString()!,
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Number => e.GetRawText(),
        _ => throw Malformed("Unexpected value type."),
    };
}

public static class Conditions
{
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        "StringEquals", "StringNotEquals", "StringEqualsIgnoreCase", "StringNotEqualsIgnoreCase", "StringLike", "StringNotLike",
        "NumericEquals", "NumericNotEquals", "NumericLessThan", "NumericLessThanEquals", "NumericGreaterThan", "NumericGreaterThanEquals",
        "DateEquals", "DateNotEquals", "DateLessThan", "DateLessThanEquals", "DateGreaterThan", "DateGreaterThanEquals",
        "Bool", "BinaryEquals", "IpAddress", "NotIpAddress", "ArnEquals", "ArnNotEquals", "ArnLike", "ArnNotLike", "Null",
    };

    public static bool IsKnown(string op) => Known.Contains(Base(op));

    private static string Base(string op)
    {
        var name = op.Contains(':') ? op[(op.IndexOf(':') + 1)..] : op;
        return name.EndsWith("IfExists", StringComparison.Ordinal) ? name[..^8] : name;
    }

    public static bool Matches(string op, string key, IReadOnlyList<string> expected, IReadOnlyDictionary<string, IReadOnlyList<string>> context, Func<string, string?> expand)
    {
        var all = op.StartsWith("ForAllValues:", StringComparison.Ordinal);
        var any = op.StartsWith("ForAnyValue:", StringComparison.Ordinal);
        var name = Base(op);
        var present = context.TryGetValue(key, out var actual) && actual.Count > 0;
        if (name == "Null") return expected.Any(v => bool.TryParse(v, out var isNull) && isNull == !present);
        if (!present)
        {
            if (all) return true;
            if (op.EndsWith("IfExists", StringComparison.Ordinal)) return true;
            // Negated operators match when the key is missing.
            return !any && name.Contains("Not", StringComparison.Ordinal);
        }
        var negative = name.Contains("Not", StringComparison.Ordinal);
        var values = expected.Select(v => name is "StringLike" or "StringNotLike" or "StringEquals" or "StringNotEquals" or "ArnLike" or "ArnNotLike" or "ArnEquals" or "ArnNotEquals" ? expand(v) : v).ToList();
        bool One(string a) => negative
            ? values.All(v => v is not null && !Test(name, a, v))
            : values.Any(v => v is not null && Test(name, a, v));
        if (all) return actual!.All(One);
        if (any) return actual!.Any(One);
        return One(actual![0]);
    }

    private static bool Test(string name, string actual, string expected) => name.Replace("Not", "", StringComparison.Ordinal) switch
    {
        "StringEquals" => actual == expected,
        "StringEqualsIgnoreCase" => string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase),
        "StringLike" => Wildcard.Match(expected, actual),
        "ArnEquals" or "ArnLike" => Wildcard.MatchArn(expected, actual),
        "Bool" => string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase),
        "BinaryEquals" => actual == expected,
        "IpAddress" => InRange(actual, expected),
        var n when n.StartsWith("Numeric", StringComparison.Ordinal) =>
            decimal.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out var a) &&
            decimal.TryParse(expected, NumberStyles.Float, CultureInfo.InvariantCulture, out var b) && Compare(n[7..], a.CompareTo(b)),
        var n when n.StartsWith("Date", StringComparison.Ordinal) =>
            Date(actual) is { } a && Date(expected) is { } b && Compare(n[4..], a.CompareTo(b)),
        _ => false,
    };

    private static bool Compare(string kind, int order) => kind switch
    {
        "Equals" => order == 0,
        "LessThan" => order < 0,
        "LessThanEquals" => order <= 0,
        "GreaterThan" => order > 0,
        "GreaterThanEquals" => order >= 0,
        _ => false,
    };

    private static DateTimeOffset? Date(string text)
    {
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds is > -62135596800 and < 253402300800)
            return DateTimeOffset.FromUnixTimeSeconds(seconds);
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;
    }

    private static bool InRange(string address, string range)
    {
        if (!IPAddress.TryParse(address, out var ip)) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (!range.Contains('/')) return IPAddress.TryParse(range, out var single) && single.Equals(ip);
        return IPNetwork.TryParse(range, out var network) && network.Contains(ip);
    }
}

public static class Wildcard
{
    public static bool Match(string pattern, string text, bool ignoreCase = false)
    {
        // Linear two-pointer matching, so no pattern can cause runaway time.
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] == '*') { star = p++; mark = t; continue; }
            if (p < pattern.Length && (pattern[p] == '?' || Same(pattern[p], text[t], ignoreCase))) { p++; t++; continue; }
            if (star < 0) return false;
            p = star + 1;
            t = ++mark;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }

    /// <summary>Matches colon-separated parts one by one, so a wildcard in one part cannot swallow the next.</summary>
    public static bool MatchArn(string pattern, string arn)
    {
        if (pattern == "*") return true;
        var left = pattern.Split(':', 6);
        var right = arn.Split(':', 6);
        if (left.Length != 6 || right.Length != 6) return Match(pattern, arn);
        for (var i = 0; i < 6; i++) if (!Match(left[i], right[i])) return false;
        return true;
    }

    private static bool Same(char a, char b, bool ignoreCase) =>
        a == b || ignoreCase && char.ToLowerInvariant(a) == char.ToLowerInvariant(b);
}

public enum Effect { ImplicitDeny, ExplicitDeny, Allow }

public sealed record Decision(Effect Effect, IReadOnlyList<string> Trace)
{
    public bool Allowed => Effect == Effect.Allow;
}

public sealed record AuthorizationRequest
{
    public required Principal Principal { get; init; }
    public required string Action { get; init; }
    public required string Resource { get; init; }
    public Policy? ResourcePolicy { get; init; }
    public string? ResourceAccount { get; init; }
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Context { get; init; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>True for resources such as keys and role trust, where only the resource policy opens access.</summary>
    public bool ResourcePolicyRequired { get; init; }
}

/// <summary>Evaluates identity, boundary, session and resource policies in the published order.</summary>
public static partial class PolicyEvaluator
{
    public static Decision Evaluate(AuthorizationRequest request)
    {
        var trace = new List<string>();
        var principal = request.Principal;

        Effect Run(IEnumerable<Policy> policies, string kind, bool resourcePolicy)
        {
            var result = Effect.ImplicitDeny;
            foreach (var policy in policies)
                for (var i = 0; i < policy.Statements.Count; i++)
                {
                    var s = policy.Statements[i];
                    if (!Applies(s, request, resourcePolicy)) continue;
                    var label = $"{kind} {policy.Name} statement {s.Sid ?? i.ToString(CultureInfo.InvariantCulture)}";
                    if (!s.Allow) { trace.Add("Explicit deny by " + label); return Effect.ExplicitDeny; }
                    trace.Add("Allow by " + label);
                    result = Effect.Allow;
                }
            return result;
        }

        var resource = request.ResourcePolicy is null ? Effect.ImplicitDeny : Run([request.ResourcePolicy], "resource policy", true);
        if (resource == Effect.ExplicitDeny) return new(Effect.ExplicitDeny, trace);
        if (principal.IsRoot)
        {
            var foreign = request.ResourceAccount is { Length: > 0 } owner && owner != principal.AccountId;
            if (request.ResourcePolicyRequired || foreign)
            {
                if (resource != Effect.Allow) trace.Add("No resource policy allows the account root");
                return new(resource, trace);
            }
            trace.Add("Account root");
            return new(Effect.Allow, trace);
        }

        var identity = Run(principal.IdentityPolicies, "identity policy", false);
        if (identity == Effect.ExplicitDeny) return new(Effect.ExplicitDeny, trace);
        var boundary = principal.Boundary is null ? Effect.Allow : Run([principal.Boundary], "permissions boundary", false);
        if (boundary == Effect.ExplicitDeny) return new(Effect.ExplicitDeny, trace);
        var session = principal.SessionPolicies is null ? Effect.Allow : Run(principal.SessionPolicies, "session policy", false);
        if (session == Effect.ExplicitDeny) return new(Effect.ExplicitDeny, trace);

        var identityAllows = identity == Effect.Allow && boundary == Effect.Allow && session == Effect.Allow;
        if (identity == Effect.Allow && boundary != Effect.Allow) trace.Add("The permissions boundary does not allow the action");
        if (identity == Effect.Allow && session != Effect.Allow) trace.Add("The session policy does not allow the action");

        var crossAccount = request.ResourceAccount is { Length: > 0 } account && account != principal.AccountId && !principal.IsAnonymous;
        bool allowed;
        if (principal.IsAnonymous) allowed = resource == Effect.Allow;
        else if (crossAccount) allowed = identityAllows && resource == Effect.Allow;
        else if (request.ResourcePolicyRequired) allowed = resource == Effect.Allow && session == Effect.Allow && boundary == Effect.Allow;
        else allowed = identityAllows || resource == Effect.Allow && session == Effect.Allow && boundary == Effect.Allow;
        if (!allowed) trace.Add("No policy allows the action");
        return new(allowed ? Effect.Allow : Effect.ImplicitDeny, trace);
    }

    private static bool Applies(Policy.Statement s, AuthorizationRequest r, bool resourcePolicy)
    {
        if (s.Actions.Any(a => Wildcard.Match(a, r.Action, true)) == s.NotAction) return false;
        string? Expand(string v) => ExpandVariables(v, r);
        if (s.Resources.Count > 0)
        {
            var hit = s.Resources.Any(x => Expand(x) is { } pattern && Wildcard.MatchArn(pattern, r.Resource));
            if (hit == s.NotResource) return false;
        }
        else if (!resourcePolicy) return false;
        if (resourcePolicy)
        {
            if (s.Principals is null) return false;
            if (MatchesPrincipal(s.Principals, r.Principal) == s.NotPrincipal) return false;
        }
        return s.Conditions.All(c => Conditions.Matches(c.Operator, c.Key, c.Values, r.Context, Expand));
    }

    private static bool MatchesPrincipal(IReadOnlyDictionary<string, IReadOnlyList<string>> principals, Principal caller)
    {
        foreach (var (kind, values) in principals)
            foreach (var value in values)
            {
                if (value == "*" && kind is "*" or "AWS" && value == "*") return true;
                if (kind == "AWS" && !caller.IsAnonymous)
                {
                    if (value == caller.AccountId || value == $"arn:aws:iam::{caller.AccountId}:root") return true;
                    if (value == caller.Arn || value == caller.RoleArn) return true;
                }
                if (kind == "Service" && caller.IsAnonymous && value == caller.Arn) return true;
                if (kind == "Federated" && value == caller.Arn) return true;
            }
        return false;
    }

    private static string? ExpandVariables(string text, AuthorizationRequest r)
    {
        if (!text.Contains("${", StringComparison.Ordinal)) return text;
        var failed = false;
        var result = Variable().Replace(text, m =>
        {
            var name = m.Groups[1].Value;
            if (name is "*" or "?" or "$") return name;
            var (key, fallback) = name.Contains(',') ? (name[..name.IndexOf(',')].Trim(), name[(name.IndexOf(',') + 1)..].Trim().Trim('\'')) : (name, null);
            if (r.Context.TryGetValue(key, out var values) && values.Count == 1) return values[0];
            if (fallback is null) failed = true;
            return fallback ?? "";
        });
        return failed ? null : result;
    }

    [GeneratedRegex(@"\$\{([^}]+)\}")]
    private static partial Regex Variable();
}
