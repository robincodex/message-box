using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using Aprillz.MewUI;
using MessageBox.Core.Client;

namespace MessageBox.Desktop;

/// <summary>
/// 根据客户端偏好生成主题度量，并在运行时替换全局字体与字号。
/// </summary>
/// <remarks>
/// MewUI 0.22.1 只公开了启动前设置度量的入口，这里通过 <see cref="UnsafeAccessorAttribute"/>
/// 调用框架内部的主题刷新流程（AOT 兼容）；框架内部结构变化导致访问失败时返回 false，由调用方提示重启。
/// </remarks>
[SupportedOSPlatform("windows")]
internal static class ThemeFonts
{
    /// <summary>
    /// 按偏好中的字体和基准字号推算各档位字号。
    /// </summary>
    /// <param name="settings">客户端偏好。</param>
    /// <returns>主题度量。</returns>
    public static ThemeMetrics MetricsOf(ClientSettings settings) =>
        MetricsOf(settings.FontFamily, settings.FontSize);

    /// <summary>
    /// 按字体和基准字号推算各档位字号。
    /// </summary>
    /// <param name="family">字体名称，空字符串表示系统默认字体。</param>
    /// <param name="size">基准字号。</param>
    /// <returns>主题度量。</returns>
    public static ThemeMetrics MetricsOf(string family, double size) =>
        ThemeMetrics.Default with
        {
            FontFamily = family,
            FontSize = size,
            FontSizeSmall = size - 1,
            FontSizeMedium = size + 2,
            FontSizeLarge = size + 4,
            FontSizeExtraLarge = size + 8,
        };

    /// <summary>
    /// 在运行中的应用上替换字体与字号，并通知所有窗口重新应用主题。
    /// </summary>
    /// <param name="family">字体名称，空字符串表示系统默认字体。</param>
    /// <param name="size">基准字号。</param>
    /// <returns>成功替换返回 true；框架不支持时返回 false。</returns>
    public static bool Apply(string family, double size)
    {
        Application application = Application.Current;
        ThemeMetrics metrics = MetricsOf(family, size);
        Theme old = application.Theme;
        if (old.Metrics == metrics)
            return true;
        try
        {
            DefaultMetrics(null) = metrics;
            ResetCachedDefaultThemes(null);
            CachedTheme(ThemeManagerOf(application)) = null;
            ApplyThemeChange(application, old, application.Theme);
            return true;
        }
        catch (Exception exception)
            when (exception is MissingFieldException or MissingMethodException)
        {
            return false;
        }
    }

    /// <summary>
    /// 访问主题管理器的默认度量静态字段，绕过其“运行后不可修改”的检查。
    /// </summary>
    /// <param name="owner">占位参数，仅用于指明声明类型。</param>
    /// <returns>字段引用。</returns>
    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "<DefaultMetrics>k__BackingField")]
    private static extern ref ThemeMetrics DefaultMetrics(ThemeManager? owner);

    /// <summary>
    /// 清空按默认度量缓存的浅色与深色主题。
    /// </summary>
    /// <param name="owner">占位参数，仅用于指明声明类型。</param>
    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "ResetCachedDefaultThemes")]
    private static extern void ResetCachedDefaultThemes(ThemeManager? owner);

    /// <summary>
    /// 访问应用的主题管理器字段。
    /// </summary>
    /// <param name="application">应用实例。</param>
    /// <returns>字段引用。</returns>
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_themeManager")]
    private static extern ref ThemeManager ThemeManagerOf(Application application);

    /// <summary>
    /// 访问主题管理器缓存的当前主题，置空后下次读取会按新度量重新生成。
    /// </summary>
    /// <param name="manager">主题管理器。</param>
    /// <returns>字段引用。</returns>
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_cachedTheme")]
    private static extern ref Theme? CachedTheme(ThemeManager manager);

    /// <summary>
    /// 向所有窗口广播主题变化，使样式与主题回调重新执行。
    /// </summary>
    /// <param name="application">应用实例。</param>
    /// <param name="oldTheme">变化前的主题。</param>
    /// <param name="newTheme">变化后的主题。</param>
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ApplyThemeChange")]
    private static extern void ApplyThemeChange(
        Application application,
        Theme oldTheme,
        Theme newTheme
    );
}
