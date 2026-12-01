using Aprillz.MewUI;
using Aprillz.MewUI.Controls;

namespace MessageBox.Rendering;

/// <summary>
/// 让元素字号跟随主题度量变化，用户在运行时修改字号后无需重建界面。
/// </summary>
public static class ThemeFontExtensions
{
    /// <summary>
    /// 按主题字号档位设置字号，主题度量变化时自动更新。
    /// </summary>
    /// <typeparam name="T">文字元素类型。</typeparam>
    /// <param name="element">文字元素。</param>
    /// <param name="size">主题字号档位。</param>
    /// <returns>原元素。</returns>
    public static T ThemedFontSize<T>(this T element, ThemeFontSize size)
        where T : TextElement =>
        element.ThemedFontSize(metrics =>
            size switch
            {
                ThemeFontSize.Small => metrics.FontSizeSmall,
                ThemeFontSize.Medium => metrics.FontSizeMedium,
                ThemeFontSize.Large => metrics.FontSizeLarge,
                ThemeFontSize.ExtraLarge => metrics.FontSizeExtraLarge,
                _ => metrics.FontSize,
            }
        );

    /// <summary>
    /// 按主题度量计算字号，主题度量变化时自动更新。
    /// </summary>
    /// <typeparam name="T">文字元素类型。</typeparam>
    /// <param name="element">文字元素。</param>
    /// <param name="size">根据主题度量计算字号的方法。</param>
    /// <returns>原元素。</returns>
    public static T ThemedFontSize<T>(this T element, Func<ThemeMetrics, double> size)
        where T : TextElement =>
        element.WithTheme((theme, target) => target.FontSize = size(theme.Metrics));
}
