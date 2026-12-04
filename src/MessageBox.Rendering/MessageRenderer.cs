using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using Aprillz.MewUI.Markdown;
using Aprillz.MewUI.Rendering;
using Aprillz.MewUI.Text;
using Markdig.Helpers;
using Markdig.Parsers;
using Markdig.Parsers.Inlines;
using Markdig.Syntax.Inlines;
using MessageBox.Core.Protocol;
using MessageBox.Core.Storage;
using RobinCode.MessageBox.Client;
using RobinCode.MessageBox.Client.Cards;

namespace MessageBox.Rendering;

/// <summary>
/// 把消息正文渲染为 MewUI 元素；Markdown 与卡片均按不可信内容处理，链接只交给浏览器打开。
/// </summary>
/// <param name="images">共享的远程图片加载器。</param>
public sealed class MessageRenderer(RemoteImageLoader images)
{
    /// <summary>
    /// Markdown 渲染选项：不解释原始 HTML。
    /// </summary>
    private static readonly MarkdownOptions SafeMarkdownOptions = new()
    {
        UseHtmlFormatting = false,
        ConfigurePipeline = pipeline =>
            pipeline.InlineParsers.InsertBefore<LinkInlineParser>(new SizedImageInlineParser()),
    };

    /// <summary>
    /// 获取共享的远程图片加载器。
    /// </summary>
    public RemoteImageLoader Images { get; } = images;

    /// <summary>
    /// 获取正在同步构建的消息身份；仅在 <see cref="Render"/> 期间有效，图片加载在构建时捕获它。
    /// </summary>
    private ImageOwner? _owner;

    /// <summary>
    /// 按内容格式渲染消息正文。
    /// </summary>
    /// <param name="contentType">消息内容格式。</param>
    /// <param name="content">消息正文。</param>
    /// <param name="owner">消息身份；接入持久缓存时用于记录图片引用。</param>
    /// <returns>可直接放入容器的元素。</returns>
    public UIElement Render(string contentType, string content, ImageOwner? owner = null)
    {
        _owner = owner;
        try
        {
            return contentType switch
            {
                MessageContentTypes.Markdown => CreateMarkdown(content),
                MessageContentTypes.Card => CardParser.TryParse(
                    content,
                    out var card,
                    out string? error
                )
                    ? RenderCard(card!)
                    : ErrorText($"卡片无法显示：{error}"),
                _ => ErrorText($"不支持的消息格式：{contentType}"),
            };
        }
        finally
        {
            _owner = null;
        }
    }

    /// <summary>
    /// 创建安全配置的 Markdown 视图：禁用原始 HTML，远程图片经加载器限制，链接由浏览器打开。
    /// </summary>
    /// <param name="markdown">Markdown 源文本。</param>
    /// <returns>Markdown 视图。</returns>
    public MarkdownPresenter CreateMarkdown(string markdown)
    {
        var presenter = new MarkdownPresenter();
        return presenter
            .Options(SafeMarkdownOptions)
            .Renderers(
                new MarkdownRenderers().RegisterInline<SizedImageInline>(
                    (image, _) =>
                        string.IsNullOrWhiteSpace(image.Url)
                            ? null
                            : new SizedMarkdownImage(
                                Images,
                                image.Url,
                                _owner,
                                presenter,
                                image.Width,
                                image.Height
                            )
                )
            )
            .ImageResolver(Images.CreateMarkdownResolver(presenter, _owner))
            .IsSelectionEnabled(true)
            .OnLinkRequested(args =>
                LinkLauncher.TryOpen(args.ResolvedUri?.AbsoluteUri ?? args.Url)
            )
            .Markdown(markdown);
    }

    /// <summary>
    /// 解析图片标记中的最大宽度和高度；两项均可省略，但至少需要一项。
    /// </summary>
    /// <param name="attributes">花括号内的属性文本。</param>
    /// <param name="width">最大宽度。</param>
    /// <param name="height">最大高度。</param>
    /// <returns>属性合法时返回 true。</returns>
    internal static bool TryParseImageSize(string attributes, out int? width, out int? height)
    {
        width = null;
        height = null;
        int? parsedWidth = null;
        int? parsedHeight = null;
        foreach (
            string attribute in attributes.Split(
                [' ', '\t', '\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries
            )
        )
        {
            string[] pair = attribute.Split('=', 2);
            if (
                pair.Length != 2
                || !int.TryParse(
                    pair[1],
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out int value
                )
                || value is < 1 or > 2048
            )
            {
                return false;
            }

            switch (pair[0])
            {
                case "width" when parsedWidth is null:
                    parsedWidth = value;
                    break;
                case "height" when parsedHeight is null:
                    parsedHeight = value;
                    break;
                default:
                    return false;
            }
        }

        if (parsedWidth is null && parsedHeight is null)
        {
            return false;
        }

        width = parsedWidth;
        height = parsedHeight;
        return true;
    }

    /// <summary>
    /// 仅识别带宽高约束的 Markdown 图片，其余图片继续使用 MewUI 的默认解析器。
    /// </summary>
    internal sealed class SizedImageInlineParser : InlineParser
    {
        /// <summary>
        /// 创建尺寸图片解析器。
        /// </summary>
        public SizedImageInlineParser() => OpeningCharacters = ['!'];

        /// <inheritdoc/>
        public override bool Match(InlineProcessor processor, ref StringSlice slice)
        {
            if (
                !TryParseSizedImageMarkup(
                    slice.Text,
                    slice.Start,
                    slice.End,
                    out string url,
                    out string alternative,
                    out int? width,
                    out int? height,
                    out int length
                )
            )
            {
                return false;
            }

            var image = new SizedImageInline(url, alternative, width, height);
            if (alternative.Length > 0)
            {
                image.AppendChild(new LiteralInline(alternative));
            }

            processor.Emit(image);
            slice.Start += length;
            return true;
        }
    }

    /// <summary>
    /// 解析一条带尺寸属性的简单 Markdown 图片标记。
    /// </summary>
    /// <param name="text">当前 Markdown 文本。</param>
    /// <param name="start">图片标记起始位置。</param>
    /// <param name="end">当前文本片段的末尾位置。</param>
    /// <param name="url">图片地址。</param>
    /// <param name="alternative">替代文本。</param>
    /// <param name="width">最大显示宽度。</param>
    /// <param name="height">最大显示高度。</param>
    /// <param name="length">已消费的字符数。</param>
    /// <returns>成功解析时返回 true。</returns>
    internal static bool TryParseSizedImageMarkup(
        string text,
        int start,
        int end,
        out string url,
        out string alternative,
        out int? width,
        out int? height,
        out int length
    )
    {
        url = "";
        alternative = "";
        width = null;
        height = null;
        length = 0;
        if (start < 0 || end >= text.Length || start + 3 > end || text[start] != '!')
        {
            return false;
        }

        int labelEnd = text.IndexOf(']', start + 2);
        if (
            labelEnd < 0
            || labelEnd + 2 > end
            || text[start + 1] != '['
            || text[labelEnd + 1] != '('
        )
        {
            return false;
        }

        int urlEnd = text.IndexOf(')', labelEnd + 2);
        if (urlEnd < 0 || urlEnd + 1 > end || text[urlEnd + 1] != '{')
        {
            return false;
        }

        int attributesEnd = text.IndexOf('}', urlEnd + 2);
        if (
            attributesEnd < 0
            || attributesEnd > end
            || !TryParseImageSize(
                text[(urlEnd + 2)..attributesEnd],
                out int? parsedWidth,
                out int? parsedHeight
            )
        )
        {
            return false;
        }

        string parsedUrl = text[(labelEnd + 2)..urlEnd];
        if (parsedUrl.Length == 0 || parsedUrl.Any(char.IsWhiteSpace))
        {
            return false;
        }

        url = parsedUrl;
        alternative = text[(start + 2)..labelEnd];
        width = parsedWidth;
        height = parsedHeight;
        length = attributesEnd - start + 1;
        return true;
    }

    /// <summary>
    /// 持有图片地址与显示边界的 Markdown 图片节点。
    /// </summary>
    internal sealed class SizedImageInline : LinkInline
    {
        /// <summary>
        /// 创建带尺寸约束的 Markdown 图片节点。
        /// </summary>
        /// <param name="url">图片地址。</param>
        /// <param name="alternative">替代文本。</param>
        /// <param name="width">最大显示宽度。</param>
        /// <param name="height">最大显示高度。</param>
        public SizedImageInline(string url, string alternative, int? width, int? height)
        {
            base.Url = url;
            IsImage = true;
            Label = alternative;
            Width = width;
            Height = height;
        }

        /// <summary>
        /// 获取最大显示宽度。
        /// </summary>
        public int? Width { get; }

        /// <summary>
        /// 获取最大显示高度。
        /// </summary>
        public int? Height { get; }
    }

    /// <summary>
    /// 在 Markdown 文本布局中绘制受尺寸约束的远程图片。
    /// </summary>
    private sealed class SizedMarkdownImage : IInlineTextObject
    {
        /// <summary>
        /// 图片加载器。
        /// </summary>
        private readonly RemoteImageLoader _images;

        /// <summary>
        /// 图片绝对地址。
        /// </summary>
        private readonly string _url;

        /// <summary>
        /// 引用图片的消息。
        /// </summary>
        private readonly ImageOwner? _owner;

        /// <summary>
        /// 显示图片的 Markdown 视图。
        /// </summary>
        private readonly MarkdownPresenter _presenter;

        /// <summary>
        /// 最大显示宽度。
        /// </summary>
        private readonly int? _maxWidth;

        /// <summary>
        /// 最大显示高度。
        /// </summary>
        private readonly int? _maxHeight;

        /// <summary>
        /// 已加载的图片。
        /// </summary>
        private LoadedImage? _image;

        /// <summary>
        /// 创建图片对象并开始异步加载。
        /// </summary>
        /// <param name="images">图片加载器。</param>
        /// <param name="url">图片地址。</param>
        /// <param name="owner">消息身份。</param>
        /// <param name="presenter">Markdown 视图。</param>
        /// <param name="maxWidth">最大显示宽度。</param>
        /// <param name="maxHeight">最大显示高度。</param>
        public SizedMarkdownImage(
            RemoteImageLoader images,
            string url,
            ImageOwner? owner,
            MarkdownPresenter presenter,
            int? maxWidth,
            int? maxHeight
        )
        {
            _images = images;
            _url = url;
            _owner = owner;
            _presenter = presenter;
            _maxWidth = maxWidth;
            _maxHeight = maxHeight;
            _ = LoadAsync();
        }

        /// <inheritdoc/>
        public InlineMetrics Measure()
        {
            if (_image is not { } image)
            {
                double width = _maxWidth ?? 64;
                double height = _maxHeight ?? 64;
                return new InlineMetrics(width, height, height);
            }

            double scale = GetScale(image);
            double measuredWidth = image.PixelWidth * scale;
            double measuredHeight = image.PixelHeight * scale;
            return new InlineMetrics(measuredWidth, measuredHeight, measuredHeight);
        }

        /// <inheritdoc/>
        public void Draw(ITextRenderContext context, Point origin)
        {
            if (_image is not { } image)
            {
                return;
            }

            double scale = GetScale(image);
            double width = image.PixelWidth * scale;
            double height = image.PixelHeight * scale;
            var bitmap = image.Source.CreateImage(Application.Current.GraphicsFactory);
            context.Graphics.DrawImage(bitmap, new Rect(origin.X, origin.Y, width, height));
        }

        /// <summary>
        /// 异步加载图片，完成后重新测量 Markdown 文本。
        /// </summary>
        private async Task LoadAsync()
        {
            _image = await _images.LoadAsync(_url, _owner);
            if (_image?.Source is ApngImageSource animation)
            {
                animation.Changed += OnImageChanged;
            }

            _presenter.InvalidateMeasure();
            _presenter.InvalidateVisual();
        }

        /// <summary>
        /// 动画帧变化时重绘 Markdown 视图。
        /// </summary>
        private void OnImageChanged() => _presenter.InvalidateVisual();

        /// <summary>
        /// 计算保持原始比例且不放大的缩放比例。
        /// </summary>
        /// <param name="image">已加载的图片。</param>
        /// <returns>缩放比例。</returns>
        private double GetScale(LoadedImage image)
        {
            double scale = Math.Min(
                1,
                Math.Min(2048.0 / image.PixelWidth, 2048.0 / image.PixelHeight)
            );
            if (_maxWidth is int width)
            {
                scale = Math.Min(scale, (double)width / image.PixelWidth);
            }

            if (_maxHeight is int height)
            {
                scale = Math.Min(scale, (double)height / image.PixelHeight);
            }

            return scale;
        }
    }

    /// <summary>
    /// 渲染卡片消息，多张卡片纵向排列。
    /// </summary>
    /// <param name="message">已解析的卡片消息。</param>
    /// <returns>卡片元素。</returns>
    public UIElement RenderCard(CardMessage message)
    {
        var panel = new StackPanel().Vertical().Spacing(8);
        foreach (var card in message.Cards)
        {
            panel.Add(RenderSingleCard(card));
        }

        return panel;
    }

    /// <summary>
    /// 渲染单张卡片：左侧主题色条加内容区。
    /// </summary>
    /// <param name="card">卡片模型。</param>
    /// <returns>卡片元素。</returns>
    private Border RenderSingleCard(Card card)
    {
        var body = new StackPanel().Vertical().Spacing(10);
        foreach (var module in card.Modules)
        {
            body.Add(RenderModule(module));
        }

        Color? accent = card.Color is not null
            ? Color.FromHex(card.Color)
            : CardColors.ForTheme(card.Theme);
        double maxWidth = card.Size switch
        {
            "xs" => 300,
            "sm" => 420,
            "md" => 520,
            _ => 640,
        };
        return new Border()
            .MaxWidth(maxWidth)
            .HorizontalAlignment(HorizontalAlignment.Left)
            .CornerRadius(4)
            .ClipToBounds(true)
            .WithTheme((theme, border) => border.Background(SurfaceColor(theme)))
            .Child(
                new Grid()
                    .Columns(accent is null ? "0,*" : "4,*")
                    .Children(
                        new Border().Background(accent ?? Color.Transparent),
                        new Border().Column(1).Padding(new Thickness(14, 12, 14, 12)).Child(body)
                    )
            );
    }

    /// <summary>
    /// 渲染单个模块。
    /// </summary>
    /// <param name="module">模块模型。</param>
    /// <returns>模块元素。</returns>
    private UIElement RenderModule(CardModule module) =>
        module switch
        {
            HeaderModule header => new TextBlock()
                .Text(header.Text)
                .ThemedFontSize(ThemeFontSize.Large)
                .Bold()
                .TextWrapping(TextWrapping.Wrap),
            SectionModule section => RenderSection(section),
            DividerModule => new Border()
                .Height(1)
                .WithTheme((theme, border) => border.Background(theme.Palette.ControlBorder)),
            ImageGroupModule group => RenderImageGroup(group.Images),
            ContainerModule container => RenderContainer(container.Images),
            ContextModule context => RenderContext(context.Elements),
            ActionGroupModule actions => RenderButtons(actions.Buttons),
            FileModule file => RenderFile(file),
            CountdownModule countdown => CountdownTicker.Create(countdown),
            _ => MutedText($"[暂不支持的模块：{module.Type}]"),
        };

    /// <summary>
    /// 渲染文字模块及其左侧或右侧附件。
    /// </summary>
    /// <param name="section">文字模块。</param>
    /// <returns>模块元素。</returns>
    private UIElement RenderSection(SectionModule section)
    {
        var text = RenderText(section.Text);
        if (section.Accessory is null)
        {
            return text;
        }

        FrameworkElement accessory = section.Accessory switch
        {
            CardImage image => ImageBox(image, image.Size == "sm" ? 64 : 120),
            CardButton button => RenderButton(button),
            _ => new TextBlock(),
        };
        accessory.VerticalAlignment = VerticalAlignment.Top;
        if (section.Mode == "left")
        {
            return new Grid().Columns("auto,*").Spacing(12).Children(accessory, Placed(text, 1));
        }

        return new Grid().Columns("*,auto").Spacing(12).Children(text, Placed(accessory, 1));
    }

    /// <summary>
    /// 渲染文本元素。
    /// </summary>
    /// <param name="text">文本模型。</param>
    /// <returns>文本元素。</returns>
    private UIElement RenderText(CardText text) =>
        text switch
        {
            PlainText plain => new TextBlock().Text(plain.Content).TextWrapping(TextWrapping.Wrap),
            MarkdownText markdown => CreateMarkdown(markdown.Content),
            ParagraphText paragraph => RenderParagraph(paragraph),
            _ => new TextBlock(),
        };

    /// <summary>
    /// 按栏数把字段排成网格。
    /// </summary>
    /// <param name="paragraph">多栏文本。</param>
    /// <returns>网格元素。</returns>
    private Grid RenderParagraph(ParagraphText paragraph)
    {
        int rows = (paragraph.Fields.Count + paragraph.Columns - 1) / paragraph.Columns;
        var grid = new Grid()
            .Columns(string.Join(",", Enumerable.Repeat("*", paragraph.Columns)))
            .Rows(string.Join(",", Enumerable.Repeat("auto", rows)))
            .Spacing(8);
        for (int index = 0; index < paragraph.Fields.Count; index++)
        {
            var field = RenderText(paragraph.Fields[index]);
            Grid.SetRow(field, index / paragraph.Columns);
            Grid.SetColumn(field, index % paragraph.Columns);
            grid.Add(field);
        }

        return grid;
    }

    /// <summary>
    /// 渲染图片组：单图按比例显示，多图以三列方格排列。
    /// </summary>
    /// <param name="images">图片列表。</param>
    /// <returns>图片组元素。</returns>
    private UIElement RenderImageGroup(IReadOnlyList<CardImage> images)
    {
        if (images.Count == 1)
        {
            return ProportionalImage(images[0], 400);
        }

        var panel = new UniformTilePanel(128, 6);
        foreach (var image in images)
        {
            panel.Add(ImageBox(image, 128));
        }

        return panel;
    }

    /// <summary>
    /// 渲染容器模块：图片按比例纵向排列。
    /// </summary>
    /// <param name="images">图片列表。</param>
    /// <returns>容器元素。</returns>
    private StackPanel RenderContainer(IReadOnlyList<CardImage> images)
    {
        var panel = new StackPanel().Vertical().Spacing(6);
        foreach (var image in images)
        {
            panel.Add(ProportionalImage(image, 400));
        }

        return panel;
    }

    /// <summary>
    /// 渲染备注模块：小号文字与小图标横向排列。
    /// </summary>
    /// <param name="elements">备注元素。</param>
    /// <returns>备注元素。</returns>
    private WrapPanel RenderContext(IReadOnlyList<CardElement> elements)
    {
        var panel = new WrapPanel();
        foreach (var element in elements)
        {
            FrameworkElement child = element switch
            {
                CardImage image => ImageBox(image, 20),
                PlainText plain => MutedText(plain.Content),
                MarkdownText markdown => MutedText(markdown.Content),
                _ => new TextBlock(),
            };
            child.VerticalAlignment = VerticalAlignment.Center;
            panel.Add(child.Margin(0, 0, 6, 0));
        }

        return panel;
    }

    /// <summary>
    /// 渲染按钮组。
    /// </summary>
    /// <param name="buttons">按钮列表。</param>
    /// <returns>按钮组元素。</returns>
    private StackPanel RenderButtons(IReadOnlyList<CardButton> buttons)
    {
        var panel = new StackPanel().Horizontal().Spacing(8);
        foreach (var button in buttons)
        {
            panel.Add(RenderButton(button));
        }

        return panel;
    }

    /// <summary>
    /// 渲染按钮；link 按钮打开链接，return-val 按钮因没有回传通道而禁用。
    /// </summary>
    /// <param name="button">按钮模型。</param>
    /// <returns>按钮元素。</returns>
    private static Button RenderButton(CardButton button)
    {
        string label = button.Text switch
        {
            PlainText plain => plain.Content,
            MarkdownText markdown => markdown.Content,
            _ => string.Empty,
        };
        var element = new Button().Content(label).MinWidth(72);
        var color = CardColors.ForTheme(button.Theme);
        if (color is Color background)
        {
            element.Background(background).Foreground(Color.White).BorderThickness(0);
        }

        if (button.Click == "link")
        {
            element.ToolTip(button.Value).OnClick(() => LinkLauncher.TryOpen(button.Value));
        }
        else
        {
            element.IsEnabled = false;
            element.ToolTip("客户端不支持回传按钮");
        }

        return element;
    }

    /// <summary>
    /// 渲染文件模块。
    /// </summary>
    /// <param name="file">文件模型。</param>
    /// <returns>文件元素。</returns>
    private static Border RenderFile(FileModule file) =>
        new Border()
            .CornerRadius(4)
            .Padding(10)
            .WithTheme((theme, border) => border.Background(theme.Palette.WindowBackground))
            .Child(
                new Grid()
                    .Columns("auto,*,auto")
                    .Spacing(10)
                    .Children(
                        new TextBlock()
                            .Text("📄")
                            .ThemedFontSize(metrics => metrics.FontSize * 2)
                            .CenterVertical(),
                        Placed(
                            new StackPanel()
                                .Vertical()
                                .Spacing(2)
                                .CenterVertical()
                                .Children(
                                    new TextBlock().Text(file.Title).SemiBold(),
                                    MutedText(
                                        file.Size is long size ? FormatSize(size) : "未知大小"
                                    )
                                ),
                            1
                        ),
                        Placed(
                            new Button()
                                .Content("下载")
                                .CenterVertical()
                                .ToolTip(file.Source)
                                .OnClick(() => LinkLauncher.TryOpen(file.Source)),
                            2
                        )
                    )
            );

    /// <summary>
    /// 创建固定方形尺寸的图片框，加载完成前显示占位文字。
    /// </summary>
    /// <param name="image">图片模型。</param>
    /// <param name="size">边长。</param>
    /// <returns>图片框。</returns>
    private Border ImageBox(CardImage image, double size)
    {
        var box = PlaceholderBox(image, size, size);
        if (image.Circle)
        {
            box.CornerRadius(size / 2);
        }

        LoadInto(box, image, Stretch.UniformToFill, null);
        return box;
    }

    /// <summary>
    /// 创建按原图比例显示的图片框，宽度不超过指定值。
    /// </summary>
    /// <param name="image">图片模型。</param>
    /// <param name="maxWidth">最大宽度。</param>
    /// <returns>图片框。</returns>
    private Border ProportionalImage(CardImage image, double maxWidth)
    {
        var box = PlaceholderBox(image, maxWidth, maxWidth * 9 / 16);
        LoadInto(box, image, Stretch.Uniform, maxWidth);
        return box;
    }

    /// <summary>
    /// 创建带占位文字的图片框。
    /// </summary>
    /// <param name="image">图片模型。</param>
    /// <param name="width">宽度。</param>
    /// <param name="height">高度。</param>
    /// <returns>图片框。</returns>
    private static Border PlaceholderBox(CardImage image, double width, double height) =>
        new Border()
            .Width(width)
            .Height(height)
            .HorizontalAlignment(HorizontalAlignment.Left)
            .CornerRadius(4)
            .ClipToBounds(true)
            .ToolTip(string.IsNullOrEmpty(image.Alternative) ? null : image.Alternative)
            .WithTheme((theme, border) => border.Background(theme.Palette.ControlBackground))
            .Child(width < 40 ? new TextBlock() : MutedText("加载中…").Center());

    /// <summary>
    /// 异步加载图片并替换占位内容；按比例模式会根据像素尺寸调整高度。
    /// </summary>
    /// <param name="box">图片框。</param>
    /// <param name="image">图片模型。</param>
    /// <param name="stretch">拉伸方式。</param>
    /// <param name="maxWidth">按比例模式的最大宽度；为空表示固定尺寸。</param>
    private async void LoadInto(Border box, CardImage image, Stretch stretch, double? maxWidth)
    {
        var loaded = await Images.LoadAsync(image.Source, _owner);
        if (loaded is null)
        {
            if (box.Width >= 40)
            {
                box.Child(
                    MutedText(
                            string.IsNullOrEmpty(image.Alternative)
                                ? "图片加载失败"
                                : $"图片加载失败：{image.Alternative}"
                        )
                        .Center()
                        .TextWrapping(TextWrapping.Wrap)
                );
            }

            return;
        }

        if (maxWidth is double limit)
        {
            double width = Math.Min(limit, loaded.PixelWidth);
            box.Width = width;
            box.Height = Math.Min(600, width * loaded.PixelHeight / loaded.PixelWidth);
        }

        box.Child(new Image().Source(loaded.Source).StretchMode(stretch));
    }

    /// <summary>
    /// 创建弱化颜色的文字。
    /// </summary>
    /// <param name="text">文字内容。</param>
    /// <returns>文字元素。</returns>
    public static TextBlock MutedText(string text) =>
        new TextBlock()
            .Text(text)
            .ThemedFontSize(ThemeFontSize.Default)
            .WithTheme(
                (theme, block) =>
                    block.Foreground(
                        theme.Palette.WindowText.Lerp(theme.Palette.WindowBackground, 0.4)
                    )
            );

    /// <summary>
    /// 创建错误提示文字。
    /// </summary>
    /// <param name="text">错误描述。</param>
    /// <returns>文字元素。</returns>
    private static TextBlock ErrorText(string text) =>
        new TextBlock()
            .Text(text)
            .TextWrapping(TextWrapping.Wrap)
            .WithTheme((theme, block) => block.Foreground(theme.Palette.Error));

    /// <summary>
    /// 计算卡片背景色：在窗口背景上略微偏向前景色。
    /// </summary>
    /// <param name="theme">当前主题。</param>
    /// <returns>卡片背景色。</returns>
    public static Color SurfaceColor(Theme theme) =>
        theme.Palette.WindowBackground.Lerp(theme.Palette.WindowText, 0.06);

    /// <summary>
    /// 设置元素所在的网格列。
    /// </summary>
    /// <param name="element">元素。</param>
    /// <param name="column">列序号。</param>
    /// <returns>同一元素。</returns>
    private static UIElement Placed(UIElement element, int column)
    {
        Grid.SetColumn(element, column);
        return element;
    }

    /// <summary>
    /// 把字节数格式化为易读的大小。
    /// </summary>
    /// <param name="bytes">字节数。</param>
    /// <returns>格式化后的大小。</returns>
    private static string FormatSize(long bytes) =>
        bytes switch
        {
            < 1024 => $"{bytes} B",
            < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
            < 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024:0.#} MB",
            _ => $"{bytes / 1024.0 / 1024 / 1024:0.#} GB",
        };
}

/// <summary>
/// 定义卡片与按钮主题色。
/// </summary>
public static class CardColors
{
    /// <summary>
    /// 根据主题名称返回颜色；none 或未知名称返回 null。
    /// </summary>
    /// <param name="theme">主题名称。</param>
    /// <returns>主题色。</returns>
    public static Color? ForTheme(string theme) =>
        theme switch
        {
            "primary" => Color.FromHex("#5865F2"),
            "success" => Color.FromHex("#3BA55D"),
            "danger" => Color.FromHex("#ED4245"),
            "warning" => Color.FromHex("#FAA61A"),
            "info" => Color.FromHex("#00A8FC"),
            "secondary" => Color.FromHex("#80848E"),
            _ => null,
        };
}
