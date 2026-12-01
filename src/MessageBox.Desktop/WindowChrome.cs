using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using MessageBox.Rendering;

namespace MessageBox.Desktop;

/// <summary>
/// 自定义标题栏：隐藏系统标题栏但保留原生边框、阴影、圆角和边缘缩放，由应用绘制标题与窗口按钮。
/// 标题栏区域内命中 Panel 的空白处由系统视为标题（可拖动、双击最大化），按钮等控件正常响应点击，
/// 因此标题栏中的留白应由 Panel 承担，纯文本应关闭命中测试。
/// </summary>
internal static class WindowChrome
{
    /// <summary>
    /// 对话框标题栏高度（DIP）。
    /// </summary>
    public const double DialogTitleBarHeight = 32;

    /// <summary>
    /// 窗口按钮宽度（DIP），与 Windows 11 原生按钮一致。
    /// </summary>
    private const double CaptionButtonWidth = 46;

    /// <summary>
    /// 窗口按钮图标字体，Windows 10 及以上自带。
    /// </summary>
    private const string GlyphFont = "Segoe MDL2 Assets";

    /// <summary>
    /// 普通窗口按钮样式名。
    /// </summary>
    private const string CaptionStyle = "caption";

    /// <summary>
    /// 关闭按钮样式名，悬停时显示红色背景。
    /// </summary>
    private const string CloseStyle = "caption-close";

    /// <summary>
    /// 窗口按钮的共享样式表：透明无边框，悬停与按下时显示半透明底色。
    /// </summary>
    private static readonly StyleSheet Sheet = CreateSheet();

    /// <summary>
    /// 创建窗口按钮区域：可选的最小化、最大化/还原，以及关闭按钮。
    /// </summary>
    /// <param name="window">所属窗口。</param>
    /// <param name="resizable">是否显示最小化和最大化按钮。</param>
    /// <returns>按钮区域，高度随所在标题栏拉伸。</returns>
    public static StackPanel CaptionButtons(Window window, bool resizable)
    {
        var buttons = new StackPanel().Horizontal().StretchVertical().StyleSheet(Sheet);
        if (resizable)
        {
            var maximize = CaptionButton(MaximizeGlyph(window.WindowState), CaptionStyle)
                .OnClick(() =>
                {
                    if (window.WindowState == WindowState.Maximized)
                        window.Restore();
                    else
                        window.Maximize();
                });
            window.WindowStateChanged += state => maximize.Content(MaximizeGlyph(state));
            buttons.Children(
                CaptionButton("\uE921", CaptionStyle).OnClick(window.Minimize),
                maximize
            );
        }
        buttons.Add(CaptionButton("\uE8BB", CloseStyle).OnClick(window.Close));
        return buttons;
    }

    /// <summary>
    /// 为固定大小的对话框启用自定义标题栏，并把标题栏与内容组合为窗口内容。
    /// </summary>
    /// <param name="dialog">对话框窗口。</param>
    /// <param name="title">标题文本，同时作为任务栏标题。</param>
    /// <param name="content">对话框主体。</param>
    /// <returns>跟随主题背景、包含标题栏的根元素。</returns>
    public static Border Dialog(Window dialog, string title, UIElement content)
    {
        dialog.Title(title).ExtendClientAreaTitleBarHeight(DialogTitleBarHeight);
        var root = new DockPanel().Children(
            new Grid()
                .Columns("*,auto")
                .Height(DialogTitleBarHeight)
                .Padding(new Thickness(12, 0, 0, 0))
                .DockTop()
                .Children(
                    TitleText(title).ThemedFontSize(ThemeFontSize.Small),
                    CaptionButtons(dialog, resizable: false).Column(1)
                ),
            content
        );
        return new Border()
            .WithTheme((theme, border) => border.Background(theme.Palette.WindowBackground))
            .Child(root);
    }

    /// <summary>
    /// 创建不参与命中测试的标题文本，使其所在位置仍可拖动窗口。
    /// </summary>
    /// <param name="text">标题文本。</param>
    /// <returns>文本元素。</returns>
    public static TextBlock TitleText(string text) =>
        new TextBlock().Text(text).CenterVertical().IsHitTestVisible(false);

    /// <summary>
    /// 根据窗口状态选择最大化或还原图标。
    /// </summary>
    /// <param name="state">窗口状态。</param>
    /// <returns>图标字符。</returns>
    private static string MaximizeGlyph(WindowState state) =>
        state == WindowState.Maximized ? "\uE923" : "\uE922";

    /// <summary>
    /// 创建单个窗口按钮。
    /// </summary>
    /// <param name="glyph">图标字符。</param>
    /// <param name="style">样式名。</param>
    /// <returns>按钮。</returns>
    private static Button CaptionButton(string glyph, string style) =>
        new Button()
            .Content(glyph)
            .StyleName(style)
            .Width(CaptionButtonWidth)
            .StretchVertical()
            .FontFamily(GlyphFont)
            .FontSize(10);

    /// <summary>
    /// 构建窗口按钮样式表。
    /// </summary>
    /// <returns>样式表。</returns>
    private static StyleSheet CreateSheet()
    {
        var sheet = new StyleSheet();
        sheet.Define(CaptionStyle, () =>
            ButtonStyle(
                theme => theme.Palette.WindowText.WithAlpha(theme.IsDark ? (byte)26 : (byte)20),
                theme => theme.Palette.WindowText.WithAlpha(theme.IsDark ? (byte)40 : (byte)32),
                null
            )
        );
        sheet.Define(CloseStyle, () =>
            ButtonStyle(
                _ => Color.FromRgb(0xC4, 0x2B, 0x1C),
                _ => Color.FromRgb(0xC4, 0x2B, 0x1C).Lerp(Color.Black, 0.15),
                Color.White
            )
        );
        return sheet;
    }

    /// <summary>
    /// 创建透明无边框、仅在悬停和按下时显示底色的按钮样式。
    /// </summary>
    /// <param name="hot">悬停底色。</param>
    /// <param name="pressed">按下底色。</param>
    /// <param name="activeForeground">悬停或按下时的前景色；为空则保持主题前景色。</param>
    /// <returns>按钮样式。</returns>
    private static Style ButtonStyle(
        Func<Theme, Color> hot,
        Func<Theme, Color> pressed,
        Color? activeForeground
    )
    {
        List<SetterBase> hotSetters = [Setter.Create(Control.BackgroundProperty, hot)];
        List<SetterBase> pressedSetters = [Setter.Create(Control.BackgroundProperty, pressed)];
        if (activeForeground is Color foreground)
        {
            hotSetters.Add(Setter.Create(TextElement.ForegroundProperty, foreground));
            pressedSetters.Add(Setter.Create(TextElement.ForegroundProperty, foreground));
        }
        return Style.DeriveFromDefault<Button>(
            setters:
            [
                Setter.Create(Control.BackgroundProperty, Color.Transparent),
                Setter.Create(Control.BorderThicknessProperty, 0.0),
                Setter.Create(Control.CornerRadiusProperty, 0.0),
                Setter.Create(Control.PaddingProperty, new Thickness(0)),
            ],
            triggers:
            [
                new StateTrigger { Match = VisualStateFlags.Hot, Setters = hotSetters },
                new StateTrigger { Match = VisualStateFlags.Pressed, Setters = pressedSetters },
            ]
        );
    }
}
