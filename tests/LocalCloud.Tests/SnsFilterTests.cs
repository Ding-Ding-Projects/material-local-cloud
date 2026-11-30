using System.Text.Json.Nodes;
using Amazon.SimpleNotificationService.Model;
using LocalCloud.Core;
using LocalCloud.Services.Sns;
using Xunit;
using SnsAttribute = Amazon.SimpleNotificationService.Model.MessageAttributeValue;

namespace LocalCloud.Tests;

public sealed class SnsFilterTests : SnsTestBase
{
    private static MessageAttr S(string v) => new("String", v);
    private static MessageAttr N(string v) => new("Number", v);
    private static MessageAttr A(string json) => new("String.Array", json);

    private static bool Attr(string policy, params (string Name, MessageAttr Value)[] attributes) =>
        SnsFilter.MatchesAttributes(SnsFilter.Validate(policy, false), attributes.ToDictionary(a => a.Name, a => a.Value));

    public static IEnumerable<object[]> AttributeCases() =>
    [
        // exact strings and lists
        ["""{"c":["red"]}""", "c=String:red", true],
        ["""{"c":["red"]}""", "c=String:blue", false],
        ["""{"c":["red","blue"]}""", "c=String:blue", true],
        ["""{"c":["red"]}""", "", false],
        ["""{"c":["red"],"s":["m"]}""", "c=String:red;s=String:m", true],
        ["""{"c":["red"],"s":["m"]}""", "c=String:red;s=String:l", false],
        ["""{}""", "c=String:red", true],
        // numbers
        ["""{"n":[5]}""", "n=Number:5", true],
        ["""{"n":[5]}""", "n=Number:5.0", true],
        ["""{"n":[5]}""", "n=String:5", false],
        ["""{"n":[{"numeric":["=",5]}]}""", "n=Number:5", true],
        ["""{"n":[{"numeric":[">",5]}]}""", "n=Number:5", false],
        ["""{"n":[{"numeric":[">=",5]}]}""", "n=Number:5", true],
        ["""{"n":[{"numeric":["<",5]}]}""", "n=Number:4.99", true],
        ["""{"n":[{"numeric":["<=",5]}]}""", "n=Number:5.1", false],
        ["""{"n":[{"numeric":[">",0,"<=",10]}]}""", "n=Number:10", true],
        ["""{"n":[{"numeric":[">",0,"<=",10]}]}""", "n=Number:0", false],
        ["""{"n":[{"numeric":[">",0,"<=",10]}]}""", "n=Number:11", false],
        ["""{"n":[{"numeric":[">",0]}]}""", "n=String:7", false],
        // prefix, suffix, case, wildcard
        ["""{"p":[{"prefix":"ab"}]}""", "p=String:abc", true],
        ["""{"p":[{"prefix":"ab"}]}""", "p=String:xab", false],
        ["""{"p":[{"suffix":"yz"}]}""", "p=String:xyz", true],
        ["""{"p":[{"suffix":"yz"}]}""", "p=String:yzx", false],
        ["""{"p":[{"equals-ignore-case":"AbC"}]}""", "p=String:aBc", true],
        ["""{"p":[{"equals-ignore-case":"AbC"}]}""", "p=String:abd", false],
        ["""{"p":[{"wildcard":"a*c"}]}""", "p=String:abbbc", true],
        ["""{"p":[{"wildcard":"a*c"}]}""", "p=String:abbbd", false],
        ["""{"p":[{"wildcard":"*mid*"}]}""", "p=String:amidb", true],
        ["""{"p":[{"wildcard":"a*b*c"}]}""", "p=String:a1b2c", true],
        ["""{"p":[{"wildcard":"a*b*c"}]}""", "p=String:acb", false],
        // anything-but
        ["""{"c":[{"anything-but":"red"}]}""", "c=String:blue", true],
        ["""{"c":[{"anything-but":"red"}]}""", "c=String:red", false],
        ["""{"c":[{"anything-but":"red"}]}""", "", false],
        ["""{"c":[{"anything-but":["red","blue"]}]}""", "c=String:green", true],
        ["""{"c":[{"anything-but":["red","blue"]}]}""", "c=String:blue", false],
        ["""{"c":[{"anything-but":{"prefix":"re"}}]}""", "c=String:blue", true],
        ["""{"c":[{"anything-but":{"prefix":"re"}}]}""", "c=String:red", false],
        ["""{"c":[{"anything-but":{"suffix":"ed"}}]}""", "c=String:red", false],
        ["""{"n":[{"anything-but":5}]}""", "n=Number:6", true],
        ["""{"n":[{"anything-but":[5,6]}]}""", "n=Number:6", false],
        // exists
        ["""{"c":[{"exists":true}]}""", "c=String:x", true],
        ["""{"c":[{"exists":true}]}""", "", false],
        ["""{"c":[{"exists":false}]}""", "", true],
        ["""{"c":[{"exists":false}]}""", "c=String:x", false],
        // cidr
        ["""{"ip":[{"cidr":"10.0.0.0/24"}]}""", "ip=String:10.0.0.77", true],
        ["""{"ip":[{"cidr":"10.0.0.0/24"}]}""", "ip=String:10.0.1.77", false],
        ["""{"ip":[{"cidr":"10.0.0.0/24"}]}""", "ip=String:not-an-ip", false],
        ["""{"ip":[{"cidr":"2001:db8::/32"}]}""", "ip=String:2001:db8::1", true],
        // string arrays
        ["""{"t":["a"]}""", """t=String.Array:["a","b"]""", true],
        ["""{"t":["c"]}""", """t=String.Array:["a","b"]""", false],
        ["""{"t":[1]}""", """t=String.Array:[1,"x"]""", true],
        ["""{"t":[true]}""", """t=String.Array:[true]""", true],
        ["""{"t":[null]}""", """t=String.Array:[null]""", true],
        ["""{"t":[{"anything-but":"a"}]}""", """t=String.Array:["b","c"]""", true],
        ["""{"t":[{"anything-but":"a"}]}""", """t=String.Array:["a","c"]""", false],
        // or
        ["""{"$or":[{"a":["1"]},{"b":["2"]}]}""", "a=String:1", true],
        ["""{"$or":[{"a":["1"]},{"b":["2"]}]}""", "b=String:2", true],
        ["""{"$or":[{"a":["1"]},{"b":["2"]}]}""", "a=String:9;b=String:9", false],
        ["""{"c":["x"],"$or":[{"a":["1"]},{"b":["2"]}]}""", "c=String:x;b=String:2", true],
        ["""{"c":["x"],"$or":[{"a":["1"]},{"b":["2"]}]}""", "b=String:2", false],
        // a rule list is an or, and several rule kinds can share a key
        ["""{"p":[{"prefix":"a"},"zzz",{"numeric":[">",1]}]}""", "p=String:zzz", true],
        ["""{"p":[{"prefix":"a"},"zzz"]}""", "p=String:bbb", false],
        // binary values never match a value rule
        ["""{"b":["x"]}""", "b=Binary:eA==", false],
    ];

    [Theory]
    [MemberData(nameof(AttributeCases))]
    public void Attribute_policies_match_as_documented(string policy, string attributes, bool expected)
    {
        var parsed = attributes.Length == 0 ? [] : attributes.Split(';').Select(a =>
        {
            var name = a[..a.IndexOf('=')];
            var rest = a[(a.IndexOf('=') + 1)..];
            var type = rest[..rest.IndexOf(':')];
            return (name, new MessageAttr(type, rest[(rest.IndexOf(':') + 1)..]));
        }).ToArray();
        Assert.Equal(expected, Attr(policy, parsed));
    }

    public static IEnumerable<object[]> BodyCases() =>
    [
        ["""{"a":["x"]}""", """{"a":"x"}""", true],
        ["""{"a":["x"]}""", """{"a":"y"}""", false],
        ["""{"a":["x"]}""", """{"a":["y","x"]}""", true],
        ["""{"a":{"b":["x"]}}""", """{"a":{"b":"x"}}""", true],
        ["""{"a":{"b":["x"]}}""", """{"a":{"b":"y"}}""", false],
        ["""{"a":{"b":["x"]}}""", """{"a":"x"}""", false],
        ["""{"a":{"b":["x"]}}""", """{"a":[{"b":"y"},{"b":"x"}]}""", true],
        ["""{"a":{"b":{"c":[1]}}}""", """{"a":{"b":{"c":1}}}""", true],
        ["""{"a":[true]}""", """{"a":true}""", true],
        ["""{"a":[false]}""", """{"a":true}""", false],
        ["""{"a":[null]}""", """{"a":null}""", true],
        ["""{"a":[{"exists":true}]}""", """{"a":null}""", true],
        ["""{"a":[{"exists":false}]}""", """{"b":1}""", true],
        ["""{"a":[{"numeric":[">",1]}]}""", """{"a":2}""", true],
        ["""{"a":[{"numeric":[">",1]}]}""", """{"a":"2"}""", false],
        ["""{"a":["x"]}""", "not json", false],
        ["""{"a":["x"]}""", "[1,2]", false],
        ["""{"a":["x"],"b":["y"]}""", """{"a":"x","b":"y"}""", true],
        ["""{"a":["x"],"b":["y"]}""", """{"a":"x"}""", false],
        ["""{"$or":[{"a":["x"]},{"b":{"c":["y"]}}]}""", """{"b":{"c":"y"}}""", true],
        ["""{"a":[{"prefix":"x"}]}""", """{"a":"xy"}""", true],
        ["""{"a":[{"anything-but":"x"}]}""", """{"a":"y"}""", true],
    ];

    [Theory]
    [MemberData(nameof(BodyCases))]
    public void Body_policies_match_as_documented(string policy, string body, bool expected) =>
        Assert.Equal(expected, SnsFilter.MatchesBody(SnsFilter.Validate(policy, true), body));

    [Theory]
    [InlineData("{bad")]
    [InlineData("[1]")]
    [InlineData("""{"a":"x"}""")]
    [InlineData("""{"a":[]}""")]
    [InlineData("""{"a":[{"prefix":1}]}""")]
    [InlineData("""{"a":[{"nope":"x"}]}""")]
    [InlineData("""{"a":[{"prefix":"x","suffix":"y"}]}""")]
    [InlineData("""{"a":[{"numeric":["~",1]}]}""")]
    [InlineData("""{"a":[{"numeric":[">",5,"<",3]}]}""")]
    [InlineData("""{"a":[{"numeric":["<",5,">",3]}]}""")]
    [InlineData("""{"a":[{"numeric":[">"]}]}""")]
    [InlineData("""{"a":[{"exists":"yes"}]}""")]
    [InlineData("""{"a":[{"cidr":"10.0.0.0/99"}]}""")]
    [InlineData("""{"a":[{"wildcard":"a**b"}]}""")]
    [InlineData("""{"a":[{"anything-but":[]}]}""")]
    [InlineData("""{"a":[{"anything-but":["x",1]}]}""")]
    [InlineData("""{"a":[{"anything-but":{"prefix":1}}]}""")]
    [InlineData("""{"$or":[]}""")]
    [InlineData("""{"$or":["x"]}""")]
    [InlineData("""{"a":[["x"]]}""")]
    public void Invalid_policies_are_refused_with_a_parameter_error(string policy)
    {
        var e = Assert.Throws<AwsException>(() => SnsFilter.Validate(policy, false));
        Assert.Equal("InvalidParameter", e.Code);
    }

    [Fact]
    public void Nested_objects_are_only_valid_for_the_body_scope()
    {
        Assert.Throws<AwsException>(() => SnsFilter.Validate("""{"a":{"b":["x"]}}""", false));
        SnsFilter.Validate("""{"a":{"b":["x"]}}""", true);
    }

    [Fact]
    public void The_published_limits_are_enforced()
    {
        SnsFilter.Validate("""{"a":["1"],"b":["1"],"c":["1"],"d":["1"],"e":["1"]}""", false);
        Assert.Equal("FilterPolicyLimitExceeded", Assert.Throws<AwsException>(() => SnsFilter.Validate("""{"a":["1"],"b":["1"],"c":["1"],"d":["1"],"e":["1"],"f":["1"]}""", false)).Code);
        string Values(int n) => string.Join(",", Enumerable.Range(0, n).Select(i => "\"v" + i + "\""));
        SnsFilter.Validate("{\"a\":[" + Values(150) + "]}", false);
        Assert.Equal("FilterPolicyLimitExceeded", Assert.Throws<AwsException>(() => SnsFilter.Validate("{\"a\":[" + Values(151) + "]}", false)).Code);
        Assert.Equal("FilterPolicyLimitExceeded", Assert.Throws<AwsException>(() => SnsFilter.Validate("{\"a\":[" + Values(13) + "],\"b\":[" + Values(13) + "]}", false)).Code);
        Assert.Equal("FilterPolicyLimitExceeded", Assert.Throws<AwsException>(() => SnsFilter.Validate("{\"a\":[\"" + new string('x', 262200) + "\"]}", false)).Code);
        Assert.Equal("InvalidParameter", Assert.Throws<AwsException>(() => SnsFilter.Validate("""{"a":{"b":{"c":{"d":{"e":{"f":["x"]}}}}}}""", true)).Code);
        SnsFilter.Validate("""{"a":{"b":{"c":{"d":{"e":["x"]}}}}}""", true);
    }

    [Theory]
    [InlineData("a*c", "ac", true)]
    [InlineData("a*c", "abc", true)]
    [InlineData("a*c", "ab", false)]
    [InlineData("*", "", true)]
    [InlineData("**x", "x", true)]
    [InlineData("abc", "abc", true)]
    [InlineData("abc", "abcd", false)]
    [InlineData("a*a*a", "aa", false)]
    [InlineData("a*a*a", "aaa", true)]
    public void Wildcards_match_without_overlap(string pattern, string text, bool expected) =>
        Assert.Equal(expected, SnsFilter.WildcardMatch(pattern, text));

    [Fact]
    public void Random_policies_and_messages_never_crash_and_agree_with_a_plain_oracle()
    {
        var random = new Random(20261130);
        var values = new[] { "a", "b", "c", "ab", "" };
        for (var round = 0; round < 3000; round++)
        {
            var names = new[] { "k1", "k2", "k3" }.Where(_ => random.Next(3) > 0).DefaultIfEmpty("k1").ToList();
            var policy = new JsonObject();
            var wanted = new Dictionary<string, string[]>();
            foreach (var n in names)
            {
                var picks = values.Where(_ => random.Next(2) == 0).DefaultIfEmpty("a").Distinct().ToArray();
                wanted[n] = picks;
                policy[n] = new JsonArray(picks.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());
            }
            var message = new Dictionary<string, MessageAttr>();
            foreach (var n in new[] { "k1", "k2", "k3" }) if (random.Next(3) > 0) message[n] = S(values[random.Next(values.Length)]);
            var expected = wanted.All(p => message.TryGetValue(p.Key, out var v) && p.Value.Contains(v.Value));
            Assert.Equal(expected, SnsFilter.MatchesAttributes(SnsFilter.Validate(policy.ToJsonString(), false), message));
        }
        // Arbitrary text and shapes are either refused with a parameter error or evaluated, never anything else.
        var pieces = new[] { "{", "}", "[", "]", ",", ":", "\"a\"", "\"$or\"", "\"prefix\"", "1", "true", "null", "\"numeric\"", "\">\"" };
        for (var round = 0; round < 3000; round++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(1, 14)).Select(_ => pieces[random.Next(pieces.Length)]));
            try { SnsFilter.MatchesAttributes(SnsFilter.Validate(text, round % 2 == 0), new Dictionary<string, MessageAttr> { ["a"] = S("a") }); }
            catch (AwsException e) { Assert.True(e.Code is "InvalidParameter" or "FilterPolicyLimitExceeded"); }
        }
    }

    [Fact]
    public async Task A_filter_policy_decides_what_each_queue_receives()
    {
        var topic = await TopicAsync("filtered");
        var (red, _, _) = await SubscribedQueueAsync(topic, "red", new() { ["FilterPolicy"] = """{"color":["red"]}""", ["RawMessageDelivery"] = "true" });
        var (any, _, _) = await SubscribedQueueAsync(topic, "any", new() { ["RawMessageDelivery"] = "true" });
        var (body, _, _) = await SubscribedQueueAsync(topic, "body", new() { ["FilterPolicy"] = """{"kind":["order"]}""", ["FilterPolicyScope"] = "MessageBody", ["RawMessageDelivery"] = "true" });
        var sns = Sns();
        await sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = """{"kind":"order"}""", MessageAttributes = new() { ["color"] = new SnsAttribute { DataType = "String", StringValue = "red" } } });
        await sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = """{"kind":"other"}""", MessageAttributes = new() { ["color"] = new SnsAttribute { DataType = "String", StringValue = "blue" } } });
        await sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = "plain text" });
        Assert.Single(await DrainAsync(red, 1, 2));
        Assert.Equal(3, (await DrainAsync(any, 3)).Count);
        Assert.Single(await DrainAsync(body, 1, 2));
    }
}
