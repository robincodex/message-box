using System.Runtime.Versioning;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using MessageBox.Core.Client;
using MessageBox.Rendering;

namespace MessageBox.Desktop;

/// <summary>
/// 编辑主题、语言、字体、启动与关闭行为及本地保留期限的设置窗口。
/// </summary>
[SupportedOSPlatform("windows")]
internal static class SettingsWindow
{
    /// <summary>
    /// 本机字体族名称，首次打开设置时枚举并缓存。
    /// </summary>
    private static readonly Lazy<IReadOnlyList<string>> InstalledFonts = new(SystemFonts.Enumerate);

    /// <summary>
    /// 获取可选字号，与偏好校验允许的范围一致。
    /// </summary>
    private static readonly double[] FontSizes =
    [
        .. Enumerable.Range(10, 15).Select(size => (double)size),
    ];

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
    /// 以模态方式显示设置；字体和字号选择后立即预览，未保存关闭时恢复；语言重启后生效，其余设置保存后立即生效。
    /// </summary>
    /// <param name="owner">所属窗口。</param>
    /// <param name="state">应用状态。</param>
    /// <param name="images">主界面共用的图片加载器，用于清除图片缓存。</param>
    /// <returns>窗口关闭时完成的任务。</returns>
    public static async Task ShowAsync(Window owner, DesktopState state, RemoteImageLoader images)
    {
        ClientSettings current = state.Settings;
        List<string> fonts = ["", .. InstalledFonts.Value];
        if (!fonts.Contains(current.FontFamily, StringComparer.OrdinalIgnoreCase))
            fonts.Insert(1, current.FontFamily);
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
        string family = current.FontFamily;
        bool refreshingFonts = false;
        bool fontsApplied = true;
        bool saved = false;
        var fontFilter = new TextBox().Placeholder(L.T("筛选字体…", "Filter fonts…"));
        var fontList = new ListBox().Height(180);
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
            L.T("语言在重启后生效", "Language applies after restart")
        );

        void ShowFonts(string filter)
        {
            List<string> visible =
            [
                .. fonts.Where(item =>
                    FontLabel(item)
                        .Contains(filter.Trim(), StringComparison.CurrentCultureIgnoreCase)
                ),
            ];
            refreshingFonts = true;
            fontList.Items(visible, FontLabel, item => item);
            int index = visible.FindIndex(item =>
                string.Equals(item, family, StringComparison.OrdinalIgnoreCase)
            );
            fontList.SelectedIndex = index;
            if (index >= 0)
                fontList.ScrollIntoView(index);
            refreshingFonts = false;
        }

        void PreviewFonts()
        {
            fontsApplied = ThemeFonts.Apply(family, sizes[fontSize.SelectedIndex]);
            if (!fontsApplied)
                status.Value = L.T("字体将在重启后生效", "Font applies after restart");
        }

        fontFilter.OnTextChanged(ShowFonts);
        fontList.OnSelectionChanged(item =>
        {
            if (refreshingFonts || item is not string selected)
                return;
            family = selected;
            PreviewFonts();
        });
        fontSize.OnSelectionChanged(_ => PreviewFonts());
        ShowFonts("");

        var clearImages = new Button().Content(L.T("清除", "Clear")).Left();

        async Task ClearImagesAsync()
        {
            clearImages.IsEnabled = false;
            try
            {
                int count = await images.ClearCacheAsync();
                status.Value = L.T($"已清除 {count} 张缓存图片", $"Cleared {count} cached images");
            }
            catch (Microsoft.Data.Sqlite.SqliteException exception)
            {
                status.Value = exception.Message;
            }
            finally
            {
                clearImages.IsEnabled = true;
            }
        }

        clearImages.OnClick(() => _ = ClearImagesAsync());

        var dialog = new Window().Fixed(480, 704 + WindowChrome.DialogTitleBarHeight);
        var save = new Button()
            .Content(L.T("保存", "Save"))
            .OnClick(() =>
            {
                var next = current with
                {
                    Theme = ClientSettings.Themes[theme.SelectedIndex],
                    Language = ClientSettings.Languages[language.SelectedIndex],
                    FontFamily = family,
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
                saved = true;
                Application.Current.SetThemeMode(ThemeVariantOf(next.Theme));
                dialog.Close();
                bool fontChanged =
                    next.FontFamily != current.FontFamily || next.FontSize != current.FontSize;
                if (next.Language != current.Language || (fontChanged && !fontsApplied))
                {
                    owner.ShowToast(
                        L.T("部分设置将在重启后生效", "Some settings apply after restart")
                    );
                }
            });
        dialog.Content(
            WindowChrome.Dialog(
                dialog,
                L.T("设置", "Settings"),
                new StackPanel()
                    .Vertical()
                    .Spacing(12)
                    .Margin(24)
                    .Children(
                        Row(L.T("主题", "Theme"), theme),
                        Row(L.T("语言", "Language"), language),
                        Row(
                            L.T("字体", "Font"),
                            new StackPanel().Vertical().Spacing(6).Children(fontFilter, fontList)
                        ),
                        Row(L.T("字号", "Font size"), fontSize),
                        Row(L.T("关闭主界面时", "On close"), close),
                        Row(L.T("本地保留", "Keep messages"), days),
                        Row(L.T("图片缓存", "Image cache"), clearImages),
                        new CheckBox()
                            .Content(L.T("开机启动", "Launch at startup"))
                            .BindIsChecked(launch),
                        new CheckBox()
                            .Content(L.T("开机启动时显示主界面", "Show window at startup"))
                            .BindIsChecked(showOnStartup)
                            .Bind(UIElement.IsEnabledProperty, launch, (bool value) => value),
                        new TextBlock()
                            .BindText(status)
                            .ThemedFontSize(ThemeFontSize.Small)
                            .TextWrapping(TextWrapping.Wrap),
                        new StackPanel()
                            .Horizontal()
                            .Spacing(8)
                            .Right()
                            .Children(
                                new Button().Content(L.T("取消", "Cancel")).OnClick(dialog.Close),
                                save
                            )
                    )
            )
        );
        await dialog.ShowDialogAsync(owner);
        if (!saved)
            ThemeFonts.Apply(current.FontFamily, current.FontSize);
    }

    /// <summary>
    /// 获取字体在列表中的显示名称，空字符串显示为系统默认。
    /// </summary>
    /// <param name="family">字体名称。</param>
    /// <returns>显示名称。</returns>
    private static string FontLabel(string family) =>
        family.Length == 0 ? L.T("系统默认", "System default") : family;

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
            .Children(new TextBlock().Text(label).Top().Margin(0, 6, 0, 0), control.Column(1));
}
