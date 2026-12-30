using System.Text;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace DeviceRepo.Core.Reading;

/// <param name="Url">A web or mail address. Other links are shown as plain text.</param>
public sealed record MarkdownText(string Text, bool Bold = false, bool Italic = false, bool Code = false, bool Struck = false, string? Url = null);

/// <param name="Kind">heading, paragraph, code, quote, bullets, numbers, item, table, header, row, cell or rule.</param>
/// <param name="Level">The level of a heading, or the first number of a list.</param>
public sealed record MarkdownBlock(string Kind, List<MarkdownText> Text, List<MarkdownBlock> Blocks, int Level = 0);

/// <summary>
/// Reads Markdown into plain blocks that the web page and the app draw themselves. Nothing in the file can become HTML or a
/// script, and pictures on the web are not fetched.
/// </summary>
public static class MarkdownDocument
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePipeTables().UseEmphasisExtras().UseAutoLinks().DisableHtml().Build();
    private const int MaxDepth = 12;

    /// <param name="keepLineBreaks">Shows a new line in the text as a new line, where Markdown would join the two.</param>
    public static List<MarkdownBlock> Read(string text, bool keepLineBreaks = false)
    {
        try
        {
            var document = Markdig.Markdown.Parse(text, Pipeline);
            if (keepLineBreaks) foreach (var b in document.Descendants<LineBreakInline>()) b.IsHard = true;
            return Blocks(document, 0);
        }
        // Markdig gives up on absurdly deep nesting.
        catch (ArgumentException) { return [new MarkdownBlock("code", [new(text)], [])]; }
    }

    private static List<MarkdownBlock> Blocks(ContainerBlock container, int depth) => [.. container.SelectMany(b => Convert(b, depth))];

    private static IEnumerable<MarkdownBlock> Convert(Block block, int depth)
    {
        if (depth > MaxDepth) return block is ContainerBlock deep ? deep.Descendants<LeafBlock>().Select(l => new MarkdownBlock("paragraph", Inlines(l.Inline), [])) : Leaf(block);
        return block switch
        {
            QuoteBlock q => [new("quote", [], Blocks(q, depth + 1))],
            ListBlock l => [new(l.IsOrdered ? "numbers" : "bullets", [], [.. l.OfType<ListItemBlock>().Select(i => new MarkdownBlock("item", [], Blocks(i, depth + 1)))], int.TryParse(l.OrderedStart, out var n) ? n : 1)],
            Table t => [new("table", [], [.. t.OfType<TableRow>().Select(r => new MarkdownBlock(r.IsHeader ? "header" : "row", [],
                [.. r.OfType<TableCell>().Select(c => new MarkdownBlock("cell", [.. c.Descendants<LeafBlock>().SelectMany(b => Inlines(b.Inline))], []))]))])],
            LinkReferenceDefinitionGroup => [],
            ContainerBlock c => Blocks(c, depth + 1),
            _ => Leaf(block),
        };
    }

    private static IEnumerable<MarkdownBlock> Leaf(Block block) => block switch
    {
        HeadingBlock h => [new("heading", Inlines(h.Inline), [], h.Level)],
        ThematicBreakBlock => [new("rule", [], [])],
        CodeBlock c => [new("code", [new(c.Lines.ToString())], [])],
        LeafBlock { Inline: not null } p => [new("paragraph", Inlines(p.Inline), [])],
        _ => [],
    };

    private static List<MarkdownText> Inlines(ContainerInline? root)
    {
        // Texts of one style are joined at the end, because adding thousands of pieces one by one to a growing text takes long.
        var result = new List<(MarkdownText Style, StringBuilder Text)>();
        if (root is not null) Walk(root, new MarkdownText(""), 0);
        return [.. result.Select(r => r.Style with { Text = r.Text.ToString() })];

        void Walk(ContainerInline container, MarkdownText style, int depth)
        {
            foreach (var inline in container)
                switch (inline)
                {
                    case LiteralInline l: Add(style with { Text = l.Content.ToString() }); break;
                    case CodeInline c: Add(style with { Text = c.Content, Code = true }); break;
                    case LineBreakInline b: Add(style with { Text = b.IsHard ? "\n" : " " }); break;
                    case HtmlEntityInline e: Add(style with { Text = e.Transcoded.ToString() }); break;
                    case AutolinkInline a: Add(style with { Text = a.Url, Url = Safe(a.IsEmail ? "mailto:" + a.Url : a.Url) }); break;
                    case EmphasisInline e when depth < 40: Walk(e, e.DelimiterChar == '~' ? style with { Struck = true } : e.DelimiterCount >= 2 ? style with { Bold = true } : style with { Italic = true }, depth + 1); break;
                    case LinkInline { IsImage: true } i: Add(style with { Text = $"[Picture: {(Words(i) is { Length: > 0 } w ? w : i.Url)}]", Url = Safe(i.Url) }); break;
                    case LinkInline l when depth < 40: Walk(l, style with { Url = Safe(l.Url) }, depth + 1); break;
                    case ContainerInline c when depth < 40: Walk(c, style, depth + 1); break;
                }
        }
        void Add(MarkdownText text)
        {
            var style = text with { Text = "" };
            if (result.Count == 0 || result[^1].Style != style) result.Add((style, new StringBuilder()));
            result[^1].Text.Append(text.Text);
        }
        static string Words(ContainerInline c) => c.Descendants<LiteralInline>().Aggregate(new StringBuilder(), (s, l) => s.Append(l.Content.ToString())).ToString();
    }

    private static string? Safe(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" ? uri.AbsoluteUri : null;
}
