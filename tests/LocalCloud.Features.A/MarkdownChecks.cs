using LocalCloud.Desktop.Features;

namespace LocalCloud.Features.A;

internal static class MarkdownChecks
{
    public static Task Run(Action<string, bool> check)
    {
        var md = "# Title\n\nA **bold**, *italic*, `code` and [link](other.md#x) line\ncontinues here.\n\n- one\n  - nested\n1. first\n\n> quoted\n\n```cs\nvar x = 1;\n```\n\n| a | b |\n| --- | --- |\n| 1 | 2 |\n\n---\n";
        var b = MarkdownLite.Parse(md);
        check("markdown: heading and title", b[0] is MdHeading { Level: 1, Text: "Title" } && MarkdownLite.Title(b, "x") == "Title");
        var p = (MdParagraph)b[1];
        check("markdown: inline kinds", p.Inlines.Select(i => i.Kind).Distinct().Count() == 5 && p.Inlines.Any(i => i.Kind == InlineKind.Link && i.Target == "other.md#x"));
        check("markdown: soft line breaks join into one paragraph", string.Concat(p.Inlines.Select(i => i.Text)).Contains("line continues here"));
        check("markdown: lists with depth and numbers", b.OfType<MdListItem>().Select(l => (l.Ordered, l.Depth)).SequenceEqual([(false, 0), (false, 1), (true, 0)]));
        check("markdown: quote, code block and rule", b.OfType<MdQuote>().Count() == 1 && b.OfType<MdCode>().Single() is { Language: "cs", Text: "var x = 1;" } && b.OfType<MdRule>().Count() == 1);
        check("markdown: table", b.OfType<MdTable>().Single() is { } t && t.Header.SequenceEqual(["a", "b"]) && t.Rows.Single().SequenceEqual(["1", "2"]));
        check("markdown: raw html stays text", MarkdownLite.PlainText(MarkdownLite.Parse("<script>alert(1)</script>")[0]).Contains("<script>"));
        check("markdown: unterminated fence does not hang or throw", MarkdownLite.Parse("```\nno end").OfType<MdCode>().Count() == 1);
        check("markdown: oversized input is bounded", MarkdownLite.Parse(new string('a', MarkdownLite.MaxChars + 5000)).Count == 1);
        check("markdown: link scheme check", MarkdownLite.IsInternalLink("a/b.md") && !MarkdownLite.IsInternalLink("https://x.y") && !MarkdownLite.IsInternalLink("javascript:alert(1)") && !MarkdownLite.IsInternalLink("//evil.test"));
        check("markdown: pathological emphasis finishes quickly", Time(() => MarkdownLite.Parse(new string('*', 5000) + " " + string.Concat(Enumerable.Repeat("[a](", 2000)))) < 3000);
        var docs = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "docs", "features");
        var real = Directory.Exists(docs) ? Directory.GetFiles(docs, "*.md") : [];
        check("markdown: every real feature article parses with a title", real.Length > 0 && real.All(f => MarkdownLite.Parse(File.ReadAllText(f)).OfType<MdHeading>().Any()));
        return Task.CompletedTask;
    }

    private static long Time(Action a) { var sw = System.Diagnostics.Stopwatch.StartNew(); a(); return sw.ElapsedMilliseconds; }
}
