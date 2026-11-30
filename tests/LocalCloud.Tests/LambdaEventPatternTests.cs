using System.Text.Json.Nodes;
using LocalCloud.Services.Lambda;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>The filter language of event source mappings.</summary>
public sealed class LambdaEventPatternTests
{
    private static bool Match(string pattern, string evt) => EventPattern.Parse(pattern).Matches(JsonNode.Parse(evt));

    [Theory]
    [InlineData("""{"a":["x"]}""", """{"a":"x"}""", true)]
    [InlineData("""{"a":["x"]}""", """{"a":"y"}""", false)]
    [InlineData("""{"a":["x","y"]}""", """{"a":"y"}""", true)]
    [InlineData("""{"a":[1]}""", """{"a":1.0}""", true)]
    [InlineData("""{"a":[1]}""", """{"a":"1"}""", false)]
    [InlineData("""{"a":[true]}""", """{"a":true}""", true)]
    [InlineData("""{"a":[null]}""", """{"a":null}""", true)]
    [InlineData("""{"a":[null]}""", """{}""", false)]
    [InlineData("""{"a":["x"]}""", """{}""", false)]
    [InlineData("""{"a":["x"]}""", """{"a":["p","x"]}""", true)]
    [InlineData("""{"a":{"b":["1"]}}""", """{"a":{"b":"1"}}""", true)]
    [InlineData("""{"a":{"b":["1"]}}""", """{"a":{"b":"2"}}""", false)]
    [InlineData("""{"a":{"b":["1"]}}""", """{"a":[{"b":"0"},{"b":"1"}]}""", true)]
    [InlineData("""{"a":{"b":["1"]}}""", """{"a":"flat"}""", false)]
    [InlineData("""{"a":["x"],"b":["y"]}""", """{"a":"x","b":"y"}""", true)]
    [InlineData("""{"a":["x"],"b":["y"]}""", """{"a":"x","b":"z"}""", false)]
    public void Literals_and_nesting(string pattern, string evt, bool expected) => Assert.Equal(expected, Match(pattern, evt));

    [Theory]
    [InlineData("""{"a":[{"prefix":"ab"}]}""", """{"a":"abc"}""", true)]
    [InlineData("""{"a":[{"prefix":"ab"}]}""", """{"a":"xab"}""", false)]
    [InlineData("""{"a":[{"prefix":"ab"}]}""", """{"a":5}""", false)]
    [InlineData("""{"a":[{"suffix":".png"}]}""", """{"a":"x.png"}""", true)]
    [InlineData("""{"a":[{"suffix":".png"}]}""", """{"a":"x.PNG"}""", false)]
    [InlineData("""{"a":[{"equals-ignore-case":"Hello"}]}""", """{"a":"hELLO"}""", true)]
    [InlineData("""{"a":[{"prefix":{"equals-ignore-case":"ab"}}]}""", """{"a":"ABc"}""", true)]
    [InlineData("""{"a":[{"wildcard":"a*c*e"}]}""", """{"a":"abcde"}""", true)]
    [InlineData("""{"a":[{"wildcard":"a*c*e"}]}""", """{"a":"abde"}""", false)]
    [InlineData("""{"a":[{"wildcard":"a.c"}]}""", """{"a":"abc"}""", false)]
    [InlineData("""{"a":[{"anything-but":"x"}]}""", """{"a":"y"}""", true)]
    [InlineData("""{"a":[{"anything-but":"x"}]}""", """{"a":"x"}""", false)]
    [InlineData("""{"a":[{"anything-but":["x","y"]}]}""", """{"a":"z"}""", true)]
    [InlineData("""{"a":[{"anything-but":["x","y"]}]}""", """{"a":"y"}""", false)]
    [InlineData("""{"a":[{"anything-but":{"prefix":"pre"}}]}""", """{"a":"other"}""", true)]
    [InlineData("""{"a":[{"anything-but":{"prefix":"pre"}}]}""", """{"a":"prefix"}""", false)]
    [InlineData("""{"a":[{"anything-but":["x"]}]}""", """{}""", false)]
    [InlineData("""{"a":[{"exists":true}]}""", """{"a":1}""", true)]
    [InlineData("""{"a":[{"exists":true}]}""", """{}""", false)]
    [InlineData("""{"a":[{"exists":false}]}""", """{}""", true)]
    [InlineData("""{"a":[{"exists":false}]}""", """{"a":"x"}""", false)]
    public void Content_filters(string pattern, string evt, bool expected) => Assert.Equal(expected, Match(pattern, evt));

    [Theory]
    [InlineData("""{"n":[{"numeric":[">",0]}]}""", """{"n":1}""", true)]
    [InlineData("""{"n":[{"numeric":[">",0]}]}""", """{"n":0}""", false)]
    [InlineData("""{"n":[{"numeric":[">=",0]}]}""", """{"n":0}""", true)]
    [InlineData("""{"n":[{"numeric":[">",0,"<=",5]}]}""", """{"n":5}""", true)]
    [InlineData("""{"n":[{"numeric":[">",0,"<=",5]}]}""", """{"n":6}""", false)]
    [InlineData("""{"n":[{"numeric":["=",3.5]}]}""", """{"n":3.5}""", true)]
    [InlineData("""{"n":[{"numeric":["<",0]}]}""", """{"n":"-1"}""", false)]
    [InlineData("""{"n":[{"numeric":["<",0]},"x"]}""", """{"n":"x"}""", true)]
    public void Numeric_ranges(string pattern, string evt, bool expected) => Assert.Equal(expected, Match(pattern, evt));

    [Theory]
    [InlineData("""{"$or":[{"a":["x"]},{"b":["y"]}]}""", """{"b":"y"}""", true)]
    [InlineData("""{"$or":[{"a":["x"]},{"b":["y"]}]}""", """{"a":"q","b":"q"}""", false)]
    [InlineData("""{"c":["z"],"$or":[{"a":["x"]},{"b":["y"]}]}""", """{"a":"x","c":"z"}""", true)]
    [InlineData("""{"c":["z"],"$or":[{"a":["x"]},{"b":["y"]}]}""", """{"a":"x","c":"w"}""", false)]
    public void Or_alternatives(string pattern, string evt, bool expected) => Assert.Equal(expected, Match(pattern, evt));

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("""{"a":"x"}""")]
    [InlineData("""{"a":[]}""")]
    [InlineData("""{"a":[{"cidr":"10.0.0.0/8"}]}""")]
    [InlineData("""{"a":[{"prefix":1}]}""")]
    [InlineData("""{"a":[{"exists":"yes"}]}""")]
    [InlineData("""{"a":[{"numeric":[">"]}]}""")]
    [InlineData("""{"a":[{"numeric":["~",1]}]}""")]
    [InlineData("""{"a":[{"prefix":"x","suffix":"y"}]}""")]
    [InlineData("""{"$or":[]}""")]
    [InlineData("""{"$or":["x"]}""")]
    public void A_bad_pattern_is_refused_when_it_is_parsed(string pattern) => Assert.Throws<FormatException>(() => EventPattern.Parse(pattern));

    [Fact]
    public void A_pattern_that_is_too_long_or_too_deep_is_refused()
    {
        Assert.Throws<FormatException>(() => EventPattern.Parse("{\"a\":[\"" + new string('x', 5000) + "\"]}"));
        var deep = string.Concat(Enumerable.Repeat("{\"a\":", 12)) + "[\"x\"]" + new string('}', 12);
        Assert.Throws<FormatException>(() => EventPattern.Parse(deep));
    }

    [Fact]
    public void Several_patterns_match_when_any_does_and_none_matches_everything()
    {
        var patterns = new[] { EventPattern.Parse("""{"a":["x"]}"""), EventPattern.Parse("""{"b":["y"]}""") };
        Assert.True(EventPattern.MatchesAny(patterns, JsonNode.Parse("""{"b":"y"}""")));
        Assert.False(EventPattern.MatchesAny(patterns, JsonNode.Parse("""{"c":"z"}""")));
        Assert.True(EventPattern.MatchesAny([], JsonNode.Parse("""{"c":"z"}""")));
    }

    [Fact]
    public void A_wildcard_cannot_be_used_to_hang_the_matcher()
    {
        var pattern = EventPattern.Parse("""{"a":[{"wildcard":"*a*a*a*a*a*a*a*a*a*a*b"}]}""");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(pattern.Matches(JsonNode.Parse("{\"a\":\"" + new string('a', 5000) + "\"}")));
        Assert.True(watch.Elapsed.TotalSeconds < 5, $"matching took {watch.Elapsed.TotalSeconds:F1} seconds");
    }
}
