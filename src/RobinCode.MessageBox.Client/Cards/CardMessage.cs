namespace RobinCode.MessageBox.Client.Cards;

/// <summary>
/// 表示一条卡片消息，由一到多张卡片按顺序组成。
/// </summary>
/// <param name="Cards">消息中的卡片。</param>
public sealed record CardMessage(IReadOnlyList<Card> Cards);

/// <summary>
/// 表示一张卡片及其模块。
/// </summary>
/// <param name="Theme">侧边主题色名称，`none` 表示不显示侧边。</param>
/// <param name="Color">覆盖主题色的 `#RRGGBB` 颜色；为空时使用主题色。</param>
/// <param name="Size">卡片尺寸：xs、sm、md 或 lg。</param>
/// <param name="Modules">按显示顺序排列的模块。</param>
public sealed record Card(
    string Theme,
    string? Color,
    string Size,
    IReadOnlyList<CardModule> Modules
);

/// <summary>
/// 卡片模块的基类。
/// </summary>
/// <param name="Type">协议中的模块类型名称。</param>
public abstract record CardModule(string Type);

/// <summary>
/// 标题模块，只显示纯文本。
/// </summary>
/// <param name="Text">标题文本。</param>
public sealed record HeaderModule(string Text) : CardModule("header");

/// <summary>
/// 文字模块，可在左侧或右侧附带图片或按钮。
/// </summary>
/// <param name="Text">正文。</param>
/// <param name="Mode">附件位置：left 或 right。</param>
/// <param name="Accessory">附带的图片或按钮；为空表示没有附件。</param>
public sealed record SectionModule(CardText Text, string Mode, CardElement? Accessory)
    : CardModule("section");

/// <summary>
/// 分割线模块。
/// </summary>
public sealed record DividerModule() : CardModule("divider");

/// <summary>
/// 图片组模块，多张图片按网格排列。
/// </summary>
/// <param name="Images">图片列表。</param>
public sealed record ImageGroupModule(IReadOnlyList<CardImage> Images) : CardModule("image-group");

/// <summary>
/// 容器模块，图片按原始比例纵向排列。
/// </summary>
/// <param name="Images">图片列表。</param>
public sealed record ContainerModule(IReadOnlyList<CardImage> Images) : CardModule("container");

/// <summary>
/// 备注模块，以小号文字和图片显示附加信息。
/// </summary>
/// <param name="Elements">文本或图片元素。</param>
public sealed record ContextModule(IReadOnlyList<CardElement> Elements) : CardModule("context");

/// <summary>
/// 按钮组模块。
/// </summary>
/// <param name="Buttons">按钮列表。</param>
public sealed record ActionGroupModule(IReadOnlyList<CardButton> Buttons)
    : CardModule("action-group");

/// <summary>
/// 文件模块，显示文件名并可在浏览器中打开下载地址。
/// </summary>
/// <param name="Source">文件的 http 或 https 地址。</param>
/// <param name="Title">显示的文件名。</param>
/// <param name="Size">可选的文件字节数。</param>
public sealed record FileModule(string Source, string Title, long? Size) : CardModule("file");

/// <summary>
/// 倒计时模块。
/// </summary>
/// <param name="Mode">显示方式：day、hour 或 second。</param>
/// <param name="StartTime">second 模式的起始时间；其他模式为空。</param>
/// <param name="EndTime">结束时间。</param>
public sealed record CountdownModule(string Mode, DateTimeOffset? StartTime, DateTimeOffset EndTime)
    : CardModule("countdown");

/// <summary>
/// 客户端暂不支持的模块，保留类型名以显示占位。
/// </summary>
/// <param name="Type">原始模块类型。</param>
public sealed record UnsupportedModule(string Type) : CardModule(Type);

/// <summary>
/// 可出现在模块中的元素基类。
/// </summary>
public abstract record CardElement;

/// <summary>
/// 文本元素的基类。
/// </summary>
public abstract record CardText : CardElement;

/// <summary>
/// 纯文本，不解析任何标记。
/// </summary>
/// <param name="Content">文本内容。</param>
public sealed record PlainText(string Content) : CardText;

/// <summary>
/// Markdown 文本，按不可信内容渲染。
/// </summary>
/// <param name="Content">Markdown 源文本。</param>
public sealed record MarkdownText(string Content) : CardText;

/// <summary>
/// 多栏文本。
/// </summary>
/// <param name="Columns">栏数，1 到 3。</param>
/// <param name="Fields">按从左到右、从上到下排列的文本。</param>
public sealed record ParagraphText(int Columns, IReadOnlyList<CardText> Fields) : CardText;

/// <summary>
/// 图片元素。
/// </summary>
/// <param name="Source">图片的 http 或 https 地址。</param>
/// <param name="Alternative">图片无法加载时显示的文字。</param>
/// <param name="Size">尺寸：sm 或 lg。</param>
/// <param name="Circle">是否裁剪为圆形。</param>
public sealed record CardImage(string Source, string Alternative, string Size, bool Circle)
    : CardElement;

/// <summary>
/// 按钮元素。
/// </summary>
/// <param name="Theme">按钮主题色名称。</param>
/// <param name="Text">按钮文字。</param>
/// <param name="Click">点击行为：link 打开链接；return-val 仅在支持回传的环境中生效。</param>
/// <param name="Value">链接地址或回传值。</param>
public sealed record CardButton(string Theme, CardText Text, string Click, string Value)
    : CardElement;
