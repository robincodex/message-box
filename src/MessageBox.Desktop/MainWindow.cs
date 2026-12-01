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
    /// 获取频道与标签筛选控件容器。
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
    /// 获取总览或整个订阅中启用的频道，键为“消息站标识/频道标识”。
    /// </summary>
    private readonly HashSet<string> _enabledChannels = new(StringComparer.Ordinal);

    /// <summary>
    /// 记录上次显示的频道，目录刷新时只自动启用新增频道。
    /// </summary>
    private readonly HashSet<string> _knownChannels = new(StringComparer.Ordinal);

    /// <summary>
    /// 保存当前可见数量，连接状态更新时不重新绑定消息列表。
    /// </summary>
    private int _visibleCount;

    /// <summary>
    /// 获取标题栏显示的当前导航名称。
    /// </summary>
    private readonly ObservableValue<string> _heading = new(L.T("总览", "Overview"));

    /// <summary>
    /// 获取当前可见消息数或空状态提示。
    /// </summary>
    private readonly ObservableValue<string> _status = new(
        L.T("添加订阅以接收消息", "Add a subscription to receive messages")
    );

    /// <summary>
    /// 获取当前是否选中了订阅或其频道，用于显示通知设置按钮。
    /// </summary>
    private readonly ObservableValue<bool> _subscriptionSelected = new(false);

    /// <summary>
    /// 获取当前导航项。
    /// </summary>
    private NavigationEntry _selected = new("overview", L.T("总览", "Overview"), null, null);

    /// <summary>
    /// 获取当前导航条目列表，用于通知点击后定位。
    /// </summary>
    private List<NavigationEntry> _entries = [];

    /// <summary>
    /// 获取当前列表中显示的消息，用于定位单条消息。
    /// </summary>
    private CachedMessage[] _visible = [];

    /// <summary>
    /// 标识导航刷新，防止重新绑定造成递归选择事件。
    /// </summary>
    private bool _refreshing;

    /// <summary>
    /// 标识程序主动高亮消息，避免选择事件立即清除高亮。
    /// </summary>
    private bool _highlighting;

    /// <summary>
    /// 获取是否以开机启动方式隐藏启动。
    /// </summary>
    private readonly bool _startHidden;

    /// <summary>
    /// 获取第二个实例启动时发出的激活信号。
    /// </summary>
    private readonly EventWaitHandle _activation;

    /// <summary>
    /// 获取激活信号的等待注册，窗口关闭时注销。
    /// </summary>
    private RegisteredWaitHandle? _activationWait;

    /// <summary>
    /// 获取托盘图标。
    /// </summary>
    private TrayIcon? _tray;

    /// <summary>
    /// 标识用户已选择退出，关闭时不再最小化到托盘。
    /// </summary>
    private bool _exiting;

    /// <summary>
    /// 标识当前是否为 Debug 开发构建；开发时关闭主界面直接退出，不驻留托盘，便于反复启动调试。
    /// </summary>
#if DEBUG
    private const bool IsDevelopment = true;
#else
    private const bool IsDevelopment = false;
#endif

    /// <summary>
    /// 标识本次运行是否已经提示过“仍在托盘运行”。
    /// </summary>
    private bool _trayHintShown;

    /// <summary>
    /// 获取最近一条系统通知，点击通知时据此定位。
    /// </summary>
    private DesktopNotification? _lastNotification;

    /// <summary>
    /// 保存长期状态与一次性事件订阅。
    /// </summary>
    /// <param name="state">应用级缓存与连接任务所有者。</param>
    /// <param name="startHidden">是否只驻留托盘而不显示主界面。</param>
    /// <param name="activation">其他实例请求显示主界面时发出的信号。</param>
    public MainWindow(DesktopState state, bool startHidden, EventWaitHandle activation)
    {
        _state = state;
        _startHidden = startHidden;
        _activation = activation;
        _renderer = new MessageRenderer(_images);
        this.Resizable(1100, 760, minWidth: 760, minHeight: 520);
        this.OnLoaded(() =>
        {
            if (_startHidden)
                Hide();
            Refresh(true, true);
            _tray = new TrayIcon(
                L.T("消息盒子", "Message Box"),
                L.T("显示主界面", "Open"),
                L.T("退出", "Exit")
            );
            _tray.OpenRequested += ShowFromTray;
            _tray.ExitRequested += ExitApplication;
            _tray.NotificationClicked += OpenLastNotification;
            SynchronizationContext ui = SynchronizationContext.Current!;
            _activationWait = ThreadPool.RegisterWaitForSingleObject(
                _activation,
                (_, _) => ui.Post(_ => ShowFromTray(), null),
                null,
                Timeout.Infinite,
                executeOnlyOnce: false
            );
            _state.Start();
        });
        this.OnClosing(args =>
        {
            if (IsDevelopment || _exiting || _state.Settings.CloseAction != "tray" || _tray is null)
                return;
            args.Cancel = true;
            Hide();
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                _tray.ShowNotification(
                    L.T("消息盒子", "Message Box"),
                    L.T("仍在托盘中运行", "Still running in the tray")
                );
            }
        });
        this.OnClosed(() =>
        {
            _state.Changed -= Refresh;
            _state.Notified -= OnNotified;
            _activationWait?.Unregister(null);
            _tray?.Dispose();
            _images.Dispose();
        });
        _state.Changed += Refresh;
        _state.Notified += OnNotified;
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
            .WithTheme((theme, list) => list.ItemHeight(theme.Metrics.FontSize + 22))
            .ItemPadding(new Thickness(10, 0, 10, 0))
            .BorderThickness(0)
            .WithTheme((theme, list) => list.Background(SidebarColor(theme)))
            .OnSelectionChanged(item =>
            {
                if (_refreshing || item is not NavigationEntry entry)
                    return;
                _selected = entry;
                _heading.Value = entry.Label.Trim();
                _subscriptionSelected.Value = entry.SubscriptionId is not null;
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
                // 消息行只用于阅读，点击后不保留选中高亮；通知定位的高亮除外。
                if (item is not null && !_highlighting)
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
                                        .MutedText("")
                                        .Register(context, "time")
                                        .CenterVertical(),
                                    MessageRenderer
                                        .MutedText("")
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
                .Child(
                    new TextBlock()
                        .Text(L.T("消息盒子", "Message Box"))
                        .ThemedFontSize(ThemeFontSize.Large)
                        .Bold()
                        .CenterVertical()
                ),
            new Border()
                .Padding(new Thickness(8))
                .WithTheme((theme, border) => border.Background(FooterColor(theme)))
                .DockBottom()
                .Child(
                    new Grid()
                        .Columns("*,auto")
                        .Spacing(8)
                        .Children(
                            new Button()
                                .Content(L.T("＋ 添加订阅", "＋ Add subscription"))
                                .StretchHorizontal()
                                .OnClick(AddSubscription),
                            new Button()
                                .Content("⚙")
                                .Column(1)
                                .OnClick(() => _ = SettingsWindow.ShowAsync(this, _state))
                        )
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
                        new TextBlock()
                            .BindText(_heading)
                            .ThemedFontSize(ThemeFontSize.Large)
                            .Bold()
                            .CenterVertical(),
                        MessageRenderer.MutedText("").BindText(_status).Column(1).CenterVertical(),
                        new Button()
                            .Content(L.T("🔔 通知", "🔔 Notifications"))
                            .BindIsVisible(_subscriptionSelected)
                            .Column(2)
                            .CenterVertical()
                            .OnClick(EditNotifications)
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
        this.Title(L.T("消息盒子", "Message Box"))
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
    /// 从托盘或其他实例请求恢复并激活主界面。
    /// </summary>
    private void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            Restore();
        Activate();
    }

    /// <summary>
    /// 用户从托盘选择退出：不再最小化到托盘，直接关闭主界面结束程序。
    /// </summary>
    private void ExitApplication()
    {
        _exiting = true;
        Close();
    }

    /// <summary>
    /// 显示系统通知并记住定位目标。
    /// </summary>
    /// <param name="notification">待显示的通知。</param>
    private void OnNotified(DesktopNotification notification)
    {
        _lastNotification = notification;
        _tray?.ShowNotification(notification.Title, notification.Text);
    }

    /// <summary>
    /// 点击通知后显示主界面，打开对应频道并定位到消息。
    /// </summary>
    private void OpenLastNotification()
    {
        if (_lastNotification is not { } target)
            return;
        ShowFromTray();
        Navigate(target.SubscriptionId, target.ChannelId, target.MessageId);
    }

    /// <summary>
    /// 切换到指定订阅或频道并重新启用全部标签；指定消息时滚动并高亮该消息。
    /// </summary>
    /// <param name="subscriptionId">本地订阅标识。</param>
    /// <param name="channelId">频道标识；为空表示整个订阅。</param>
    /// <param name="messageId">消息标识；为空表示不定位单条消息。</param>
    private void Navigate(string subscriptionId, string? channelId, string? messageId)
    {
        int index = _entries.FindIndex(entry => entry.Key == $"{subscriptionId}/{channelId}");
        if (index < 0)
            index = _entries.FindIndex(entry => entry.Key == subscriptionId);
        if (index < 0)
            return;
        _refreshing = true;
        try
        {
            _navigation.SelectedIndex = index;
        }
        finally
        {
            _refreshing = false;
        }
        _selected = _entries[index];
        _heading.Value = _selected.Label.Trim();
        _subscriptionSelected.Value = true;
        BuildFilters(true);
        LoadMessages();
        int message = Array.FindIndex(_visible, item => item.Message.Id == messageId);
        if (message < 0)
            return;
        _messages.ScrollIntoView(message);
        _highlighting = true;
        try
        {
            _messages.SelectedIndex = message;
        }
        finally
        {
            _highlighting = false;
        }
    }

    /// <summary>
    /// 编辑当前订阅的系统通知设置，保存后立即生效。
    /// </summary>
    private async void EditNotifications()
    {
        if (_selected.SubscriptionId is not string id)
            return;
        LocalSubscription subscription = _state
            .Store.GetSubscriptions()
            .Single(item => item.Id == id);
        var editor = new NotificationEditor();
        editor.Load(subscription.Info, subscription.NotifyEnabled, subscription.NotifyTags);
        var status = new ObservableValue<string>("");
        var dialog = new Window()
            .Title(L.T($"通知 · {subscription.Name}", $"Notifications · {subscription.Name}"))
            .Fixed(420, 300);
        var save = new Button()
            .Content(L.T("保存", "Save"))
            .OnClick(() =>
            {
                try
                {
                    _state.UpdateNotification(id, editor.Enabled.Value, editor.Tags);
                    dialog.Close();
                }
                catch (Exception exception)
                    when (exception
                            is ArgumentException
                                or InvalidOperationException
                                or Microsoft.Data.Sqlite.SqliteException
                    )
                {
                    status.Value = exception.Message;
                }
            });
        dialog.Content(
            ThemedSurface(
                new DockPanel()
                    .Margin(24)
                    .Children(
                        new StackPanel()
                            .Horizontal()
                            .Spacing(8)
                            .Right()
                            .DockBottom()
                            .Children(
                                new Button().Content(L.T("取消", "Cancel")).OnClick(dialog.Close),
                                save
                            ),
                        new TextBlock()
                            .BindText(status)
                            .ThemedFontSize(ThemeFontSize.Small)
                            .TextWrapping(TextWrapping.Wrap)
                            .DockBottom(),
                        new ScrollViewer()
                            .NoHorizontalScroll()
                            .AutoVerticalScroll()
                            .Content(editor.View)
                    )
            )
        );
        await dialog.ShowDialogAsync(this);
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
            var entries = new List<NavigationEntry>
            {
                new("overview", L.T("总览", "Overview"), null, null),
            };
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
                _heading.Value = _selected.Label.Trim();
                _subscriptionSelected.Value = _selected.SubscriptionId is not null;
                _entries = entries;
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
    /// 根据当前目录生成频道与标签开关：总览和整个订阅可按频道筛选，标签筛选命中任一启用标签的整条消息。
    /// </summary>
    /// <param name="reset">是否因用户切换导航而重新启用全部频道和标签。</param>
    private void BuildFilters(bool reset)
    {
        _filters.Clear();
        if (reset)
        {
            _enabledTags.Clear();
            _knownTags.Clear();
            _enabledChannels.Clear();
            _knownChannels.Clear();
        }
        LocalSubscription[] subscriptions = _state.Store.GetSubscriptions().ToArray();
        if (_selected.SubscriptionId is not null)
            subscriptions = subscriptions
                .Where(item => item.Id == _selected.SubscriptionId)
                .ToArray();
        (string Key, string Name)[] channels = [];
        if (_selected.ChannelId is null)
        {
            bool multipleStations =
                subscriptions.Select(item => item.Info.StationId).Distinct().Count() > 1;
            channels = subscriptions
                .SelectMany(subscription =>
                    subscription.Info.Channels.Select(channel =>
                        (
                            Key: $"{subscription.Info.StationId}/{channel.Id}",
                            Name: multipleStations
                                ? $"# {channel.Name} · {subscription.Name}"
                                : $"# {channel.Name}"
                        )
                    )
                )
                .DistinctBy(channel => channel.Key)
                .ToArray();
        }
        foreach ((string key, string name) in channels)
        {
            if (!_knownChannels.Contains(key))
                _enabledChannels.Add(key);
            _filters.Add(
                FilterCheckBox(name, _enabledChannels.Contains(key))
                    .OnCheckedChanged(value =>
                    {
                        if (value)
                            _enabledChannels.Add(key);
                        else
                            _enabledChannels.Remove(key);
                        LoadMessages();
                    })
            );
        }
        _knownChannels.Clear();
        _knownChannels.UnionWith(channels.Select(channel => channel.Key));
        _enabledChannels.IntersectWith(_knownChannels);
        var tags = subscriptions
            .SelectMany(item => item.Info.Tags.Select(tag => (tag.Id, tag.Name)))
            .Append((Id: MessageLimits.UncategorizedTagId, Name: L.T("未分类", "Uncategorized")))
            .DistinctBy(tag => tag.Id)
            .ToArray();
        foreach ((string id, string name) in tags)
        {
            if (!_knownTags.Contains(id))
                _enabledTags.Add(id);
            _filters.Add(
                FilterCheckBox(name, _enabledTags.Contains(id))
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
    /// 创建筛选栏中的单个开关。
    /// </summary>
    /// <param name="label">显示文本。</param>
    /// <param name="isChecked">初始是否启用。</param>
    /// <returns>筛选复选框。</returns>
    private static CheckBox FilterCheckBox(string label, bool isChecked) =>
        new CheckBox().Content(label).IsChecked(isChecked).Margin(0, 0, 12, 4);

    /// <summary>
    /// 以当前导航、频道与标签条件刷新虚拟列表，不生成每条消息的视图对象。
    /// </summary>
    private void LoadMessages()
    {
        IReadOnlyList<CachedMessage> cached = _state.Store.GetMessages(
            _selected.SubscriptionId,
            _selected.ChannelId
        );
        CachedMessage[] visible = cached
            .Where(item =>
                (
                    _selected.ChannelId is not null
                    || _enabledChannels.Contains($"{item.StationId}/{item.Message.ChannelId}")
                )
                && (
                    item.Message.Tags.Count == 0
                        ? _enabledTags.Contains(MessageLimits.UncategorizedTagId)
                        : item.Message.Tags.Any(_enabledTags.Contains)
                )
            )
            .ToArray();
        _messages.Items(
            visible,
            item => item.Message.Content,
            item => $"{item.StationId}/{item.Message.Id}"
        );
        _visible = visible;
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
                    ? L.T("已失效", "Revoked")
                    : L.T("等待连接", "Waiting")
            )
            : string.Join(" / ", _state.ConnectionStates.Values.Distinct());
        _status.Value =
            _visibleCount == 0
                ? $"{L.T("暂无消息", "No messages")}   {connection}"
                : $"{L.T($"{_visibleCount} 条消息", $"{_visibleCount} messages")}   {connection}";
    }

    /// <summary>
    /// 先校验链接并预览远端目录，只有用户确认后才持久化订阅。
    /// </summary>
    private async void AddSubscription()
    {
        var linkValue = new ObservableValue<string>("");
        var name = new ObservableValue<string>("");
        var status = new ObservableValue<string>(
            L.T(
                "粘贴管理员签发的订阅链接",
                "Paste the subscription link issued by the administrator"
            )
        );
        var busy = new ObservableValue<bool>(false);
        var previewed = new ObservableValue<bool>(false);
        SubscriptionLink? link = null;
        SubscriptionInfo? info = null;
        var notification = new NotificationEditor();
        var detail = new TextBlock().TextWrapping(TextWrapping.Wrap);
        var confirm = new Button().Content(L.T("添加", "Add")).IsEnabled(false);
        var dialog = new Window().Title(L.T("添加订阅", "Add subscription")).Fixed(560, 620);
        using var cancellation = new CancellationTokenSource();
        dialog.OnClosed(() => cancellation.Cancel());
        confirm.OnClick(() =>
        {
            if (link is null || info is null)
                return;
            try
            {
                _state.Add(link, info, name.Value, notification.Enabled.Value, notification.Tags);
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
            .Content(L.T("预览", "Preview"))
            .Bind(UIElement.IsEnabledProperty, busy, value => !value)
            .OnClick(async () =>
            {
                busy.Value = true;
                confirm.IsEnabled = false;
                previewed.Value = false;
                try
                {
                    link = SubscriptionLink.Parse(linkValue.Value);
                    using var client = new StationClient(link);
                    info = await client.GetInfoAsync(cancellation.Token);
                    name.Value = info.Name;
                    string tags = string.Join(", ", info.Tags.Select(item => item.Name));
                    if (info.IncludesUncategorized)
                        tags += (tags.Length == 0 ? "" : ", ") + L.T("未分类", "Uncategorized");
                    detail.Text =
                        $"{L.T("频道", "Channels")}: {string.Join(", ", info.Channels.Select(item => item.Name))}\n{L.T("标签", "Tags")}: {tags}";
                    notification.Load(info, false, null);
                    status.Value =
                        link.BaseUri.Scheme == "http"
                            ? L.T(
                                "连接未加密，请仅在可信网络使用",
                                "Connection is not encrypted; use only on trusted networks"
                            )
                            : L.T("确认后开始同步", "Messages sync after confirmation");
                    previewed.Value = true;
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
                    status.Value = $"{L.T("预览失败", "Preview failed")}: {exception.Message}";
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
                    .Spacing(12)
                    .Margin(24)
                    .Children(
                        new TextBlock().Text(L.T("订阅链接", "Subscription link")),
                        new TextBox()
                            .BindText(linkValue)
                            .Bind(UIElement.IsEnabledProperty, busy, value => !value)
                            .OnTextChanged(_ =>
                            {
                                confirm.IsEnabled = false;
                            }),
                        preview,
                        new TextBlock().Text(L.T("订阅名称", "Subscription name")),
                        new TextBox().BindText(name),
                        new ScrollViewer().Height(80).Content(detail),
                        new ScrollViewer()
                            .Height(130)
                            .NoHorizontalScroll()
                            .AutoVerticalScroll()
                            .BindIsVisible(previewed)
                            .Content(notification.View),
                        new TextBlock()
                            .BindText(status)
                            .ThemedFontSize(ThemeFontSize.Small)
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
