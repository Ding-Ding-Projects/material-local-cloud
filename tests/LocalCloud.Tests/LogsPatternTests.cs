using LocalCloud.Core;
using LocalCloud.Services.Logs;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>The filter pattern language and the Insights parser, tested without a running engine.</summary>
public sealed class LogsPatternTests
{
    [Theory]
    [InlineData("", "anything", true)]
    [InlineData("ERROR", "ERROR happened", true)]
    [InlineData("ERROR", "an ERROR", true)]
    [InlineData("ERROR", "ERRORS", false)]
    [InlineData("ERROR", "error", false)]
    [InlineData("ERROR WARN", "WARN and ERROR", true)]
    [InlineData("ERROR WARN", "only ERROR", false)]
    [InlineData("?ERROR ?WARN", "just WARN", true)]
    [InlineData("?ERROR ?WARN", "just INFO", false)]
    [InlineData("-DEBUG", "INFO", true)]
    [InlineData("-DEBUG", "DEBUG line", false)]
    [InlineData("ERROR -disk", "ERROR disk", false)]
    [InlineData("\"a b\"", "x a b y", true)]
    [InlineData("\"a b\"", "a  b", false)]
    [InlineData("\"a.b\"", "x a.b y", true)]
    [InlineData("{ $.a = 1 }", "{\"a\":1}", true)]
    [InlineData("{ $.a = 1 }", "{\"a\":2}", false)]
    [InlineData("{ $.a = 1 }", "not json", false)]
    [InlineData("{ $.a != 1 }", "{\"a\":2}", true)]
    [InlineData("{ $.a != 1 }", "{\"b\":2}", false)]
    [InlineData("{ $.a NOT EXISTS }", "{\"b\":2}", true)]
    [InlineData("{ $.a NOT EXISTS }", "{\"a\":2}", false)]
    [InlineData("{ $.a IS NULL }", "{\"a\":null}", true)]
    [InlineData("{ $.a IS NOT NULL }", "{\"a\":null}", false)]
    [InlineData("{ $.a = null }", "{\"a\":null}", true)]
    [InlineData("{ $.a = true }", "{\"a\":true}", true)]
    [InlineData("{ $.a = \"x*\" }", "{\"a\":\"xyz\"}", true)]
    [InlineData("{ $.a = \"*z\" }", "{\"a\":\"xyz\"}", true)]
    [InlineData("{ $.a = \"x*\" }", "{\"a\":\"yx\"}", false)]
    [InlineData("{ $.a[1] = 5 }", "{\"a\":[1,5]}", true)]
    [InlineData("{ $.a[*].b = 3 }", "{\"a\":[{\"b\":1},{\"b\":3}]}", true)]
    [InlineData("{ $.a.b.c >= 2.5 }", "{\"a\":{\"b\":{\"c\":2.5}}}", true)]
    [InlineData("{ $.a < -1 }", "{\"a\":-2}", true)]
    [InlineData("{ $.a = 1 || $.b = 2 }", "{\"b\":2}", true)]
    [InlineData("{ $.a = 1 && $.b = 2 }", "{\"b\":2}", false)]
    [InlineData("{ ($.a = 1 || $.a = 2) && $.b = 3 }", "{\"a\":2,\"b\":3}", true)]
    [InlineData("[a, b]", "x y", true)]
    [InlineData("[a, b]", "x y z", false)]
    [InlineData("[a, ...]", "x y z", true)]
    [InlineData("[..., last = 9]", "x y 9", true)]
    [InlineData("[a, b = \"hello world\"]", "x \"hello world\"", true)]
    [InlineData("[a, b = 4*]", "x 404", true)]
    [InlineData("[a, b >= 400 && b < 500]", "x 404", true)]
    [InlineData("[a, b >= 400 && b < 500]", "x 500", false)]
    [InlineData("[a, b = 1 || b = 2]", "x 2", true)]
    [InlineData("[a, b != 5]", "x 4", true)]
    [InlineData("[a, b, c]", "x [bracketed text] z", true)]
    public void The_language_matches_as_documented(string pattern, string message, bool expected) =>
        Assert.Equal(expected, FilterPattern.Parse(pattern).Matches(message));

    [Theory]
    [InlineData("bad!")]
    [InlineData("a.b")]
    [InlineData("\"unclosed")]
    [InlineData("?")]
    [InlineData("-")]
    [InlineData("\"\"")]
    [InlineData("{ $.a = }")]
    [InlineData("{ $.a ~ 1 }")]
    [InlineData("{ a = 1 }")]
    [InlineData("{ $.a = 1")]
    [InlineData("{ $.a = 1 && }")]
    [InlineData("{ ($.a = 1 }")]
    [InlineData("{ $.a > \"s\" }")]
    [InlineData("{ $.a[x] = 1 }")]
    [InlineData("{ $. = 1 }")]
    [InlineData("{ $.a IS 1 }")]
    [InlineData("[a, a]")]
    [InlineData("[a, ..., ...]")]
    [InlineData("[a = ]")]
    [InlineData("[a b]")]
    [InlineData("[a > x]")]
    [InlineData("[a")]
    public void Malformed_patterns_are_validation_errors(string pattern)
    {
        var error = Assert.Throws<AwsException>(() => FilterPattern.Parse(pattern));
        Assert.Equal("InvalidParameterException", error.Code);
    }

    [Fact]
    public void The_pattern_length_is_bounded()
    {
        Assert.Throws<AwsException>(() => FilterPattern.Parse(new string('a', 2000)));
        Assert.Throws<AwsException>(() => FilterPattern.Parse(string.Join(" ", Enumerable.Range(0, 60).Select(i => "t" + i))));
    }

    [Fact]
    public void Deeply_nested_input_cannot_crash_the_parser()
    {
        var nested = "{ " + new string('(', 500) + "$.a = 1" + new string(')', 500) + " }";
        Assert.Throws<AwsException>(() => FilterPattern.Parse(nested));
        var json = new string('[', 5000) + new string(']', 5000);
        Assert.False(FilterPattern.Parse("{ $.a = 1 }").Matches(json));
    }

    [Fact]
    public void Random_text_only_ever_produces_validation_errors()
    {
        var random = new Random(1234);
        const string alphabet = "{}[]()$.,=!<>&|*?\"-_ abcXYZ0123456789\\\n\t";
        for (var i = 0; i < 4000; i++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(0, 40)).Select(_ => alphabet[random.Next(alphabet.Length)]));
            try
            {
                var pattern = FilterPattern.Parse(text);
                pattern.Matches("sample 1 {\"a\":1} [x]");
            }
            catch (AwsException e) { Assert.Equal("InvalidParameterException", e.Code); }
        }
    }

    [Fact]
    public void Mutated_valid_patterns_only_ever_produce_validation_errors()
    {
        var random = new Random(99);
        string[] seeds = ["{ $.a.b = \"x*\" && $.n > 5 }", "[ip, user, ..., code = 4*, size]", "?ERROR ?WARN -debug \"a b\"", "{ $.a[*].b IS NOT NULL || $.c NOT EXISTS }"];
        for (var i = 0; i < 4000; i++)
        {
            var chars = seeds[random.Next(seeds.Length)].ToCharArray();
            for (var m = random.Next(1, 4); m > 0; m--)
            {
                var at = random.Next(chars.Length);
                chars[at] = (char)random.Next(32, 127);
            }
            try { FilterPattern.Parse(new string(chars)).Matches("a 1 {\"a\":{\"b\":\"xy\"},\"n\":9}"); }
            catch (AwsException e) { Assert.Equal("InvalidParameterException", e.Code); }
        }
    }

    [Fact]
    public void Random_queries_only_ever_produce_malformed_query_errors()
    {
        var random = new Random(777);
        string[] words = ["fields", "filter", "stats", "sort", "limit", "parse", "dedup", "display", "count(*)", "avg(x)", "by", "bin(5m)", "@message", "@timestamp", "like", "not", "in", "and", "or", "/x+/", "\"a*\"", "as", "|", ",", "(", ")", "[", "]", "=", "!=", ">", "x", "1", "desc", "'q'", "`f`", "pct(x, 99)", "ispresent(x)"];
        for (var i = 0; i < 3000; i++)
        {
            var query = string.Join(" ", Enumerable.Range(0, random.Next(1, 14)).Select(_ => words[random.Next(words.Length)]));
            try { Insights.Run(query, [new LogRecord("g", "s", 1000, "x=1 y=2", 1000)], 10); }
            catch (AwsException e) { Assert.Equal("MalformedQueryException", e.Code); }
        }
    }

    [Fact]
    public void The_query_size_and_command_count_are_bounded()
    {
        Assert.Throws<AwsException>(() => Insights.Validate(new string('x', 20_000)));
        Assert.Throws<AwsException>(() => Insights.Validate(string.Join(" | ", Enumerable.Repeat("limit 1", 60))));
        Assert.Throws<AwsException>(() => Insights.Validate("filter " + new string('(', 400) + "x" + new string(')', 400)));
    }
}
