namespace RobinCode.MessageBox.Client.Cards;

/// <summary>
/// 构建由一到多张卡片组成的卡片消息。
/// </summary>
public sealed class CardMessageBuilder
{
    /// <summary>
    /// 已添加的卡片。
    /// </summary>
    private readonly List<Card> _cards = [];

    /// <summary>
    /// 消息标签。
    /// </summary>
    private string[] _tags = [];

    /// <summary>
    /// 添加一张卡片。
    /// </summary>
    /// <param name="configure">配置卡片主题与模块。</param>
    /// <returns>当前构建器。</returns>
    public CardMessageBuilder AddCard(Action<CardBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var card = new CardBuilder();
        configure(card);
        _cards.Add(card.ToCard());
        return this;
    }

    /// <summary>
    /// 设置消息标签，替换之前设置的标签。
    /// </summary>
    /// <param name="tags">标签标识；为空时表示未分类消息。</param>
    /// <returns>当前构建器。</returns>
    public CardMessageBuilder WithTags(params string[] tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        _tags = tags;
        return this;
    }

    /// <summary>
    /// 获取卡片消息模型。
    /// </summary>
    /// <returns>卡片消息模型。</returns>
    public CardMessage ToCardMessage() => new(_cards.ToArray());

    /// <summary>
    /// 序列化为卡片 JSON 数组，不做协议校验。
    /// </summary>
    /// <param name="indented">是否缩进输出，便于阅读；默认紧凑输出以节省消息大小。</param>
    /// <returns>卡片 JSON。</returns>
    public string ToJson(bool indented = false) =>
        CardSerializer.Serialize(ToCardMessage(), indented);

    /// <summary>
    /// 序列化并校验，生成卡片消息内容。
    /// </summary>
    /// <param name="indented">是否缩进输出；默认紧凑输出以节省消息大小。</param>
    /// <returns>已校验的消息内容。</returns>
    /// <exception cref="MessageValidationException">卡片违反协议约束或标签不合法时抛出。</exception>
    public MessageContent Build(bool indented = false) =>
        MessageContent.Card(ToJson(indented), _tags);
}

/// <summary>
/// 配置单张卡片的主题、尺寸和模块。
/// </summary>
public sealed class CardBuilder
{
    /// <summary>
    /// 已添加的模块。
    /// </summary>
    private readonly List<CardModule> _modules = [];

    /// <summary>
    /// 主题色名称。
    /// </summary>
    private string _theme = "primary";

    /// <summary>
    /// 尺寸名称。
    /// </summary>
    private string _size = "lg";

    /// <summary>
    /// 覆盖主题色的颜色。
    /// </summary>
    private string? _color;

    /// <summary>
    /// 设置侧边主题色。
    /// </summary>
    /// <param name="theme">主题色。</param>
    /// <returns>当前构建器。</returns>
    public CardBuilder Theme(CardTheme theme)
    {
        _theme = CardNames.Of(theme);
        return this;
    }

    /// <summary>
    /// 设置卡片尺寸。
    /// </summary>
    /// <param name="size">卡片尺寸。</param>
    /// <returns>当前构建器。</returns>
    public CardBuilder Size(CardSize size)
    {
        _size = CardNames.Of(size);
        return this;
    }

    /// <summary>
    /// 设置覆盖主题色的颜色。
    /// </summary>
    /// <param name="hex">#RRGGBB 格式的颜色。</param>
    /// <returns>当前构建器。</returns>
    public CardBuilder Color(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        _color = hex;
        return this;
    }

    /// <summary>
    /// 添加标题模块。
    /// </summary>
    /// <param name="text">纯文本标题。</param>
    /// <returns>当前构建器。</returns>
    public CardBuilder Header(string text) => Module(new HeaderModule(text));

    /// <summary>
    /// 添加 Markdown 文字模块。
    /// </summary>
    /// <param name="markdown">Markdown 正文。</param>
    /// <returns>当前构建器。</returns>
    public CardBuilder Markdown(string markdown) => Section(new MarkdownText(markdown));

    /// <summary>
    /// 添加纯文本文字模块。
    /// </summary>
    /// <param name="text">纯文本正文。</param>
    /// <returns>当前构建器。</returns>
    public CardBuilder PlainText(string text) => Section(new PlainText(text));

    /// <summary>
    /// 添加文字模块，可附带图片或按钮。
    /// </summary>
    /// <param name="text">正文。</param>
    /// <param name="accessory">附带的图片或按钮；为空表示没有附件。</param>
    /// <param name="mode">附件位置。</param>
    /// <returns>当前构建器。</returns>
    public CardBuilder Section(
        CardText text,
        CardElement? accessory = null,
        SectionMode mode = SectionMode.Right
    ) => Module(new SectionModule(text, CardNames.Of(mode), accessory));

    /// <summary>
    /// 添加多栏 Markdown 文字模块。
    /// </summary>
    /// <param name="columns">栏数，1 到 3。</param>
    /// <param name="fields">按从左到右、从上到下排列的 Markdown 文本。</param>
    /// <returns>当前构建器。</returns>
    public CardBuilder Fields(int columns, params string[] fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return Section(
            new ParagraphText(columns, fields.Select(field => new MarkdownText(field)).ToArray())
        );
    }

    /// <summary>
    /// 添加分割线。
    /// </summary>
    /// <returns>当前构建器。</returns>
    public CardBuilder Divider() => Module(new DividerModule());

    /// <summary>
    /// 添加按网格排列的图片组。
    /// </summary>
    /// <param name="images">1 到 9 张图片。</param>
    /// <returns>当前构建器。</returns>
    public CardBuilder ImageGroup(params CardImage[] images) =>
        Module(new ImageGroupModule(images));

    /// <summary>
    /// 添加按原始比例纵向排列图片的容器。
    /// </summary>
    /// <param name="images">1 到 9 张图片。</param>
    /// <returns>当前构建器。</returns>
    public CardBuilder Container(params CardImage[] images) => Module(new ContainerModule(images));

    /// <summary>
    /// 添加以小号文字显示的备注模块。
    /// </summary>
    /// <param name="elements">1 到 10 个文本或图片元素。</param>
    /// <returns>当前构建器。</returns>
    public CardBuilder Context(params CardElement[] elements) =>
        Module(new ContextModule(elements));

    /// <summary>
    /// 添加按钮组。
    /// </summary>
    /// <param name="buttons">1 到 4 个按钮。</param>
    /// <returns>当前构建器。</returns>
    public CardBuilder Buttons(params CardButton[] buttons) =>
        Module(new ActionGroupModule(buttons));

    /// <summary>
    /// 添加文件模块。
    /// </summary>
    /// <param name="url">http 或 https 下载地址。</param>
    /// <param name="title">显示的文件名；为空时使用地址中的文件名。</param>
    /// <param name="size">可选的文件字节数。</param>
    /// <returns>当前构建器。</returns>
    public CardBuilder File(string url, string? title = null, long? size = null)
    {
        ArgumentNullException.ThrowIfNull(url);
        string name = title
            ?? (
                Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
                    ? Path.GetFileName(uri.AbsolutePath)
                    : url
            );
        return Module(new FileModule(url, name, size));
    }

    /// <summary>
    /// 添加倒计时模块。
    /// </summary>
    /// <param name="endTime">结束时间。</param>
    /// <param name="mode">显示方式。</param>
    /// <param name="startTime">开始时间；<see cref="CountdownMode.Second"/> 模式必填。</param>
    /// <returns>当前构建器。</returns>
    public CardBuilder Countdown(
        DateTimeOffset endTime,
        CountdownMode mode = CountdownMode.Day,
        DateTimeOffset? startTime = null
    )
    {
        if (mode == CountdownMode.Second && startTime is null)
        {
            throw new ArgumentException("second 模式需要开始时间。", nameof(startTime));
        }

        return Module(
            new CountdownModule(
                CardNames.Of(mode),
                mode == CountdownMode.Second ? startTime : null,
                endTime
            )
        );
    }

    /// <summary>
    /// 添加任意模块模型。
    /// </summary>
    /// <param name="module">模块；不能是 <see cref="UnsupportedModule"/>。</param>
    /// <returns>当前构建器。</returns>
    public CardBuilder Module(CardModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (module is UnsupportedModule)
        {
            throw new ArgumentException("无法构建不受支持的模块。", nameof(module));
        }

        _modules.Add(module);
        return this;
    }

    /// <summary>
    /// 生成卡片模型。
    /// </summary>
    /// <returns>卡片模型。</returns>
    internal Card ToCard() => new(_theme, _color, _size, _modules.ToArray());
}
