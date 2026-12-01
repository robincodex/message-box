using System.Runtime.Versioning;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using MessageBox.Core.Client;
using MessageBox.Core.Protocol;
using MessageBox.Core.Validation;
using MessageBox.Rendering;

namespace MessageBox.Desktop;

/// <summary>
/// 以类似 Discord 的两栏无间隔布局显示订阅、频道与消息，消息使用可变高度虚拟列表渲染。
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class MainWindow : Window
{
    /// <summary>
    /// 顶部标题栏与底部栏的高度。
    /// </summary>
    private const double BarHeight = 48;

    /// <summary>
    /// 获取应用拥有的缓存与同步服务。
    /// </summary>
    private readonly DesktopState _state;

    /// <summary>
    /// 获取共享的远程图片加载器，窗口关闭时释放。
    /// </summary>
    private readonly RemoteImageLoader _images = new();

    /// <summary>
    /// 获取消息正文渲染器。
    /// </summary>
    private readonly MessageRenderer _renderer;

    /// <summary>
    /// 获取右侧消息列表，模板仅创建可见项。
    /// </summary>
    private ListBox _messages = null!;

    /// <summary>
    /// 获取左侧订阅和频道导航。
    /// </summary>
    private ListBox _navigation = null!;

    /// <summary>
    /// 获取当前频道的标签筛选控件容器。
    /// </summary>
    private WrapPanel _filters = null!;

    /// <summary>
    /// 获取当前启用的标签标识，包含未分类伪标签。
    /// </summary>
    private readonly HashSet<string> _enabledTags = new(StringComparer.Ordinal);

    /// <summary>
    /// 记录上次显示的标签，目录刷新时只自动启用新增标签。
    /// </summary>
    private readonly HashSet<string> _knownTags = new(StringComparer.Ordinal);

    /// <summary>
    /// 保存当前可见数量，连接状态更新时不重新绑定消息列表。
    /// </summary>
    private int _visibleCount;

    /// <summary>
    /// 获取标题栏显示的当前导航名称。
    /// </summary>
    private readonly ObservableValue<string> _heading = new("总览");

    /// <summary>
    /// 获取当前可见消息数或空状态提示。
    /// </summary>
    private readonly ObservableValue<string> _status = new("添加订阅以接收消息");

    /// <summary>
    /// 获取主题按钮上显示的当前主题模式。
    /// </summary>
    private readonly ObservableValue<string> _themeLabel = new("主题：跟随系统");

    /// <summary>
    /// 获取当前导航项。
    /// </summary>
    private NavigationEntry _selected = new("overview", "总览", null, null);

    /// <summary>
    /// 标识导航刷新，防止重新绑定造成递归选择事件。
    /// </summary>
    private bool _refreshing;

    /// <summary>
    /// 保存长期状态与一次性事件订阅。
    /// </summary>
    /// <param name="state">应用级缓存与连接任务所有者。</param>
    public MainWindow(DesktopState state)
    {
        _state = state;
        _renderer = new MessageRenderer(_images);
        this.Resizable(1100, 760, minWidth: 760, minHeight: 520);
        this.OnLoaded(() =>
        {
            Refresh(true, true);
            _state.Start();
        });
        this.OnClosed(() =>
        {
            _state.Changed -= Refresh;
            _images.Dispose();
        });
        _state.Changed += Refresh;
    }

    /// <summary>
    /// 构建侧栏、标题栏、消息区与筛选栏；各区域紧贴，仅以背景深浅区分。不在可重建的布局阶段发起网络操作。
    /// </summary>
    protected override void OnBuild()
    {
        _messages = new ListBox();
        _navigation = new ListBox();
        _filters = new WrapPanel();
        _navigation
            .ItemHeight(34)
            .ItemPadding(new Thickness(10, 0, 10, 0))
            .BorderThickness(0)
            .WithTheme((theme, list) => list.Background(SidebarColor(theme)))
            .OnSelectionChanged(item =>
            {
                if (_refreshing || item is not NavigationEntry entry)
                    return;
                _selected = entry;
                _heading.Value = entry.Label;
                BuildFilters(true);
                LoadMessages();
            });
        _messages
            .VariableHeightPresenter()
            .ItemPadding(new Thickness(0))
            .BorderThickness(0)
            .WithTheme((theme, list) => list.Background(theme.Palette.WindowBackground))
            .OnSelectionChanged(item =>
            {
                // 消息行只用于阅读，点击后不保留选中高亮。
                if (item is not null)
                    _messages.ClearSelection();
            })
            .ItemTemplate<CachedMessage>(
                build: context =>
                    new StackPanel()
                        .Vertical()
                        .Spacing(4)
                        .Padding(new Thickness(16, 8, 16, 8))
                        .Children(
                            new StackPanel()
                                .Horizontal()
                                .Spacing(8)
                                .Children(
                                    new TextBlock().Register(context, "channel").SemiBold(),
                                    MessageRenderer
                                        .MutedText("", 12)
                                        .Register(context, "time")
                                        .CenterVertical(),
                                    MessageRenderer
                                        .MutedText("", 12)
                                        .Register(context, "tags")
                                        .CenterVertical()
                                ),
                            new Border().Register(context, "body")
                        ),
                bind: (_, item, _, context) =>
                {
                    MessageEnvelope message = item.Message;
                    context.Get<TextBlock>("channel").Text = $"# {ChannelName(item)}";
                    context.Get<TextBlock>("time").Text =
                        $"{message.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}";
                    context.Get<TextBlock>("tags").Text =
                        message.Tags.Count == 0
                            ? ""
                            : string.Join("  ", message.Tags.Select(tag => $"🏷 {tag}"));
                    context
                        .Get<Border>("body")
                        .Child(_renderer.Render(message.ContentType, message.Content));
                }
            );
        var sidebarPanel = new DockPanel().Children(
            new Border()
                .Height(BarHeight)
                .Padding(new Thickness(16, 0, 16, 0))
                .WithTheme(
                    (theme, border) =>
                        border
                            .BorderBrush(DividerColor(theme))
                            .BorderThickness(new Thickness(0, 0, 0, 1))
                )
                .DockTop()
                .Child(new TextBlock().Text("消息盒子").FontSize(16).Bold().CenterVertical()),
            new Border()
                .Padding(new Thickness(8))
                .WithTheme((theme, border) => border.Background(FooterColor(theme)))
                .DockBottom()
                .Child(
                    new Button().Content("＋ 添加订阅").StretchHorizontal().OnClick(AddSubscription)
                ),
            _navigation
        );
        var sidebar = new Border()
            .WithTheme((theme, border) => border.Background(SidebarColor(theme)))
            .Child(sidebarPanel);
        var header = new Border()
            .Height(BarHeight)
            .Padding(new Thickness(16, 0, 12, 0))
            .WithTheme(
                (theme, border) =>
                    border
                        .BorderBrush(DividerColor(theme))
                        .BorderThickness(new Thickness(0, 0, 0, 1))
            )
            .DockTop()
            .Child(
                new Grid()
                    .Columns("auto,*,auto")
                    .Spacing(12)
                    .Children(
                        new TextBlock().BindText(_heading).FontSize(16).Bold().CenterVertical(),
                        MessageRenderer
                            .MutedText("", 12)
                            .BindText(_status)
                            .Column(1)
                            .CenterVertical(),
                        new Button()
                            .BindContent(_themeLabel)
                            .Column(2)
                            .CenterVertical()
                            .OnClick(CycleTheme)
                    )
            );
        var footer = new Border()
            .Padding(new Thickness(16, 8, 16, 8))
            .WithTheme(
                (theme, border) =>
                    border
                        .Background(SidebarColor(theme))
                        .BorderBrush(DividerColor(theme))
                        .BorderThickness(new Thickness(0, 1, 0, 0))
            )
            .DockBottom()
            .Child(_filters);
        this.Title("消息盒子")
            .Content(
                ThemedSurface(
                    new Grid()
                        .Columns("240,*")
                        .Children(
                            sidebar,
                            new DockPanel().Column(1).Children(header, footer, _messages)
                        )
                )
            );
    }

    /// <summary>
    /// 按“跟随系统 → 浅色 → 深色”循环切换主题。
    /// </summary>
    private void CycleTheme()
    {
        (ThemeVariant next, string label) = _themeLabel.Value switch
        {
            "主题：跟随系统" => (ThemeVariant.Light, "主题：浅色"),
            "主题：浅色" => (ThemeVariant.Dark, "主题：深色"),
            _ => (ThemeVariant.System, "主题：跟随系统"),
        };
        Application.Current.SetThemeMode(next);
        _themeLabel.Value = label;
    }

    /// <summary>
    /// 查找消息所属频道的显示名称，找不到时使用频道标识。
    /// </summary>
    /// <param name="item">缓存消息。</param>
    /// <returns>频道名称。</returns>
    private string ChannelName(CachedMessage item) =>
        _state
            .Store.GetSubscriptions()
            .Where(subscription => subscription.Info.StationId == item.StationId)
            .SelectMany(subscription => subscription.Info.Channels)
            .FirstOrDefault(channel => channel.Id == item.Message.ChannelId)
            ?.Name
        ?? item.Message.ChannelId;

    /// <summary>
    /// 计算侧栏和底部栏背景：比消息区略深。
    /// </summary>
    /// <param name="theme">当前主题。</param>
    /// <returns>背景色。</returns>
    private static Color SidebarColor(Theme theme) =>
        theme.Palette.WindowBackground.Lerp(Color.Black, theme.IsDark ? 0.22 : 0.035);

    /// <summary>
    /// 计算侧栏底部操作区背景：比侧栏更深。
    /// </summary>
    /// <param name="theme">当前主题。</param>
    /// <returns>背景色。</returns>
    private static Color FooterColor(Theme theme) =>
        theme.Palette.WindowBackground.Lerp(Color.Black, theme.IsDark ? 0.32 : 0.07);

    /// <summary>
    /// 计算栏目之间的细分隔线颜色。
    /// </summary>
    /// <param name="theme">当前主题。</param>
    /// <returns>分隔线颜色。</returns>
    private static Color DividerColor(Theme theme) =>
        theme.Palette.WindowBackground.Lerp(Color.Black, theme.IsDark ? 0.4 : 0.1);

    /// <summary>
    /// 用铺满窗口的主题背景包裹内容；主题切换时整块区域失效，避免保留渲染只重绘控件区域导致窗口边距残留旧主题颜色。
    /// </summary>
    /// <param name="content">窗口实际内容。</param>
    /// <returns>跟随主题的根容器。</returns>
    private static Border ThemedSurface(UIElement content) =>
        new Border()
            .WithTheme((theme, border) => border.Background(theme.Palette.WindowBackground))
            .Child(content);

    /// <summary>
    /// 重新读取本地目录，并尽量保留当前导航选择。
    /// </summary>
    /// <param name="directoryChanged">是否需要重建频道和标签目录。</param>
    /// <param name="messagesChanged">是否需要重新查询消息。</param>
    private void Refresh(bool directoryChanged, bool messagesChanged)
    {
        if (directoryChanged)
        {
            var entries = new List<NavigationEntry> { new("overview", "总览", null, null) };
            foreach (LocalSubscription subscription in _state.Store.GetSubscriptions())
            {
                entries.Add(new(subscription.Id, subscription.Name, subscription.Id, null));
                foreach (SubscriptionChannel channel in subscription.Info.Channels)
                {
                    entries.Add(
                        new(
                            $"{subscription.Id}/{channel.Id}",
                            $"   # {channel.Name}",
                            subscription.Id,
                            channel.Id
                        )
                    );
                }
            }
            _refreshing = true;
            try
            {
                _navigation.Items(entries, entry => entry.Label, entry => entry.Key);
                _navigation.SelectedIndex = Math.Max(
                    0,
                    entries.FindIndex(entry => entry.Key == _selected.Key)
                );
                _selected = entries[_navigation.SelectedIndex];
                _heading.Value = _selected.Label;
            }
            finally
            {
                _refreshing = false;
            }
            BuildFilters(false);
        }
        if (directoryChanged || messagesChanged)
            LoadMessages();
        else
            UpdateStatus();
    }

    /// <summary>
    /// 根据当前目录生成标签开关，筛选命中任一启用标签的整条消息。
    /// </summary>
    /// <param name="reset">是否因用户切换导航而重新启用全部标签。</param>
    private void BuildFilters(bool reset)
    {
        _filters.Clear();
        if (reset)
        {
            _enabledTags.Clear();
            _knownTags.Clear();
        }
        IEnumerable<LocalSubscription> subscriptions = _state.Store.GetSubscriptions();
        if (_selected.SubscriptionId is not null)
            subscriptions = subscriptions.Where(item => item.Id == _selected.SubscriptionId);
        var tags = subscriptions
            .SelectMany(item => item.Info.Tags.Select(tag => (tag.Id, tag.Name)))
            .Append((Id: MessageLimits.UncategorizedTagId, Name: "未分类"))
            .DistinctBy(tag => tag.Id)
            .ToArray();
        foreach ((string id, string name) in tags)
        {
            if (!_knownTags.Contains(id))
                _enabledTags.Add(id);
            _filters.Add(
                new CheckBox()
                    .Content(name)
                    .IsChecked(_enabledTags.Contains(id))
                    .Margin(0, 0, 12, 4)
                    .OnCheckedChanged(value =>
                    {
                        if (value)
                            _enabledTags.Add(id);
                        else
                            _enabledTags.Remove(id);
                        LoadMessages();
                    })
            );
        }
        _knownTags.Clear();
        _knownTags.UnionWith(tags.Select(tag => tag.Id));
        _enabledTags.IntersectWith(_knownTags);
    }

    /// <summary>
    /// 以当前导航与标签条件刷新虚拟列表，不生成每条消息的视图对象。
    /// </summary>
    private void LoadMessages()
    {
        IReadOnlyList<CachedMessage> cached = _state.Store.GetMessages(
            _selected.SubscriptionId,
            _selected.ChannelId
        );
        CachedMessage[] visible = cached
            .Where(item =>
                item.Message.Tags.Count == 0
                    ? _enabledTags.Contains(MessageLimits.UncategorizedTagId)
                    : item.Message.Tags.Any(_enabledTags.Contains)
            )
            .ToArray();
        _messages.Items(
            visible,
            item => item.Message.Content,
            item => $"{item.StationId}/{item.Message.Id}"
        );
        _visibleCount = visible.Length;
        UpdateStatus();
    }

    /// <summary>
    /// 仅更新状态文本，不重置虚拟列表与用户滚动位置。
    /// </summary>
    private void UpdateStatus()
    {
        string connection = _selected.SubscriptionId is string id
            ? _state.ConnectionStates.GetValueOrDefault(
                id,
                _state.Store.GetSubscriptions().Single(item => item.Id == id).IsRevoked
                    ? "已失效"
                    : "等待连接"
            )
            : string.Join(" / ", _state.ConnectionStates.Values.Distinct());
        _status.Value =
            _visibleCount == 0
                ? $"暂无消息   {connection}"
                : $"{_visibleCount} 条消息   {connection}";
    }

    /// <summary>
    /// 先校验链接并预览远端目录，只有用户确认后才持久化订阅。
    /// </summary>
    private async void AddSubscription()
    {
        var linkValue = new ObservableValue<string>("");
        var name = new ObservableValue<string>("");
        var status = new ObservableValue<string>("粘贴管理员签发的订阅链接");
        var busy = new ObservableValue<bool>(false);
        SubscriptionLink? link = null;
        SubscriptionInfo? info = null;
        var detail = new TextBlock().TextWrapping(TextWrapping.Wrap);
        var confirm = new Button().Content("添加").IsEnabled(false);
        var dialog = new Window().Title("添加订阅").Fixed(520, 460);
        using var cancellation = new CancellationTokenSource();
        dialog.OnClosed(() => cancellation.Cancel());
        confirm.OnClick(() =>
        {
            if (link is null || info is null)
                return;
            try
            {
                _state.Add(link, info, name.Value);
                dialog.Close();
            }
            catch (Exception exception)
                when (exception
                        is ArgumentException
                            or InvalidOperationException
                            or System.Security.Cryptography.CryptographicException
                            or Microsoft.Data.Sqlite.SqliteException
                )
            {
                status.Value = exception.Message;
            }
        });
        var preview = new Button()
            .Content("预览")
            .Bind(UIElement.IsEnabledProperty, busy, value => !value)
            .OnClick(async () =>
            {
                busy.Value = true;
                confirm.IsEnabled = false;
                try
                {
                    link = SubscriptionLink.Parse(linkValue.Value);
                    using var client = new StationClient(link);
                    info = await client.GetInfoAsync(cancellation.Token);
                    name.Value = info.Name;
                    detail.Text =
                        $"频道：{string.Join(", ", info.Channels.Select(item => item.Name))}\n标签：{string.Join(", ", info.Tags.Select(item => item.Name))}{(info.IncludesUncategorized ? "，未分类" : "")}";
                    status.Value =
                        link.BaseUri.Scheme == "http"
                            ? "连接未加密，请仅在可信网络使用"
                            : "确认后开始同步";
                    confirm.IsEnabled = true;
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                catch (Exception exception)
                    when (exception
                            is FormatException
                                or HttpRequestException
                                or System.Text.Json.JsonException
                                or InvalidDataException
                                or OperationCanceledException
                    )
                {
                    status.Value = $"预览失败：{exception.Message}";
                }
                finally
                {
                    busy.Value = false;
                }
            });
        dialog.Content(
            ThemedSurface(
                new StackPanel()
                    .Vertical()
                    .Spacing(14)
                    .Margin(24)
                    .Children(
                        new TextBlock().Text("订阅链接"),
                        new TextBox()
                            .BindText(linkValue)
                            .Bind(UIElement.IsEnabledProperty, busy, value => !value)
                            .OnTextChanged(_ =>
                            {
                                confirm.IsEnabled = false;
                            }),
                        preview,
                        new TextBlock().Text("订阅名称"),
                        new TextBox().BindText(name),
                        new ScrollViewer().Height(100).Content(detail),
                        new TextBlock()
                            .BindText(status)
                            .FontSize(12)
                            .TextWrapping(TextWrapping.Wrap),
                        confirm
                    )
            )
        );
        await dialog.ShowDialogAsync(this);
    }
}

/// <summary>
/// 描述导航条目与本地查询范围。
/// </summary>
/// <param name="Key">在导航刷新之间保持稳定的键。</param>
/// <param name="Label">界面显示名称。</param>
/// <param name="SubscriptionId">为空表示总览。</param>
/// <param name="ChannelId">为空表示全部频道。</param>
internal sealed record NavigationEntry(
    string Key,
    string Label,
    string? SubscriptionId,
    string? ChannelId
);
