using System.Collections.ObjectModel;
using System.Runtime.Versioning;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using MessageBox.Core.Client;
using MessageBox.Core.Protocol;
using MessageBox.Core.Storage;
using MessageBox.Core.Validation;
using MessageBox.Rendering;
using RobinCode.MessageBox.Client;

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
    private readonly RemoteImageLoader _images;

    /// <summary>
    /// 获取消息正文渲染器。
    /// </summary>
    private readonly MessageRenderer _renderer;

    /// <summary>
    /// 获取按消息站缓存的已解码 logo 及其内容摘要；摘要变化时重新解码。
    /// </summary>
    private readonly Dictionary<string, (string Sha1, ImageSource Source)> _logos = [];

    /// <summary>
    /// 获取内嵌的应用程序图标，主窗口和对话框共用。
    /// </summary>
    internal static IconSource AppIcon { get; } =
        IconSource.FromResource<MainWindow>("MessageBox.Desktop.logo.ico");

    /// <summary>
    /// 获取右侧消息列表，模板仅创建可见项。
    /// </summary>
    private ItemsControl _messages = null!;

    /// <summary>
    /// 获取已实现的消息行，用于按布局位置判断贴底及在重新绑定时定位。
    /// </summary>
    private readonly HashSet<ItemContainer> _realizedMessages = [];

    /// <summary>
    /// 记录待布局确认的定位目标；重绑时底部锚定可能覆盖首次滚动请求。
    /// </summary>
    private string? _pendingMessageLocation;

    /// <summary>
    /// 获取“回到最新消息”按钮的显示状态；按钮叠放在消息列表右下角，仅在未贴底时显示。
    /// </summary>
    private readonly ObservableValue<bool> _showJumpToLatest = new(false);

    /// <summary>
    /// 获取定期检查消息列表是否贴底的定时器；需要在滚动后的布局完成后读取行位置。
    /// </summary>
    private readonly DispatcherTimer _scrollWatcher = new(TimeSpan.FromMilliseconds(200));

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
    /// 消息列表绑定的可变集合；新消息以增量方式追加，避免重置虚拟列表的行高缓存和滚动位置。
    /// </summary>
    private ObservableCollection<CachedMessage> _messageItems = [];

    /// <summary>
    /// 切换单个频道或标签筛选的命令。
    /// </summary>
    private static readonly Command ToggleFilterCommand = new("messagebox.filter.toggle", "");

    /// <summary>
    /// 启用一组全部筛选项的命令。
    /// </summary>
    private static readonly Command SelectAllFiltersCommand = new("messagebox.filter.all", "");

    /// <summary>
    /// 反转一组筛选项启用状态的命令。
    /// </summary>
    private static readonly Command InvertFiltersCommand = new("messagebox.filter.invert", "");

    /// <summary>
    /// 从侧栏右键菜单删除订阅的命令，参数为本地订阅标识。
    /// </summary>
    private static readonly Command DeleteSubscriptionCommand = new(
        "messagebox.subscription.delete",
        ""
    );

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
    /// 获取当前是否选中了具体频道，用于显示通知设置按钮。
    /// </summary>
    private readonly ObservableValue<bool> _notificationChannelSelected = new(false);

    /// <summary>
    /// 获取当前导航项。
    /// </summary>
    private NavigationEntry _selected = new("overview", L.T("总览", "Overview"), null, null);

    /// <summary>
    /// 获取当前导航条目列表，用于通知点击后定位。
    /// </summary>
    private List<NavigationEntry> _entries = [];

    /// <summary>
    /// 标识导航刷新，防止重新绑定造成递归选择事件。
    /// </summary>
    private bool _refreshing;

    /// <summary>
    /// 获取由系统通知定位并高亮的消息键；普通消息行没有选择状态。
    /// </summary>
    private readonly ObservableValue<string?> _highlightedMessageKey = new(null);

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
        RegisterFilterCommands();
        Commands.Register<string>(
            DeleteSubscriptionCommand,
            id => _ = ConfirmDeleteSubscriptionAsync(id),
            _ => true
        );
        _startHidden = startHidden;
        _activation = activation;
        _images = new RemoteImageLoader(state.Store);
        _renderer = new MessageRenderer(_images);
        Icon = AppIcon;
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
            _scrollWatcher.Tick += WatchScroll;
            _scrollWatcher.Start();
            _state.Start();
        });
        this.OnClosing(args =>
        {
            if (IsDevelopment || _exiting || _state.Settings.CloseAction != "tray" || _tray is null)
                return;
            args.Cancel = true;
            Hide();
            if (!_state.Settings.TrayHintShown)
            {
                _tray.ShowNotification(
                    L.T("消息盒子", "Message Box"),
                    L.T("仍在托盘中运行", "Still running in the tray")
                );
                try
                {
                    _state.MarkTrayHintShown();
                }
                catch (Microsoft.Data.Sqlite.SqliteException)
                {
                    // 保存失败只会让下次关闭时再提示一次，不影响隐藏到托盘。
                }
            }
        });
        this.OnClosed(() =>
        {
            _state.Changed -= Refresh;
            _state.Notified -= OnNotified;
            _activationWait?.Unregister(null);
            _scrollWatcher.Dispose();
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
        _realizedMessages.Clear();
        _messages = new ItemsControl();
        _navigation = new ListBox();
        _filters = new WrapPanel();
        _navigation
            .WithTheme((theme, list) => list.ItemHeight(theme.Metrics.FontSize + 22))
            .ItemPadding(new Thickness(10, 0, 10, 0))
            .BorderThickness(0)
            .WithTheme((theme, list) => list.Background(SidebarColor(theme)))
            .OnMouseDown(ShowNavigationMenu)
            .OnSelectionChanged(item =>
            {
                if (_refreshing || item is not NavigationEntry entry)
                    return;
                _selected = entry;
                _heading.Value = entry.Label.Trim();
                _notificationChannelSelected.Value = entry.ChannelId is not null;
                BuildFilters(true);
                LoadMessages(scrollToLatest: true);
            })
            .ItemTemplate<NavigationEntry>(
                build: context =>
                    new Grid()
                        .Columns("auto,*")
                        .Spacing(8)
                        .Children(
                            new Border()
                                .Width(22)
                                .Height(22)
                                .CornerRadius(6)
                                .ClipToBounds(true)
                                .CenterVertical()
                                .WithTheme(
                                    (theme, border) =>
                                        border.Background(theme.Palette.ControlBackground)
                                )
                                .Register(context, "logo"),
                            new TextBlock().Column(1).CenterVertical().Register(context, "label")
                        ),
                bind: (_, entry, _, context) =>
                {
                    var logo = context.Get<Border>("logo");
                    var label = context.Get<TextBlock>("label");
                    label.Text = entry.Label.Trim();
                    logo.IsVisible = entry.StationId is not null;
                    // 频道行没有 logo，缩进到订阅名称下方；隐藏的 logo 列仍保留列间距。
                    label.Margin = new Thickness(entry.ChannelId is null ? 0 : 22, 0, 0, 0);
                    if (entry.StationId is not null)
                        logo.Child(LogoContent(entry.StationId, entry.Label));
                }
            );
        _messages
            .VariableHeightPresenter(ItemsAnchor.Bottom)
            .ItemsSource(new ItemsView<CachedMessage>(_messageItems, keySelector: MessageKey))
            .ItemPadding(Thickness.Zero)
            .BorderThickness(0)
            .WithTheme((theme, list) => list.Background(theme.Palette.WindowBackground))
            .OnKeyDown(ScrollMessagesWithKeyboard)
            .OnMouseDown(e =>
            {
                if (e.Button == MouseButton.Left)
                {
                    _pendingMessageLocation = null;
                    _highlightedMessageKey.Value = null;
                }
            })
            .PrepareContainer<CachedMessage>(
                (container, _, _, _) => _realizedMessages.Add(container)
            )
            .ClearContainer<CachedMessage>(
                (container, _, _, _) => _realizedMessages.Remove(container)
            );
        _messages.ItemTemplate = new DelegateTemplate<CachedMessage>(
            build: context =>
                new Grid().Children(
                    new Border()
                        .Register(context, "highlight")
                        .IsHitTestVisible(false)
                        .WithTheme(
                            (theme, border) =>
                                border.Background(
                                    theme.Palette.WindowBackground.Lerp(theme.Palette.Accent, 0.18)
                                )
                        ),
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
                        )
                ),
            bind: (_, item, _, context) =>
            {
                string key = MessageKey(item);
                context.Bind(
                    context.Get<Border>("highlight"),
                    UIElement.IsVisibleProperty,
                    _highlightedMessageKey,
                    highlighted => highlighted == key
                );
                MessageEnvelope message = item.Message;
                context.Get<TextBlock>("channel").Text = $"# {ChannelName(item)}";
                TextBlock time = context.Get<TextBlock>("time");
                time.Text =
                    $"{message.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}"
                    + (message.UpdatedAt is null ? "" : $" · {L.T("已编辑", "Edited")}");
                time.ToolTip(
                    message.UpdatedAt is { } updatedAt
                        ? L.T(
                            $"编辑时间：{updatedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}",
                            $"Edited at: {updatedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}"
                        )
                        : null
                );
                context.Get<TextBlock>("tags").Text =
                    message.Tags.Count == 0
                        ? ""
                        : string.Join("  ", message.Tags.Select(tag => $"🏷 {tag}"));
                context
                    .Get<Border>("body")
                    .Child(
                        _renderer.Render(
                            message.ContentType,
                            message.Content,
                            new ImageOwner(item.StationId, message.Id)
                        )
                    );
            }
        );
        var sidebarPanel = new DockPanel().Children(
            new Border()
                .Height(BarHeight)
                .WithTheme(
                    (theme, border) =>
                        border
                            .BorderBrush(DividerColor(theme))
                            .BorderThickness(new Thickness(0, 0, 0, 1))
                )
                .DockTop()
                .Child(
                    new Grid()
                        .Padding(new Thickness(16, 0, 16, 0))
                        .Children(
                            WindowChrome
                                .TitleText(L.T("消息盒子", "Message Box"))
                                .ThemedFontSize(ThemeFontSize.Large)
                                .Bold()
                        )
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
                                .OnClick(() => _ = SettingsWindow.ShowAsync(this, _state, _images))
                        )
                ),
            _navigation
        );
        var sidebar = new Border()
            .WithTheme((theme, border) => border.Background(SidebarColor(theme)))
            .Child(sidebarPanel);
        var header = new Border()
            .Height(BarHeight)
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
                    .Padding(new Thickness(16, 0, 0, 0))
                    .Children(
                        WindowChrome
                            .TitleText("")
                            .BindText(_heading)
                            .ThemedFontSize(ThemeFontSize.Large)
                            .Bold(),
                        MessageRenderer
                            .MutedText("")
                            .BindText(_status)
                            .Column(1)
                            .CenterVertical()
                            .IsHitTestVisible(false),
                        // 与回到最新消息按钮一样，让容器负责显隐，避免 MewUI 重放被裁切的按钮。
                        new StackPanel()
                            .Horizontal()
                            .StretchVertical()
                            .Column(2)
                            .Children(
                                new Grid()
                                    .BindIsVisible(_notificationChannelSelected)
                                    .Margin(new Thickness(0, 0, 12, 0))
                                    .CenterVertical()
                                    .Children(
                                        new Button()
                                            .Content(L.T("🔔 通知", "🔔 Notifications"))
                                            .OnClick(EditNotifications)
                                    ),
                                WindowChrome.CaptionButtons(this, resizable: true)
                            )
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
        // MewUI 0.22.1 直接切换按钮显隐时可能只重放中间一条；改由等大的浮层控制显隐。
        var jumpToLatest = new Grid()
            .Right()
            .Bottom()
            .Margin(new Thickness(0, 0, 24, 16))
            .BindIsVisible(_showJumpToLatest)
            .Children(
                new Button()
                    .Content("↓")
                    .Width(40)
                    .Height(40)
                    .CornerRadius(20)
                    .ThemedFontSize(ThemeFontSize.Large)
                    .OnClick(JumpToLatest)
            );
        this.Title(L.T("消息盒子", "Message Box"))
            .ExtendClientAreaTitleBarHeight(BarHeight)
            .Content(
                ThemedSurface(
                    new Grid()
                        .Columns("240,*")
                        .Children(
                            sidebar,
                            new DockPanel()
                                .Column(1)
                                .Children(
                                    header,
                                    footer,
                                    new Grid().Children(_messages, jumpToLatest)
                                )
                        )
                )
            );
    }

    /// <summary>
    /// 从托盘或其他实例请求恢复并激活主界面，并滚动到最新消息。
    /// </summary>
    private void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            Restore();
        Activate();
        JumpToLatest();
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
    /// 主窗口未激活（包括隐藏到托盘）或最小化时，显示系统通知并记住定位目标。
    /// </summary>
    /// <param name="notification">待显示的通知。</param>
    private void OnNotified(DesktopNotification notification)
    {
        if (_tray is not { } tray || (IsActive && WindowState != WindowState.Minimized))
            return;

        _lastNotification = notification;
        tray.ShowNotification(notification.Title, notification.Text);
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
        _notificationChannelSelected.Value = _selected.ChannelId is not null;
        BuildFilters(true);
        LoadMessages(scrollToLatest: true, messageId: messageId);
    }

    /// <summary>
    /// 定位并高亮通知对应的消息；目标不可见时仍回到最新消息。
    /// </summary>
    /// <param name="messageId">通知目标消息的标识。</param>
    private void LocateMessage(string? messageId)
    {
        _highlightedMessageKey.Value = null;
        if (messageId is not null)
        {
            for (int i = 0; i < _messageItems.Count; i++)
            {
                CachedMessage item = _messageItems[i];
                if (item.Message.Id != messageId)
                    continue;
                string key = MessageKey(item);
                _highlightedMessageKey.Value = key;
                RequestMessageLocation(key, i);
                return;
            }
        }
        JumpToLatest();
    }

    /// <summary>
    /// 编辑当前频道的系统通知设置，保存后立即生效。
    /// </summary>
    private async void EditNotifications()
    {
        if (
            _selected.SubscriptionId is not string id
            || _selected.ChannelId is not string channelId
        )
            return;
        var editor = new NotificationEditor();
        var status = new ObservableValue<string>("");
        string channelLabel = _selected.Label.Trim();
        var title = L.T($"通知 · {channelLabel}", $"Notifications · {channelLabel}");
        var dialog = new Window().Fixed(420, 300 + WindowChrome.DialogTitleBarHeight);
        var save = new Button()
            .Content(L.T("保存", "Save"))
            .OnClick(() =>
            {
                try
                {
                    _state.UpdateNotification(id, channelId, editor.Enabled.Value, editor.Tags);
                    dialog.Close();
                }
                catch (Exception exception)
                    when (exception
                            is ArgumentException
                                or InvalidOperationException
                                or Microsoft.Data.Sqlite.SqliteException
                                or System.Text.Json.JsonException
                    )
                {
                    status.Value = exception.Message;
                }
            });
        try
        {
            LocalSubscription subscription = _state
                .Store.GetSubscriptions()
                .Single(item => item.Id == id);
            SubscriptionInfo info = subscription.Info;
            SubscriptionChannel channel = info.Channels.FirstOrDefault(item => item.Id == channelId)
                ?? throw new InvalidOperationException(
                    L.T("频道已不可用。", "This channel is no longer available.")
                );
            _state
                .Store.GetChannelNotifications(id)
                .TryGetValue(channelId, out ChannelNotificationSettings? settings);
            editor.Load(info, channel, settings);
        }
        catch (Exception exception)
            when (exception
                    is InvalidOperationException
                        or Microsoft.Data.Sqlite.SqliteException
                        or System.Text.Json.JsonException
            )
        {
            status.Value =
                $"{L.T("读取通知设置失败", "Could not load notification settings")}: {exception.Message}";
            editor.View.IsEnabled = false;
            save.IsEnabled = false;
        }
        dialog.Content(
            WindowChrome.Dialog(
                dialog,
                title,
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
    /// 右键侧栏订阅行时弹出删除菜单。ListBox 自行处理列表项上的按下事件，
    /// 行模板上的 ContextMenu 收不到右键，因此在列表上按命中的行显示菜单，并阻止右键改变选择。
    /// </summary>
    /// <param name="e">鼠标按下事件。</param>
    private void ShowNavigationMenu(MouseEventArgs e)
    {
        if (
            e.Button != MouseButton.Right
            || !_navigation.TryGetItemIndexAt(e, out int index)
            || index >= _entries.Count
        )
            return;
        e.Handled = true;
        NavigationEntry entry = _entries[index];
        if (entry.StationId is null || entry.SubscriptionId is null)
            return;
        new ContextMenu(
            new Menu().Item(
                L.T("删除订阅", "Delete subscription"),
                DeleteSubscriptionCommand,
                entry.SubscriptionId
            )
        ).Show(_navigation, e.GetPosition(this));
    }

    /// <summary>
    /// 确认后删除订阅：停止同步并清理仅属于该订阅的本地消息，不影响消息站上的数据。
    /// </summary>
    /// <param name="id">本地订阅标识。</param>
    /// <returns>对话框关闭且删除结束时完成的任务。</returns>
    private async Task ConfirmDeleteSubscriptionAsync(string id)
    {
        LocalSubscription? subscription = _state
            .Store.GetSubscriptions()
            .SingleOrDefault(item => item.Id == id);
        if (subscription is null)
            return;
        var status = new ObservableValue<string>("");
        var dialog = new Window().Fixed(420, 200 + WindowChrome.DialogTitleBarHeight);
        var delete = new Button().Content(L.T("删除", "Delete"));
        delete.OnClick(async () =>
        {
            delete.IsEnabled = false;
            try
            {
                await _state.RemoveAsync(id);
                dialog.Close();
            }
            catch (Microsoft.Data.Sqlite.SqliteException exception)
            {
                status.Value = exception.Message;
                delete.IsEnabled = true;
            }
        });
        dialog.Content(
            WindowChrome.Dialog(
                dialog,
                L.T("删除订阅", "Delete subscription"),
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
                                delete
                            ),
                        new TextBlock()
                            .BindText(status)
                            .ThemedFontSize(ThemeFontSize.Small)
                            .TextWrapping(TextWrapping.Wrap)
                            .DockBottom(),
                        new TextBlock()
                            .Text(
                                L.T(
                                    $"确定删除订阅「{subscription.Name}」吗？将停止同步并删除本地保存的该订阅消息，消息站上的数据不受影响。",
                                    $"Delete subscription \"{subscription.Name}\"? Syncing stops and its locally saved messages are removed. Data on the station is not affected."
                                )
                            )
                            .TextWrapping(TextWrapping.Wrap)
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
    /// 创建侧栏订阅条目的 logo：已缓存时显示图片，否则显示名称首字。
    /// </summary>
    /// <param name="stationId">消息站标识。</param>
    /// <param name="name">订阅名称。</param>
    /// <returns>放入 logo 框的内容。</returns>
    private UIElement LogoContent(string stationId, string name)
    {
        CachedImage? cached = _state.Store.GetStationLogo(stationId);
        if (cached is not null)
        {
            if (!_logos.TryGetValue(stationId, out var decoded) || decoded.Sha1 != cached.Sha1)
            {
                decoded = (cached.Sha1, ImageSource.FromBytes(cached.Data));
                _logos[stationId] = decoded;
            }
            return new Image().Source(decoded.Source).StretchMode(Stretch.UniformToFill);
        }
        string initial = name.Trim() is { Length: > 0 } trimmed
            ? trimmed[..1].ToUpperInvariant()
            : "?";
        return new TextBlock().Text(initial).SemiBold().Center();
    }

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
                entries.Add(
                    new(
                        subscription.Id,
                        subscription.Name,
                        subscription.Id,
                        null,
                        subscription.StationId
                    )
                );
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
                _notificationChannelSelected.Value = _selected.ChannelId is not null;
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
    /// 根据当前目录生成筛选菜单；选中具体频道时只列出该频道支持的标签。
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
        foreach ((string key, _) in channels)
            if (!_knownChannels.Contains(key))
                _enabledChannels.Add(key);
        _knownChannels.Clear();
        _knownChannels.UnionWith(channels.Select(channel => channel.Key));
        _enabledChannels.IntersectWith(_knownChannels);
        if (channels.Length > 1)
            _filters.Add(
                FilterButton(
                    L.T("频道筛选", "Channels"),
                    new FilterGroup(_enabledChannels),
                    channels
                )
            );
        SubscriptionInfo[] directories = subscriptions.Select(item => item.Info).ToArray();
        string? selectedChannel = _selected.ChannelId;
        var tagOptions = directories
            .SelectMany(info =>
                selectedChannel is null
                    ? info.Tags
                    : info
                        .Channels.Where(channel => channel.Id == selectedChannel)
                        .SelectMany(info.GetChannelTags)
            )
            .Select(tag => (Key: tag.Id, tag.Name));
        if (selectedChannel is null || directories.Any(info => info.IncludesUncategorized))
            tagOptions = tagOptions.Append(
                (MessageLimits.UncategorizedTagId, L.T("未分类", "Uncategorized"))
            );
        (string Key, string Name)[] tags = tagOptions.DistinctBy(tag => tag.Key).ToArray();
        foreach ((string key, _) in tags)
            if (!_knownTags.Contains(key))
                _enabledTags.Add(key);
        _knownTags.Clear();
        _knownTags.UnionWith(tags.Select(tag => tag.Key));
        _enabledTags.IntersectWith(_knownTags);
        if (tags.Length != 0)
            _filters.Add(
                FilterButton(L.T("标签筛选", "Tags"), new FilterGroup(_enabledTags), tags)
            );
    }

    /// <summary>
    /// 创建一组筛选的下拉按钮：菜单列出每一项并以 ✓ 标记启用，分隔线下方为「全选」「反选」。
    /// </summary>
    /// <param name="label">按钮文字。</param>
    /// <param name="group">该组启用状态与菜单项。</param>
    /// <param name="entries">该组可筛选的键与显示名称。</param>
    /// <returns>点击任意部分都会展开菜单的分割按钮。</returns>
    private SplitButton FilterButton(
        string label,
        FilterGroup group,
        (string Key, string Name)[] entries
    )
    {
        var menu = new Menu();
        foreach ((string key, string name) in entries)
        {
            var item = new MenuItem(
                FilterItemText(name, group.Enabled.Contains(key)),
                ToggleFilterCommand,
                new FilterTarget(group, key)
            );
            group.Items.Add((item, key, name));
            menu.Add(item);
        }
        menu.Separator()
            .Item(L.T("全选", "Select all"), SelectAllFiltersCommand, new FilterTarget(group, null))
            .Item(L.T("反选", "Invert"), InvertFiltersCommand, new FilterTarget(group, null));
        var button = new SplitButton().Content(label).DropDownMenu(menu).Margin(0, 0, 8, 0);
        return button.OnClick(() => button.IsDropDownOpen = true);
    }

    /// <summary>
    /// 生成筛选菜单项文本，启用项前加 ✓，未启用项以等宽空白对齐。
    /// </summary>
    /// <param name="name">显示名称。</param>
    /// <param name="enabled">是否启用。</param>
    /// <returns>菜单项文本。</returns>
    private static string FilterItemText(string name, bool enabled) =>
        (enabled ? "✓  " : "     ") + name;

    /// <summary>
    /// 注册筛选菜单使用的切换、全选、反选命令；菜单项通过 <see cref="FilterTarget"/> 指明分组和键。
    /// </summary>
    private void RegisterFilterCommands()
    {
        Commands.Register<FilterTarget>(
            ToggleFilterCommand,
            target =>
            {
                string key = target.Key!;
                if (!target.Group.Enabled.Remove(key))
                    target.Group.Enabled.Add(key);
                ApplyFilterChange(target.Group);
            },
            _ => true
        );
        Commands.Register<FilterTarget>(
            SelectAllFiltersCommand,
            target =>
            {
                target.Group.Enabled.UnionWith(target.Group.Items.Select(item => item.Key));
                ApplyFilterChange(target.Group);
            },
            _ => true
        );
        Commands.Register<FilterTarget>(
            InvertFiltersCommand,
            target =>
            {
                foreach ((_, string key, _) in target.Group.Items)
                    if (!target.Group.Enabled.Remove(key))
                        target.Group.Enabled.Add(key);
                ApplyFilterChange(target.Group);
            },
            _ => true
        );
    }

    /// <summary>
    /// 刷新一组菜单项的勾选标记，并按新的筛选条件重新加载消息列表。
    /// </summary>
    /// <param name="group">发生变化的筛选分组。</param>
    private void ApplyFilterChange(FilterGroup group)
    {
        foreach ((MenuItem item, string key, string name) in group.Items)
            item.Text = FilterItemText(name, group.Enabled.Contains(key));
        LoadMessages(scrollToLatest: true);
    }

    /// <summary>
    /// 布局完成后确认消息定位，再按贴底状态更新回到最新消息按钮。
    /// </summary>
    private void WatchScroll()
    {
        if (_pendingMessageLocation is string key)
        {
            _pendingMessageLocation = null;
            for (int i = 0; i < _messageItems.Count; i++)
            {
                if (MessageKey(_messageItems[i]) != key)
                    continue;
                if (ScrollToMessage(i))
                    return;
                break;
            }
        }
        _showJumpToLatest.Value = !IsScrolledToBottom();
    }

    /// <summary>
    /// 请求定位指定消息，并在下一次布局后验证它是否进入视口。
    /// </summary>
    /// <param name="key">目标消息的稳定键。</param>
    /// <param name="index">当前列表中的目标索引。</param>
    private void RequestMessageLocation(string key, int index)
    {
        _pendingMessageLocation = ScrollToMessage(index) ? key : null;
    }

    /// <summary>
    /// 将尚未进入视口的消息滚动到可见区域。先离开底部，以免估算目标行高时再次贴底。
    /// </summary>
    /// <param name="index">目标索引。</param>
    /// <returns>是否发出了滚动请求。</returns>
    private bool ScrollToMessage(int index)
    {
        Rect viewport = _messages.Bounds;
        if (_realizedMessages.Any(row => row.Index == index && IntersectsViewport(row, viewport)))
            return false;
        _messages.SetScrollOffsets(0, 0);
        _messages.ScrollIntoView(index);
        return true;
    }

    /// <summary>
    /// 判断消息列表是否已滚动到底部：列表为空，或最后一条消息的底边已进入视口。
    /// </summary>
    /// <returns>是否无需显示“回到最新消息”按钮。</returns>
    private bool IsScrolledToBottom()
    {
        return _messageItems.Count == 0
            || _realizedMessages.Any(row =>
                row.Index == _messageItems.Count - 1
                && row.Bounds.Height > 0
                && row.Bounds.Bottom <= _messages.Bounds.Bottom + 1
            );
    }

    /// <summary>
    /// 滚动到最新消息并隐藏回到底部按钮。
    /// </summary>
    private void JumpToLatest()
    {
        _pendingMessageLocation = null;
        int last = _messageItems.Count - 1;
        if (last >= 0)
        {
            // 超过一屏的消息不能靠 ScrollIntoView 把整行放入视口，直接滚到它的底边。
            double height = _messages.Bounds.Height;
            if (
                height > 0
                && _realizedMessages.Any(row => row.Index == last && row.Bounds.Height > height)
            )
                _messages.SetScrollOffsets(0, double.MaxValue);
            else
                _messages.ScrollIntoView(last);
        }
        _showJumpToLatest.Value = false;
    }

    /// <summary>
    /// 使用键盘翻阅消息，不选择消息行，也不拦截正文链接的按键。
    /// </summary>
    /// <param name="e">按键事件。</param>
    private void ScrollMessagesWithKeyboard(KeyEventArgs e)
    {
        if (e.Handled || e.Modifiers != ModifierKeys.None)
            return;
        double offset = _messages.VerticalOffset;
        double step = Theme.Metrics.ScrollWheelStep;
        double page = _messages.Bounds.Height;
        switch (e.Key)
        {
            case Key.End:
                JumpToLatest();
                break;
            case Key.Home:
                _messages.SetScrollOffsets(0, 0);
                break;
            case Key.Up:
            case Key.Down:
                _messages.SetScrollOffsets(0, offset + (e.Key == Key.Up ? -step : step));
                break;
            case Key.PageUp:
            case Key.PageDown:
                _messages.SetScrollOffsets(0, offset + (e.Key == Key.PageUp ? -page : page));
                break;
            default:
                return;
        }
        _pendingMessageLocation = null;
        e.Handled = true;
    }

    /// <summary>
    /// 以当前导航、频道与标签条件刷新虚拟列表，不生成每条消息的视图对象；按时间正序排列，最新消息在底部。
    /// </summary>
    /// <param name="scrollToLatest">切换导航或筛选条件时显式定位；普通刷新由底部锚定保持视口。</param>
    /// <param name="messageId">显式定位时优先显示的通知目标。</param>
    private void LoadMessages(bool scrollToLatest = false, string? messageId = null)
    {
        IReadOnlyList<CachedMessage> cached = _state.Store.GetMessages(
            _selected.SubscriptionId,
            _selected.ChannelId
        );
        // 频道未缩小筛选范围时保留历史消息，即使它的标签已不再分配给该频道。
        bool filterTags = _selected.ChannelId is null || _enabledTags.Count != _knownTags.Count;
        CachedMessage[] visible = cached
            .Where(item =>
                (
                    _selected.ChannelId is not null
                    || _enabledChannels.Contains($"{item.StationId}/{item.Message.ChannelId}")
                )
                && (
                    !filterTags
                    || (
                        item.Message.Tags.Count == 0
                            ? _enabledTags.Contains(MessageLimits.UncategorizedTagId)
                            : item.Message.Tags.Any(_enabledTags.Contains)
                    )
                )
            )
            .Reverse()
            .ToArray();
        if (!TryApplyIncremental(visible))
        {
            bool keepAtBottom = !scrollToLatest && IsScrolledToBottom();
            string? anchor = scrollToLatest || keepAtBottom ? null : FirstVisibleMessageKey();
            _messageItems = new ObservableCollection<CachedMessage>(visible);
            _messages.ItemsSource = new ItemsView<CachedMessage>(
                _messageItems,
                keySelector: MessageKey
            );
            if (anchor is not null)
            {
                int index = Array.FindIndex(visible, item => MessageKey(item) == anchor);
                if (index >= 0)
                    RequestMessageLocation(anchor, index);
                else
                    JumpToLatest();
            }
            else if (keepAtBottom)
                JumpToLatest();
        }
        if (scrollToLatest)
            LocateMessage(messageId);
        UpdateStatus();
    }

    /// <summary>
    /// 消息键顺序不变时原位替换修订并追加新消息，保留虚拟列表行高与用户滚动位置。
    /// 删除类变化不走增量：MewUI 0.22.1 移除已实现的行后布局会越界，因此整体重新绑定。
    /// </summary>
    /// <param name="visible">新的可见消息（时间正序）。</param>
    /// <returns>是否已增量应用；返回 false 时需整体重新绑定。</returns>
    private bool TryApplyIncremental(CachedMessage[] visible)
    {
        int count = _messageItems.Count;
        if (count == 0)
            return visible.Length == 0;
        if (visible.Length < count)
            return false;
        for (int i = 0; i < count; i++)
            if (MessageKey(_messageItems[i]) != MessageKey(visible[i]))
                return false;
        for (int i = 0; i < count; i++)
            if (_messageItems[i].Message.Revision != visible[i].Message.Revision)
                _messageItems[i] = visible[i];
        for (int i = count; i < visible.Length; i++)
            _messageItems.Add(visible[i]);
        return true;
    }

    /// <summary>
    /// 查找当前视口顶部第一条可见消息的稳定键。
    /// </summary>
    /// <returns>消息键；没有已布局的可见行时为空。</returns>
    private string? FirstVisibleMessageKey()
    {
        Rect viewport = _messages.Bounds;
        ItemContainer? first = null;
        foreach (ItemContainer row in _realizedMessages)
        {
            if (IntersectsViewport(row, viewport) && (first is null || row.Index < first.Index))
                first = row;
        }
        return first?.Item is CachedMessage item ? MessageKey(item) : null;
    }

    /// <summary>
    /// 判断已布局的消息行是否与当前视口相交。
    /// </summary>
    /// <param name="row">已实现的消息行。</param>
    /// <param name="viewport">消息列表视口。</param>
    /// <returns>行是否至少有一部分可见。</returns>
    private static bool IntersectsViewport(ItemContainer row, Rect viewport) =>
        row.Bounds.Height > 0 && row.Bounds.Bottom > viewport.Y && row.Bounds.Y < viewport.Bottom;

    /// <summary>
    /// 生成消息在虚拟列表中的稳定键。
    /// </summary>
    /// <param name="item">本地缓存消息。</param>
    /// <returns>站点与消息标识组合键。</returns>
    private static string MessageKey(CachedMessage item) => $"{item.StationId}/{item.Message.Id}";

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
        int count = _messageItems.Count;
        _status.Value =
            count == 0
                ? $"{L.T("暂无消息", "No messages")}   {connection}"
                : $"{L.T($"{count} 条消息", $"{count} messages")}   {connection}";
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
        var detail = new TextBlock().TextWrapping(TextWrapping.Wrap);
        var confirm = new Button().Content(L.T("添加", "Add")).IsEnabled(false);
        var title = L.T("添加订阅", "Add subscription");
        var dialog = new Window().Fixed(560, 520 + WindowChrome.DialogTitleBarHeight);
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
            WindowChrome.Dialog(
                dialog,
                title,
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
                        new TextBlock()
                            .Text(
                                L.T(
                                    "添加后，可在各频道单独开启系统通知。",
                                    "After adding the subscription, enable system notifications in each channel."
                                )
                            )
                            .TextWrapping(TextWrapping.Wrap)
                            .BindIsVisible(previewed)
                            .ThemedFontSize(ThemeFontSize.Small),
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
/// <param name="StationId">订阅条目所属消息站，用于显示站点 logo；其他条目为空。</param>
internal sealed record NavigationEntry(
    string Key,
    string Label,
    string? SubscriptionId,
    string? ChannelId,
    string? StationId = null
);

/// <summary>
/// 一组筛选（频道或标签）的启用集合与对应菜单项。
/// </summary>
/// <param name="Enabled">该组启用键集合，与窗口状态共享。</param>
internal sealed record FilterGroup(HashSet<string> Enabled)
{
    /// <summary>
    /// 获取菜单项及其键和显示名称，用于刷新勾选标记和批量操作。
    /// </summary>
    public List<(MenuItem Item, string Key, string Name)> Items { get; } = [];
}

/// <summary>
/// 筛选菜单命令的参数。
/// </summary>
/// <param name="Group">所属分组。</param>
/// <param name="Key">切换的键；全选与反选时为空。</param>
internal sealed record FilterTarget(FilterGroup Group, string? Key);
