using Aprillz.MewUI;
using Aprillz.MewUI.Markdown;
using Markdig;
using Markdig.Parsers.Inlines;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MessageBox.Core.Storage;
using MessageBox.Rendering;

namespace MessageBox.Core.Tests;

/// <summary>
/// 验证 Markdown 图片的自定义宽高标记。
/// </summary>
public sealed class MarkdownImageSizeTests
{
    /// <summary>
    /// 测试图片的固定地址，不访问网络。
    /// </summary>
    private const string ImageUrl = "https://example.test/animation.png";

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
        var sized = Assert.Single(sizedDocument.Descendants<LinkInline>());
        Assert.True(sized.IsImage);
        Assert.Equal("https://example.test/a.png", sized.Url);
        Assert.Equal("alt", sized.Label);
        Assert.Equal(new Size(120, 80), MessageRenderer.ReadImageSizeFromTitle(sized.Title));

        var ordinaryDocument = Markdown.Parse(
            """![alt](https://example.test/a.png "width=120 height=80")""",
            pipeline
        );
        var ordinary = Assert.Single(ordinaryDocument.Descendants<LinkInline>());
        Assert.True(ordinary.IsImage);
        Assert.Equal("width=120 height=80", ordinary.Title);
        Assert.Null(MessageRenderer.ReadImageSizeFromTitle(ordinary.Title));
    }

    /// <summary>
    /// 验证图片后的粗体位于段落中，不会变成图片的替代文本。
    /// </summary>
    /// <param name="alternative">图片替代文本。</param>
    [Theory]
    [InlineData("")]
    [InlineData("运行中")]
    public void SizedImageInlineParser_PreservesFollowingBoldText(string alternative)
    {
        string markdown =
            $"![{alternative}](https://cdn.dragonsong.studio/running.png){{width=25 height=25}} **自动化工作流**";
        var builder = new MarkdownPipelineBuilder();
        builder.InlineParsers.InsertBefore<LinkInlineParser>(
            new MessageRenderer.SizedImageInlineParser()
        );
        var paragraph = Assert.IsType<ParagraphBlock>(
            Assert.Single(Markdown.Parse(markdown, builder.Build()))
        );
        var inline = Assert.IsType<ContainerInline>(paragraph.Inline);

        Assert.Collection(
            inline,
            node =>
            {
                var image = Assert.IsType<LinkInline>(node);
                Assert.True(image.IsImage);
                Assert.Equal(new Size(25, 25), MessageRenderer.ReadImageSizeFromTitle(image.Title));
                Assert.Equal(
                    alternative,
                    string.Concat(
                        image.Descendants<LiteralInline>().Select(text => text.Content.ToString())
                    )
                );
            },
            node => Assert.Equal(" ", Assert.IsType<LiteralInline>(node).Content.ToString()),
            node =>
            {
                var bold = Assert.IsType<EmphasisInline>(node);
                Assert.Equal('*', bold.DelimiterChar);
                Assert.Equal(2, bold.DelimiterCount);
                Assert.Equal(
                    "自动化工作流",
                    Assert.IsType<LiteralInline>(Assert.Single(bold)).Content.ToString()
                );
            }
        );
    }

    /// <summary>
    /// 验证空替代文本的 APNG 仍按指定尺寸布局，且原始图片保持动画源。
    /// </summary>
    /// <param name="attributes">尺寸属性。</param>
    /// <param name="expectedSide">缩放后的正方形边长。</param>
    [Theory]
    [InlineData("width=25 height=25", 25)]
    [InlineData("width=40 height=25", 25)]
    [InlineData("height=25", 25)]
    [InlineData("width=100", 50)]
    public async Task MarkdownResolver_ConstrainsAnimatedImageWithEmptyAlternative(
        string attributes,
        int expectedSide
    )
    {
        using var images = new RemoteImageLoader(new AnimatedImageCache());
        var renderer = new MessageRenderer(images);
        string markdown = $"![]({ImageUrl}){{{attributes}}}";
        var presenter = renderer.CreateMarkdown(markdown);
        var builder = new MarkdownPipelineBuilder();
        presenter.Options.ConfigurePipeline?.Invoke(builder);
        var link = Assert.Single(
            Markdown.Parse(markdown, builder.Build()).Descendants<LinkInline>()
        );
        Assert.True(link.IsImage);

        var resolver = Assert.IsAssignableFrom<IMarkdownImageResolver>(presenter.ImageResolver);
        using var sized = await resolver.ResolveAsync(
            new MarkdownImageRequest(ImageUrl, null, "", link.Title),
            CancellationToken.None
        );
        using var original = await resolver.ResolveAsync(
            new MarkdownImageRequest(ImageUrl, null, "", "原始标题"),
            CancellationToken.None
        );

        Assert.NotNull(sized);
        var source = Assert.IsAssignableFrom<IVectorImageSource>(sized.Source);
        Assert.Equal(new Size(expectedSide, expectedSide), source.IntrinsicSize);
        Assert.NotNull(original);
        var animation = Assert.IsType<ApngImageSource>(original.Source);
        Assert.Equal(
            (50, 50, 2),
            (animation.PixelWidth, animation.PixelHeight, animation.FrameCount)
        );
    }

    /// <summary>
    /// 返回程序生成的 50×50 两帧 APNG，无需访问网络。
    /// </summary>
    private sealed class AnimatedImageCache : IImageCache
    {
        /// <inheritdoc/>
        public CachedImage? Find(string url) =>
            url == ImageUrl
                ? new CachedImage(
                    "test-image",
                    Convert.FromBase64String(
                        "iVBORw0KGgoAAAANSUhEUgAAADIAAAAyCAYAAAAeP4ixAAAACGFjVEwAAAACAAAAAPONk3AAAAAaZmNUTAAAAAAAAAAyAAAAMgAAAAAAAAAAAAEABgAAGC/JqwAAAFhJREFUeJztz8EJwDAAxLDbf+l0iUBM0cN/a2c7f2ivB0BA4oHUAqkFUgukFkgtkFogtUBqgdQCqQVSC6QWSC2QWiC1QGqB1AKpBVILpBZILZBaez1wC/IBsDN1lmIrTUAAAAAaZmNUTAAAAAEAAAAyAAAAMgAAAAAAAAAAAAEABgAAg1wjfwAAAGNmZEFUAAAAAnic7c+xCcAAEMSw33/pZImAj6DCvXV3z/OP8gEQkPHyARCQ8fIBEJDx8gEQkPHyARCQ8fIBEJDx8gEQkPHyARCQ8fIBEJDx8gEQkPHyARCQ8fIBEJDxrh74phc6nnWWN5cEjgAAAABJRU5ErkJggg=="
                    )
                )
                : throw new InvalidOperationException($"测试未预期图片地址：{url}");

        /// <inheritdoc/>
        public string Save(string url, byte[] data, TimeSpan lifetime) =>
            throw new NotSupportedException();

        /// <inheritdoc/>
        public void AddReference(ImageOwner owner, string sha1) =>
            throw new NotSupportedException();

        /// <inheritdoc/>
        public int Clear() => throw new NotSupportedException();
    }
}
