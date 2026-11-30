using System.Text;
using System.Text.RegularExpressions;

namespace LocalCloud.Desktop.Features;

public enum InlineKind { Text, Bold, Italic, Code, Link }
public sealed record MdInline(InlineKind Kind, string Text, string? Target = null);

public abstract record MdBlock;
public sealed record MdHeading(int Level, string Text) : MdBlock;
public sealed record MdParagraph(IReadOnlyList<MdInline> Inlines) : MdBlock;
public sealed record MdCode(string Language, string Text) : MdBlock;
public sealed record MdQuote(IReadOnlyList<MdInline> Inlines) : MdBlock;
public sealed record MdListItem(bool Ordered, int Number, int Depth, IReadOnlyList<MdInline> Inlines) : MdBlock;
public sealed record MdRule : MdBlock;
public sealed record MdTable(IReadOnlyList<string> Header, IReadOnlyList<IReadOnlyList<string>> Rows) : MdBlock;

/// <summary>A small, safe Markdown reader for the bundled articles: headings, paragraphs, lists, quotes, fenced code, tables and inline emphasis, code and links. No HTML is interpreted.</summary>
public static class MarkdownLite
{
    public const int MaxChars = 1024 * 1024;
    private static readonly Regex InlineRx = new(@"(?<code>`[^`]+`)|(?<link>\[(?<lt>[^\]]+)\]\((?<lu>[^)\s]+)\))|(?<bold>\*\*(?<bt>.+?)\*\*)|(?<ital>(?<![\w*])\*(?<it>[^*\s][^*]*?)\*(?![\w*]))", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    public static IReadOnlyList<MdInline> ParseInline(string text)
    {
        var result = new List<MdInline>(); var pos = 0;
        try
        {
            foreach (Match m in InlineRx.Matches(text))
            {
                if (m.Index > pos) result.Add(new(InlineKind.Text, text[pos..m.Index]));
                if (m.Groups["code"].Success) result.Add(new(InlineKind.Code, m.Value[1..^1]));
                else if (m.Groups["link"].Success) result.Add(new(InlineKind.Link, m.Groups["lt"].Value, m.Groups["lu"].Value));
                else if (m.Groups["bold"].Success) result.Add(new(InlineKind.Bold, m.Groups["bt"].Value));
                else result.Add(new(InlineKind.Italic, m.Groups["it"].Value));
                pos = m.Index + m.Length;
            }
        }
        catch (RegexMatchTimeoutException) { return [new(InlineKind.Text, text)]; }
        if (pos < text.Length) result.Add(new(InlineKind.Text, text[pos..]));
        return result;
    }

    private static bool IsTableSeparator(string line) => Regex.IsMatch(line.Trim(), @"^\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?$");
    private static List<string> Cells(string line) { var t = line.Trim(); if (t.StartsWith('|')) t = t[1..]; if (t.EndsWith('|')) t = t[..^1]; return t.Split('|').Select(c => c.Trim()).ToList(); }

    public static IReadOnlyList<MdBlock> Parse(string markdown)
    {
        if (markdown.Length > MaxChars) markdown = markdown[..MaxChars];
        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var blocks = new List<MdBlock>(); var para = new StringBuilder();
        void Flush() { if (para.Length > 0) { blocks.Add(new MdParagraph(ParseInline(para.ToString().Trim()))); para.Clear(); } }
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                Flush(); var lang = line.Trim()[3..].Trim(); var code = new StringBuilder(); i++;
                while (i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal)) code.AppendLine(lines[i++]);
                blocks.Add(new MdCode(lang, code.ToString().TrimEnd('\n', '\r'))); continue;
            }
            if (string.IsNullOrWhiteSpace(line)) { Flush(); continue; }
            var h = Regex.Match(line, @"^(#{1,6})\s+(.*?)\s*#*\s*$");
            if (h.Success) { Flush(); blocks.Add(new MdHeading(h.Groups[1].Length, h.Groups[2].Value)); continue; }
            if (Regex.IsMatch(line.Trim(), @"^([-*_])(\s*\1){2,}$")) { Flush(); blocks.Add(new MdRule()); continue; }
            if (line.Contains('|') && i + 1 < lines.Length && IsTableSeparator(lines[i + 1]))
            {
                Flush(); var header = Cells(line); var rows = new List<IReadOnlyList<string>>(); i += 2;
                while (i < lines.Length && lines[i].Contains('|') && !string.IsNullOrWhiteSpace(lines[i])) rows.Add(Cells(lines[i++]));
                i--; blocks.Add(new MdTable(header, rows)); continue;
            }
            if (line.StartsWith('>')) { Flush(); blocks.Add(new MdQuote(ParseInline(line.TrimStart('>').Trim()))); continue; }
            var li = Regex.Match(line, @"^(?<ind>\s*)(?:(?<b>[-*+])|(?<n>\d+)[.)])\s+(?<t>.*)$");
            if (li.Success) { Flush(); blocks.Add(new MdListItem(li.Groups["n"].Success, li.Groups["n"].Success ? int.Parse(li.Groups["n"].Value) : 0, li.Groups["ind"].Length / 2, ParseInline(li.Groups["t"].Value))); continue; }
            if (para.Length > 0) para.Append(' ');
            para.Append(line.Trim());
        }
        Flush();
        return blocks;
    }

    /// <summary>The plain text of a block, used for search.</summary>
    public static string PlainText(MdBlock b) => b switch
    {
        MdHeading h => h.Text, MdParagraph p => string.Concat(p.Inlines.Select(i => i.Text)), MdCode c => c.Text, MdQuote q => string.Concat(q.Inlines.Select(i => i.Text)),
        MdListItem l => string.Concat(l.Inlines.Select(i => i.Text)), MdTable t => string.Join(" ", t.Header.Concat(t.Rows.SelectMany(r => r))), _ => "",
    };

    public static string Title(IReadOnlyList<MdBlock> blocks, string fallback) => blocks.OfType<MdHeading>().FirstOrDefault()?.Text ?? fallback;

    /// <summary>Only same-document or relative links are followed inside the app; anything with a scheme is shown but never opened here.</summary>
    public static bool IsInternalLink(string? target) => !string.IsNullOrEmpty(target) && !Regex.IsMatch(target, @"^[A-Za-z][A-Za-z0-9+.-]*:") && !target.StartsWith("//", StringComparison.Ordinal);
}
