using System.Text.Json.Nodes;
using Amazon.EventBridge.Model;
using LocalCloud.Core;
using LocalCloud.Services.Events;
using Xunit;

namespace LocalCloud.Tests;

public sealed class EventsPatternTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    public async Task InitializeAsync() => _engine = await EngineFixture.StartAsync();
    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private const string Sample = """
        {"version":"0","id":"e1","detail-type":"Order Placed","source":"shop.orders","account":"000000000000","time":"2026-11-30T10:00:00Z","region":"us-east-1",
         "resources":["arn:aws:shop:::order/1","arn:aws:shop:::order/2"],
         "detail":{"state":"Paid","amount":42.5,"count":3,"tags":["a","b"],"customer":{"name":"Ann","tier":"gold"},"ip":"10.1.2.3","note":null,"flag":true,"lines":[{"sku":"x1","qty":1},{"sku":"y2","qty":5}]}}
        """;

    private static bool Matches(string pattern, string? subject = null) => EventPattern.Parse(pattern).Matches((JsonObject)JsonNode.Parse(subject ?? Sample)!);

    [Theory]
    [InlineData("""{"source":["shop.orders"]}""", true)]
    [InlineData("""{"source":["other","shop.orders"]}""", true)]
    [InlineData("""{"source":["other"]}""", false)]
    [InlineData("""{"source":["shop.orders"],"detail-type":["Order Placed"]}""", true)]
    [InlineData("""{"source":["shop.orders"],"detail-type":["Nope"]}""", false)]
    [InlineData("""{"detail":{"state":["Paid"]}}""", true)]
    [InlineData("""{"detail":{"state":["paid"]}}""", false)]
    [InlineData("""{"detail":{"customer":{"tier":["gold"]}}}""", true)]
    [InlineData("""{"detail":{"customer":{"tier":["silver"]}}}""", false)]
    [InlineData("""{"detail":{"tags":["b"]}}""", true)]
    [InlineData("""{"detail":{"tags":["z"]}}""", false)]
    [InlineData("""{"resources":["arn:aws:shop:::order/2"]}""", true)]
    [InlineData("""{"detail":{"amount":[42.5]}}""", true)]
    [InlineData("""{"detail":{"amount":[42]}}""", false)]
    [InlineData("""{"detail":{"flag":[true]}}""", true)]
    [InlineData("""{"detail":{"flag":[false]}}""", false)]
    [InlineData("""{"detail":{"note":[null]}}""", true)]
    [InlineData("""{"detail":{"state":[null]}}""", false)]
    [InlineData("""{"detail":{"lines":{"sku":["y2"]}}}""", true)]
    [InlineData("""{"detail":{"lines":{"sku":["x1"],"qty":[5]}}}""", false)]
    public void Exact_values_nesting_and_arrays_match_the_way_the_service_does(string pattern, bool expected) => Assert.Equal(expected, Matches(pattern));

    [Theory]
    [InlineData("""{"detail":{"state":[{"prefix":"Pa"}]}}""", true)]
    [InlineData("""{"detail":{"state":[{"prefix":"aid"}]}}""", false)]
    [InlineData("""{"detail":{"state":[{"suffix":"id"}]}}""", true)]
    [InlineData("""{"detail":{"state":[{"prefix":{"equals-ignore-case":"pa"}}]}}""", true)]
    [InlineData("""{"detail":{"state":[{"equals-ignore-case":"PAID"}]}}""", true)]
    [InlineData("""{"detail":{"state":[{"wildcard":"P*d"}]}}""", true)]
    [InlineData("""{"detail":{"state":[{"wildcard":"P*x"}]}}""", false)]
    [InlineData("""{"detail":{"state":[{"anything-but":"Open"}]}}""", true)]
    [InlineData("""{"detail":{"state":[{"anything-but":"Paid"}]}}""", false)]
    [InlineData("""{"detail":{"state":[{"anything-but":["Open","Paid"]}]}}""", false)]
    [InlineData("""{"detail":{"state":[{"anything-but":{"prefix":"Pa"}}]}}""", false)]
    [InlineData("""{"detail":{"state":[{"anything-but":{"prefix":"Op"}}]}}""", true)]
    [InlineData("""{"detail":{"state":[{"anything-but":{"wildcard":"*aid"}}]}}""", false)]
    [InlineData("""{"detail":{"count":[{"anything-but":[1,2]}]}}""", true)]
    [InlineData("""{"detail":{"count":[{"anything-but":3}]}}""", false)]
    [InlineData("""{"detail":{"missing":[{"anything-but":"x"}]}}""", false)]
    [InlineData("""{"detail":{"amount":[{"numeric":[">",40]}]}}""", true)]
    [InlineData("""{"detail":{"amount":[{"numeric":[">",42.5]}]}}""", false)]
    [InlineData("""{"detail":{"amount":[{"numeric":[">=",42.5,"<",50]}]}}""", true)]
    [InlineData("""{"detail":{"amount":[{"numeric":[">",0,"<=",42]}]}}""", false)]
    [InlineData("""{"detail":{"count":[{"numeric":["=",3]}]}}""", true)]
    [InlineData("""{"detail":{"state":[{"numeric":[">",1]}]}}""", false)]
    [InlineData("""{"detail":{"state":[{"exists":true}]}}""", true)]
    [InlineData("""{"detail":{"state":[{"exists":false}]}}""", false)]
    [InlineData("""{"detail":{"missing":[{"exists":false}]}}""", true)]
    [InlineData("""{"detail":{"missing":[{"exists":true}]}}""", false)]
    [InlineData("""{"detail":{"customer":{"phone":[{"exists":false}]}}}""", true)]
    [InlineData("""{"detail":{"ghost":{"phone":[{"exists":false}]}}}""", true)]
    [InlineData("""{"detail":{"note":[{"exists":true}]}}""", true)]
    [InlineData("""{"detail":{"ip":[{"cidr":"10.1.0.0/16"}]}}""", true)]
    [InlineData("""{"detail":{"ip":[{"cidr":"192.168.0.0/16"}]}}""", false)]
    [InlineData("""{"detail":{"state":["Open",{"prefix":"Pa"}]}}""", true)]
    [InlineData("""{"$or":[{"source":["a"]},{"detail":{"state":["Paid"]}}]}""", true)]
    [InlineData("""{"$or":[{"source":["a"]},{"detail":{"state":["Open"]}}]}""", false)]
    [InlineData("""{"source":["shop.orders"],"detail":{"$or":[{"state":["Open"]},{"count":[3]}]}}""", true)]
    public void Operators_match_the_way_the_service_does(string pattern, bool expected) => Assert.Equal(expected, Matches(pattern));

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"source":"x"}""")]
    [InlineData("""{"source":[]}""")]
    [InlineData("""{"detail":{"a":[{"prefix":5}]}}""")]
    [InlineData("""{"detail":{"a":[{"unknown":"x"}]}}""")]
    [InlineData("""{"detail":{"a":[{"prefix":"x","suffix":"y"}]}}""")]
    [InlineData("""{"detail":{"a":[{"numeric":["<>",3]}]}}""")]
    [InlineData("""{"detail":{"a":[{"numeric":[">",5,"<",3]}]}}""")]
    [InlineData("""{"detail":{"a":[{"numeric":[">",1,">",2]}]}}""")]
    [InlineData("""{"detail":{"a":[{"numeric":[">"]}]}}""")]
    [InlineData("""{"detail":{"a":[{"exists":"yes"}]}}""")]
    [InlineData("""{"detail":{"a":[{"cidr":"10.0.0.0/99"}]}}""")]
    [InlineData("""{"detail":{"a":[{"wildcard":"a**b"}]}}""")]
    [InlineData("""{"detail":{"a":[{"anything-but":{"prefix":3}}]}}""")]
    [InlineData("""{"detail":{"a":[{"anything-but":[]}]}}""")]
    [InlineData("""{"$or":[]}""")]
    [InlineData("""{"$or":["x"]}""")]
    public void A_malformed_pattern_is_refused_when_it_is_parsed(string pattern)
    {
        var e = Assert.Throws<AwsException>(() => EventPattern.Parse(pattern));
        Assert.Equal("InvalidEventPatternException", e.Code);
    }

    [Fact]
    public void Patterns_that_are_too_deep_or_too_long_are_refused()
    {
        var deep = string.Concat(Enumerable.Repeat("{\"a\":", 30)) + "[1]" + new string('}', 30);
        Assert.Throws<AwsException>(() => EventPattern.Parse(deep));
        Assert.Throws<AwsException>(() => EventPattern.Parse("{\"a\":[\"" + new string('x', 5000) + "\"]}"));
    }

    [Fact]
    public void Random_text_never_causes_anything_but_a_pattern_error()
    {
        var random = new Random(11);
        const string alphabet = "{}[]\":,abc01 .-$_nulltruefalsprefixnumeric<>=";
        for (var i = 0; i < 600; i++)
        {
            var text = new string(Enumerable.Range(0, random.Next(1, 60)).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
            try { EventPattern.Parse(text).Matches((JsonObject)JsonNode.Parse(Sample)!); }
            catch (AwsException e) { Assert.Equal("InvalidEventPatternException", e.Code); }
        }
    }

    [Fact]
    public async Task TestEventPattern_answers_over_the_wire_and_checks_both_inputs()
    {
        using var events = _engine.Events();
        Assert.True((await events.TestEventPatternAsync(new TestEventPatternRequest { Event = Sample, EventPattern = """{"detail":{"amount":[{"numeric":[">",40]}]}}""" })).Result);
        Assert.False((await events.TestEventPatternAsync(new TestEventPatternRequest { Event = Sample, EventPattern = """{"source":["other"]}""" })).Result);
        Assert.Equal("InvalidEventPatternException", await EventsKit.CodeAsync(() => events.TestEventPatternAsync(new TestEventPatternRequest { Event = Sample, EventPattern = """{"source":"x"}""" })));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.TestEventPatternAsync(new TestEventPatternRequest { Event = """{"source":"x"}""", EventPattern = """{"source":["x"]}""" })));
        Assert.Equal("ValidationException", await EventsKit.CodeAsync(() => events.TestEventPatternAsync(new TestEventPatternRequest { Event = "nope", EventPattern = """{"source":["x"]}""" })));
    }
}
