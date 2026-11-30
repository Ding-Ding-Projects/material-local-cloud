using System.Globalization;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Sns;

/// <summary>
/// Two operations that exist only in this engine and are not part of the AWS API: the delivery status of a topic and a filter
/// policy tester. The console uses them. They are named with a LocalCloud prefix so they can never be mistaken for an AWS call.
/// </summary>
public sealed partial class SnsService
{
    private JsonObject ListDeliveries(AwsContext c, JsonObject b)
    {
        var (t, _, _) = Open(c, b, "LocalCloudListDeliveries");
        var rows = Deliveries(t.Account, t.Region, t.Arn, 200);
        return new JsonObject
        {
            ["Deliveries"] = new JsonArray(rows.Select(r => (JsonNode)new JsonObject
            {
                ["MessageId"] = r.MessageId, ["SubscriptionArn"] = r.Sub, ["Protocol"] = r.Protocol, ["Endpoint"] = r.Endpoint, ["Status"] = r.Status,
                ["Attempts"] = r.Attempts.ToString(CultureInfo.InvariantCulture), ["Error"] = r.Error ?? "",
                ["Created"] = r.Created.ToString(CultureInfo.InvariantCulture), ["NextAttempt"] = r.Status is "PENDING" or "REDRIVE" ? r.NextAt.ToString(CultureInfo.InvariantCulture) : "0",
            }).ToArray()),
        };
    }

    private JsonObject TestFilterPolicy(AwsContext c, JsonObject b)
    {
        Grant(c, "LocalCloudTestFilterPolicy", "*", null, c.AccountId);
        var text = SnsWire.Str(b, "FilterPolicy") ?? "";
        var body = SnsWire.Str(b, "FilterPolicyScope") == "MessageBody";
        if (text.Trim().Length == 0) return new JsonObject { ["Valid"] = "true", ["Error"] = "", ["Matches"] = "true" };
        try
        {
            var policy = SnsFilter.Validate(text, body);
            var matches = body ? SnsFilter.MatchesBody(policy, SnsWire.Str(b, "Message") ?? "") : SnsFilter.MatchesAttributes(policy, SnsRules.Attributes(SnsWire.MessageAttrs(b)));
            return new JsonObject { ["Valid"] = "true", ["Error"] = "", ["Matches"] = matches ? "true" : "false" };
        }
        catch (AwsException e) when (e.Code is "InvalidParameter" or "FilterPolicyLimitExceeded")
        {
            return new JsonObject { ["Valid"] = "false", ["Error"] = e.Message, ["Matches"] = "false" };
        }
    }
}
