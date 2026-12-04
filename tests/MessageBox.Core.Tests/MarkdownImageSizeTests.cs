using Markdig;
using Markdig.Parsers.Inlines;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MessageBox.Rendering;

namespace MessageBox.Core.Tests;

/// <summary>
/// 验证 Markdown 图片的自定义宽高标记。
/// </summary>
public sealed class MarkdownImageSizeTests
{
    /// <summary>
    /// 验证正数宽高可按任意顺序解析，并且支持单独约束一条边。
    /// </summary>
    /// <param name="attributes">属性文本。</param>
    /// <param name="expectedWidth">预期最大宽度。</param>
    /// <param name="expectedHeight">预期最大高度。</param>
    [Theory]
    [InlineData("width=320 height=200", 320, 200)]
    [InlineData("width=320\theight=200", 320, 200)]
    [InlineData("height=200 width=320", 320, 200)]
    [InlineData("width=2048", 2048, null)]
    [InlineData("height=1", null, 1)]
    public void TryParseImageSize_AcceptsValidBounds(
        string attributes,
        int? expectedWidth,
        int? expectedHeight
    )
    {
        Assert.True(MessageRenderer.TryParseImageSize(attributes, out int? width, out int? height));
        Assert.Equal(expectedWidth, width);
        Assert.Equal(expectedHeight, height);
    }

    /// <summary>
    /// 验证无边界、越界、重复和无法识别的属性不会启用尺寸渲染。
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("width=0")]
    [InlineData("height=2049")]
    [InlineData("width=-1")]
    [InlineData("width=10 width=20")]
    [InlineData("width=10 style=wide")]
    [InlineData("width=large")]
    public void TryParseImageSize_RejectsInvalidBounds(string attributes)
    {
        Assert.False(
            MessageRenderer.TryParseImageSize(attributes, out int? width, out int? height)
        );
        Assert.Null(width);
        Assert.Null(height);
    }

    /// <summary>
    /// 验证图片标记能提取 URL、替代文本和尺寸，并只消费标记本身。
    /// </summary>
    [Fact]
    public void TryParseSizedImageMarkup_ExtractsFieldsAndLeavesFollowingText()
    {
        const string markdown = "![截图](https://example.test/a.png){width=320 height=200} tail";

        Assert.True(
            MessageRenderer.TryParseSizedImageMarkup(
                markdown,
                0,
                markdown.Length - 1,
                out string url,
                out string alternative,
                out int? width,
                out int? height,
                out int length
            )
        );
        Assert.Equal("https://example.test/a.png", url);
        Assert.Equal("截图", alternative);
        Assert.Equal(320, width);
        Assert.Equal(200, height);
        Assert.Equal(" tail", markdown[length..]);
    }

    /// <summary>
    /// 验证自定义解析器只接管带尺寸的图片，普通图片仍由 Markdig 默认解析。
    /// </summary>
    [Fact]
    public void SizedImageInlineParser_LeavesOrdinaryImagesOnDefaultPath()
    {
        var builder = new MarkdownPipelineBuilder();
        builder.InlineParsers.InsertBefore<LinkInlineParser>(
            new MessageRenderer.SizedImageInlineParser()
        );
        var pipeline = builder.Build();

        var sizedDocument = Markdown.Parse(
            "![alt](https://example.test/a.png){width=120 height=80}",
            pipeline
        );
        var sized = Assert.IsType<MessageRenderer.SizedImageInline>(
            Assert.Single(sizedDocument.Descendants<LinkInline>())
        );
        Assert.Equal("https://example.test/a.png", sized.Url);
        Assert.Equal("alt", sized.Label);
        Assert.Equal(120, sized.Width);
        Assert.Equal(80, sized.Height);

        var ordinaryDocument = Markdown.Parse("![alt](https://example.test/a.png)", pipeline);
        Assert.IsNotType<MessageRenderer.SizedImageInline>(
            Assert.Single(ordinaryDocument.Descendants<LinkInline>())
        );
    }
}
