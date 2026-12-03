namespace RobinCode.MessageBox.Client.Cards;

/// <summary>
/// 卡片和按钮的主题色。
/// </summary>
public enum CardTheme
{
    /// <summary>
    /// 主色。
    /// </summary>
    Primary,

    /// <summary>
    /// 成功。
    /// </summary>
    Success,

    /// <summary>
    /// 危险。
    /// </summary>
    Danger,

    /// <summary>
    /// 警告。
    /// </summary>
    Warning,

    /// <summary>
    /// 信息。
    /// </summary>
    Info,

    /// <summary>
    /// 次要。
    /// </summary>
    Secondary,

    /// <summary>
    /// 不显示侧边主题色。
    /// </summary>
    None,
}

/// <summary>
/// 卡片尺寸。
/// </summary>
public enum CardSize
{
    /// <summary>
    /// 超小。
    /// </summary>
    ExtraSmall,

    /// <summary>
    /// 小。
    /// </summary>
    Small,

    /// <summary>
    /// 中。
    /// </summary>
    Medium,

    /// <summary>
    /// 大（默认）。
    /// </summary>
    Large,
}

/// <summary>
/// 图片尺寸。
/// </summary>
public enum CardImageSize
{
    /// <summary>
    /// 小图。
    /// </summary>
    Small,

    /// <summary>
    /// 大图（默认）。
    /// </summary>
    Large,
}

/// <summary>
/// 文字模块附件的位置。
/// </summary>
public enum SectionMode
{
    /// <summary>
    /// 附件在左侧。
    /// </summary>
    Left,

    /// <summary>
    /// 附件在右侧（默认）。
    /// </summary>
    Right,
}

/// <summary>
/// 倒计时显示方式。
/// </summary>
public enum CountdownMode
{
    /// <summary>
    /// 显示天、时、分、秒。
    /// </summary>
    Day,

    /// <summary>
    /// 显示时、分、秒。
    /// </summary>
    Hour,

    /// <summary>
    /// 显示从开始时间到结束时间的秒级进度，需要开始时间。
    /// </summary>
    Second,
}

/// <summary>
/// 协议中枚举值的字符串名称。
/// </summary>
internal static class CardNames
{
    /// <summary>
    /// 获取主题色名称。
    /// </summary>
    /// <param name="theme">主题色。</param>
    /// <returns>协议名称。</returns>
    public static string Of(CardTheme theme) =>
        theme switch
        {
            CardTheme.Primary => "primary",
            CardTheme.Success => "success",
            CardTheme.Danger => "danger",
            CardTheme.Warning => "warning",
            CardTheme.Info => "info",
            CardTheme.Secondary => "secondary",
            CardTheme.None => "none",
            _ => throw new ArgumentOutOfRangeException(nameof(theme)),
        };

    /// <summary>
    /// 获取卡片尺寸名称。
    /// </summary>
    /// <param name="size">卡片尺寸。</param>
    /// <returns>协议名称。</returns>
    public static string Of(CardSize size) =>
        size switch
        {
            CardSize.ExtraSmall => "xs",
            CardSize.Small => "sm",
            CardSize.Medium => "md",
            CardSize.Large => "lg",
            _ => throw new ArgumentOutOfRangeException(nameof(size)),
        };

    /// <summary>
    /// 获取图片尺寸名称。
    /// </summary>
    /// <param name="size">图片尺寸。</param>
    /// <returns>协议名称。</returns>
    public static string Of(CardImageSize size) =>
        size switch
        {
            CardImageSize.Small => "sm",
            CardImageSize.Large => "lg",
            _ => throw new ArgumentOutOfRangeException(nameof(size)),
        };

    /// <summary>
    /// 获取附件位置名称。
    /// </summary>
    /// <param name="mode">附件位置。</param>
    /// <returns>协议名称。</returns>
    public static string Of(SectionMode mode) =>
        mode switch
        {
            SectionMode.Left => "left",
            SectionMode.Right => "right",
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };

    /// <summary>
    /// 获取倒计时显示方式名称。
    /// </summary>
    /// <param name="mode">显示方式。</param>
    /// <returns>协议名称。</returns>
    public static string Of(CountdownMode mode) =>
        mode switch
        {
            CountdownMode.Day => "day",
            CountdownMode.Hour => "hour",
            CountdownMode.Second => "second",
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };
}

/// <summary>
/// 创建卡片文本、图片和按钮元素的工厂方法。
/// </summary>
public static class CardElements
{
    /// <summary>
    /// 创建纯文本。
    /// </summary>
    /// <param name="content">文本内容。</param>
    /// <returns>纯文本元素。</returns>
    public static PlainText Plain(string content) => new(content);

    /// <summary>
    /// 创建 Markdown 文本。
    /// </summary>
    /// <param name="content">Markdown 源文本。</param>
    /// <returns>Markdown 文本元素。</returns>
    public static MarkdownText Markdown(string content) => new(content);

    /// <summary>
    /// 创建图片。
    /// </summary>
    /// <param name="source">http 或 https 图片地址。</param>
    /// <param name="alternative">图片无法加载时显示的文字。</param>
    /// <param name="size">图片尺寸。</param>
    /// <param name="circle">是否裁剪为圆形。</param>
    /// <returns>图片元素。</returns>
    public static CardImage Image(
        string source,
        string alternative = "",
        CardImageSize size = CardImageSize.Large,
        bool circle = false
    ) => new(source, alternative, CardNames.Of(size), circle);

    /// <summary>
    /// 创建点击后在浏览器中打开链接的按钮。
    /// </summary>
    /// <param name="text">按钮文字。</param>
    /// <param name="url">http 或 https 地址。</param>
    /// <param name="theme">按钮主题色。</param>
    /// <returns>按钮元素。</returns>
    public static CardButton LinkButton(
        string text,
        string url,
        CardTheme theme = CardTheme.Primary
    ) => new(CardNames.Of(theme), new PlainText(text), "link", url);

    /// <summary>
    /// 创建点击后回传值的按钮；仅在支持回传的环境中生效。
    /// </summary>
    /// <param name="text">按钮文字。</param>
    /// <param name="value">回传值。</param>
    /// <param name="theme">按钮主题色。</param>
    /// <returns>按钮元素。</returns>
    public static CardButton ValueButton(
        string text,
        string value,
        CardTheme theme = CardTheme.Primary
    ) => new(CardNames.Of(theme), new PlainText(text), "return-val", value);
}
