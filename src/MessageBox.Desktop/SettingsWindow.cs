using System.Runtime.Versioning;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using MessageBox.Core.Client;

namespace MessageBox.Desktop;

/// <summary>
/// 编辑主题、语言、字体、启动与关闭行为及本地保留期限的设置窗口。
/// </summary>
[SupportedOSPlatform("windows")]
internal static class SettingsWindow
{
    /// <summary>
    /// 获取可选字体，第一个空值表示系统默认字体。
    /// </summary>
    private static readonly string[] Fonts =
    [
        "",
        "Microsoft YaHei UI",
        "DengXian",
        "SimSun",
        "Segoe UI",
        "Arial",
        "Consolas",
    ];

    /// <summary>
    /// 获取可选字号。
    /// </summary>
    private static readonly double[] FontSizes = [11, 12, 13, 14, 15, 16, 18];

    /// <summary>
    /// 获取可选的本地保留天数。
    /// </summary>
    private static readonly int[] RetentionOptions = [7, 30, 90, 180, 365];

    /// <summary>
    /// 将偏好中的主题名称转换为框架主题模式。
    /// </summary>
    /// <param name="theme">system、light 或 dark。</param>
    /// <returns>主题模式。</returns>
    public static ThemeVariant ThemeVariantOf(string theme) =>
        theme switch
        {
            "light" => ThemeVariant.Light,
            "dark" => ThemeVariant.Dark,
            _ => ThemeVariant.System,
        };

    /// <summary>
    /// 以模态方式显示设置；保存后主题、开机启动、关闭行为和保留期限立即生效，语言和字体重启后生效。
    /// </summary>
    /// <param name="owner">所属窗口。</param>
    /// <param name="state">应用状态。</param>
    /// <returns>窗口关闭时完成的任务。</returns>
    public static async Task ShowAsync(Window owner, DesktopState state)
    {
        ClientSettings current = state.Settings;
        string[] fonts = Fonts.Contains(current.FontFamily)
            ? Fonts
            : [.. Fonts, current.FontFamily];
        double[] sizes = FontSizes.Contains(current.FontSize)
            ? FontSizes
            : [.. FontSizes.Append(current.FontSize).Order()];
        int[] retention = RetentionOptions.Contains(current.RetentionDays)
            ? RetentionOptions
            : [.. RetentionOptions.Append(current.RetentionDays).Order()];

        var theme = Choice(
            [L.T("跟随系统", "System"), L.T("浅色", "Light"), L.T("深色", "Dark")],
            ClientSettings.Themes.ToList().IndexOf(current.Theme)
        );
        var language = Choice(
            [L.T("跟随系统", "System"), "简体中文", "English"],
            ClientSettings.Languages.ToList().IndexOf(current.Language)
        );
        var font = Choice(
            [.. fonts.Select(item => item.Length == 0 ? L.T("系统默认", "System default") : item)],
            Array.IndexOf(fonts, current.FontFamily)
        );
        var fontSize = Choice(
            [
                .. sizes.Select(item =>
                    item.ToString(System.Globalization.CultureInfo.InvariantCulture)
                ),
            ],
            Array.IndexOf(sizes, current.FontSize)
        );
        var close = Choice(
            [L.T("最小化到托盘", "Minimize to tray"), L.T("退出程序", "Exit")],
            ClientSettings.CloseActions.ToList().IndexOf(current.CloseAction)
        );
        var days = Choice(
            [.. retention.Select(item => L.T($"{item} 天", $"{item} days"))],
            Array.IndexOf(retention, current.RetentionDays)
        );
        var launch = new ObservableValue<bool>(current.LaunchAtStartup);
        var showOnStartup = new ObservableValue<bool>(current.ShowWindowOnStartup);
        var status = new ObservableValue<string>(
            L.T("语言和字体在重启后生效", "Language and font apply after restart")
        );
        var dialog = new Window().Title(L.T("设置", "Settings")).Fixed(460, 520);
        var save = new Button()
            .Content(L.T("保存", "Save"))
            .OnClick(() =>
            {
                var next = current with
                {
                    Theme = ClientSettings.Themes[theme.SelectedIndex],
                    Language = ClientSettings.Languages[language.SelectedIndex],
                    FontFamily = fonts[font.SelectedIndex],
                    FontSize = sizes[fontSize.SelectedIndex],
                    CloseAction = ClientSettings.CloseActions[close.SelectedIndex],
                    RetentionDays = retention[days.SelectedIndex],
                    LaunchAtStartup = launch.Value,
                    ShowWindowOnStartup = showOnStartup.Value,
                };
                try
                {
                    state.SaveSettings(next);
                }
                catch (Exception exception)
                    when (exception
                            is ArgumentException
                                or UnauthorizedAccessException
                                or InvalidOperationException
                                or System.Security.SecurityException
                                or IOException
                                or Microsoft.Data.Sqlite.SqliteException
                    )
                {
                    status.Value = exception.Message;
                    return;
                }
                Application.Current.SetThemeMode(ThemeVariantOf(next.Theme));
                dialog.Close();
                if (
                    next.Language != current.Language
                    || next.FontFamily != current.FontFamily
                    || next.FontSize != current.FontSize
                )
                {
                    owner.ShowToast(
                        L.T("语言和字体将在重启后生效", "Language and font apply after restart")
                    );
                }
            });
        dialog.Content(
            new Border()
                .WithTheme((value, border) => border.Background(value.Palette.WindowBackground))
                .Child(
                    new StackPanel()
                        .Vertical()
                        .Spacing(12)
                        .Margin(24)
                        .Children(
                            Row(L.T("主题", "Theme"), theme),
                            Row(L.T("语言", "Language"), language),
                            Row(L.T("字体", "Font"), font),
                            Row(L.T("字号", "Font size"), fontSize),
                            Row(L.T("关闭主界面时", "On close"), close),
                            Row(L.T("本地保留", "Keep messages"), days),
                            new CheckBox()
                                .Content(L.T("开机启动", "Launch at startup"))
                                .BindIsChecked(launch),
                            new CheckBox()
                                .Content(L.T("开机启动时显示主界面", "Show window at startup"))
                                .BindIsChecked(showOnStartup)
                                .Bind(UIElement.IsEnabledProperty, launch, (bool value) => value),
                            new TextBlock()
                                .BindText(status)
                                .FontSize(ThemeFontSize.Small)
                                .TextWrapping(TextWrapping.Wrap),
                            new StackPanel()
                                .Horizontal()
                                .Spacing(8)
                                .Right()
                                .Children(
                                    new Button()
                                        .Content(L.T("取消", "Cancel"))
                                        .OnClick(dialog.Close),
                                    save
                                )
                        )
                )
        );
        await dialog.ShowDialogAsync(owner);
    }

    /// <summary>
    /// 创建选中指定项的下拉框。
    /// </summary>
    /// <param name="items">选项文本。</param>
    /// <param name="selected">选中索引；无效时选中第一项。</param>
    /// <returns>下拉框。</returns>
    private static ComboBox Choice(string[] items, int selected) =>
        new ComboBox().Items(items).SelectedIndex(Math.Max(0, selected));

    /// <summary>
    /// 创建左侧标签、右侧控件的设置行。
    /// </summary>
    /// <param name="label">设置名称。</param>
    /// <param name="control">设置控件。</param>
    /// <returns>设置行。</returns>
    private static Grid Row(string label, FrameworkElement control) =>
        new Grid()
            .Columns("130,*")
            .Children(new TextBlock().Text(label).CenterVertical(), control.Column(1));
}
