namespace MessageBox.Core.Client;

/// <summary>
/// 描述桌面客户端的本地偏好，保存在客户端数据库中且不包含任何凭据。
/// </summary>
public sealed record ClientSettings
{
    /// <summary>
    /// 获取允许的界面语言：跟随系统、简体中文、英文。
    /// </summary>
    public static IReadOnlyList<string> Languages { get; } = ["system", "zh", "en"];

    /// <summary>
    /// 获取允许的主题模式：跟随系统、浅色、深色。
    /// </summary>
    public static IReadOnlyList<string> Themes { get; } = ["system", "light", "dark"];

    /// <summary>
    /// 获取允许的关闭行为：最小化到托盘或退出程序。
    /// </summary>
    public static IReadOnlyList<string> CloseActions { get; } = ["tray", "exit"];

    /// <summary>
    /// 获取界面语言，默认跟随系统。
    /// </summary>
    public string Language { get; init; } = "system";

    /// <summary>
    /// 获取主题模式，默认跟随系统。
    /// </summary>
    public string Theme { get; init; } = "system";

    /// <summary>
    /// 获取界面字体族名称，空字符串表示系统默认字体。
    /// </summary>
    public string FontFamily { get; init; } = "";

    /// <summary>
    /// 获取界面基础字号。
    /// </summary>
    public double FontSize { get; init; } = 12;

    /// <summary>
    /// 获取关闭主界面时的行为，默认最小化到托盘。
    /// </summary>
    public string CloseAction { get; init; } = "tray";

    /// <summary>
    /// 获取是否随 Windows 登录启动。
    /// </summary>
    public bool LaunchAtStartup { get; init; }

    /// <summary>
    /// 获取开机启动时是否显示主界面；关闭时只驻留托盘。
    /// </summary>
    public bool ShowWindowOnStartup { get; init; }

    /// <summary>
    /// 获取本地消息保留天数，不影响消息站保留期。
    /// </summary>
    public int RetentionDays { get; init; } = 90;

    /// <summary>
    /// 获取是否已经提示过“仍在托盘中运行”；只提示一次，重启后也不再提示。
    /// </summary>
    public bool TrayHintShown { get; init; }

    /// <summary>
    /// 校验所有取值都在支持范围内，避免损坏的配置影响启动。
    /// </summary>
    /// <exception cref="ArgumentException">任一取值不受支持。</exception>
    public void Validate()
    {
        if (!Languages.Contains(Language))
            throw new ArgumentException("不支持的界面语言。", nameof(Language));
        if (!Themes.Contains(Theme))
            throw new ArgumentException("不支持的主题模式。", nameof(Theme));
        if (!CloseActions.Contains(CloseAction))
            throw new ArgumentException("不支持的关闭行为。", nameof(CloseAction));
        if (FontFamily.Length > 100)
            throw new ArgumentException("字体名称过长。", nameof(FontFamily));
        if (!double.IsFinite(FontSize) || FontSize is < 10 or > 24)
            throw new ArgumentException("字号必须在 10 到 24 之间。", nameof(FontSize));
        if (RetentionDays is < 1 or > 3650)
            throw new ArgumentException("保留天数必须在 1 到 3650 之间。", nameof(RetentionDays));
    }
}
