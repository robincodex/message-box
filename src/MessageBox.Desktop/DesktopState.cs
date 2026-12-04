using System.Net;
using System.Net.WebSockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MessageBox.Core.Client;
using MessageBox.Core.Protocol;
using MessageBox.Core.Storage;
using Microsoft.Data.Sqlite;
using RobinCode.MessageBox.Client;

namespace MessageBox.Desktop;

/// <summary>
/// 管理桌面缓存和每份订阅的独立同步任务，所有界面回调回到 UI 上下文。
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class DesktopState : IAsyncDisposable
{
    /// <summary>
    /// 获取应用关闭时取消所有网络操作的信号源。
    /// </summary>
    private readonly CancellationTokenSource _stop = new();

    /// <summary>
    /// 获取已经启动的订阅任务及其取消源，避免重复连接，删除订阅时单独停止。
    /// </summary>
    private readonly Dictionary<
        string,
        (Task Task, CancellationTokenSource Cancellation)
    > _workers = [];

    /// <summary>
    /// 获取已通知消息的记录，保证同一条消息被多个订阅收到时只提醒一次。
    /// </summary>
    private readonly NotificationTracker _notified = new();

    /// <summary>
    /// 获取 UI 线程的同步上下文。
    /// </summary>
    private SynchronizationContext? _ui;

    /// <summary>
    /// 获取本地消息和订阅存储。
    /// </summary>
    public ClientStore Store { get; }

    /// <summary>
    /// 获取当前生效的客户端偏好。
    /// </summary>
    public ClientSettings Settings { get; private set; }

    /// <summary>
    /// 获取各订阅当前的连接状态文本。
    /// </summary>
    public Dictionary<string, string> ConnectionStates { get; } = [];

    /// <summary>
    /// 在目录、消息或连接状态改变后通知窗口刷新。
    /// </summary>
    public event Action<bool, bool>? Changed;

    /// <summary>
    /// 在需要显示系统通知时于 UI 线程触发。
    /// </summary>
    public event Action<DesktopNotification>? Notified;

    /// <summary>
    /// 为当前用户打开独立缓存，不将本地数据放入安装或代码目录。
    /// </summary>
    public DesktopState()
    {
        string directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MessageBox"
        );
        Store = new ClientStore(Path.Combine(directory, "client.db"));
        Settings = Store.GetSettings();
        Store.DeleteExpired(Settings.RetentionDays);
        Store.DeleteExpiredImages();
    }

    /// <summary>
    /// 保存偏好并立即应用开机启动与本地保留期限；语言和字体由调用方提示重启生效。
    /// </summary>
    /// <param name="settings">新的偏好。</param>
    public void SaveSettings(ClientSettings settings)
    {
        settings = settings with
        {
            TrayHintShown = settings.TrayHintShown || Settings.TrayHintShown,
        };
        Store.SaveSettings(settings);
        StartupRegistration.Apply(settings.LaunchAtStartup);
        bool retentionChanged = settings.RetentionDays != Settings.RetentionDays;
        Settings = settings;
        if (retentionChanged && Store.DeleteExpired(settings.RetentionDays) != 0)
            Changed?.Invoke(false, true);
    }

    /// <summary>
    /// 记录已经提示过“仍在托盘中运行”，之后包括重启在内都不再提示。
    /// </summary>
    public void MarkTrayHintShown()
    {
        Settings = Settings with { TrayHintShown = true };
        Store.SaveSettings(Settings);
    }

    /// <summary>
    /// 修改频道的系统通知设置，后续到达的消息立即按新设置判断。
    /// </summary>
    /// <param name="id">本地订阅标识。</param>
    /// <param name="channelId">目标频道标识。</param>
    /// <param name="enabled">是否开启系统通知。</param>
    /// <param name="tags">通知标签。</param>
    public void UpdateNotification(
        string id,
        string channelId,
        bool enabled,
        IEnumerable<string> tags
    ) => Store.UpdateChannelNotification(id, channelId, enabled, tags);

    /// <summary>
    /// 在窗口加载后捕获上下文，并恢复所有尚未失效的订阅。
    /// </summary>
    public void Start()
    {
        _ui ??= SynchronizationContext.Current
            ?? throw new InvalidOperationException("没有可用的 UI 同步上下文。");
        foreach (
            LocalSubscription subscription in Store
                .GetSubscriptions()
                .Where(item => !item.IsRevoked)
        )
        {
            if (!_workers.ContainsKey(subscription.Id))
            {
                var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                string id = subscription.Id;
                _workers.Add(
                    id,
                    (Task.Run(() => SynchronizeAsync(id, cancellation.Token)), cancellation)
                );
            }
        }
    }

    /// <summary>
    /// 停止订阅的同步任务后删除订阅及仅属于它的本地消息。
    /// </summary>
    /// <param name="id">本地订阅标识。</param>
    /// <returns>删除完成时结束的任务。</returns>
    public async Task RemoveAsync(string id)
    {
        if (_workers.Remove(id, out var worker))
        {
            await worker.Cancellation.CancelAsync();
            // 只等待结束，不关心任务结果；WhenAny 不会抛出任务异常，并在 UI 上下文继续。
            await Task.WhenAny(worker.Task);
            worker.Cancellation.Dispose();
        }
        Store.DeleteSubscription(id);
        ConnectionStates.Remove(id);
        Changed?.Invoke(true, true);
    }

    /// <summary>
    /// 将令牌绑定到当前 Windows 用户后保存订阅，并立即开始同步。
    /// </summary>
    /// <param name="link">已认证的消息站连接。</param>
    /// <param name="info">服务端返回的预览。</param>
    /// <param name="name">用户确认的订阅名称。</param>
    public void Add(SubscriptionLink link, SubscriptionInfo info, string name)
    {
        byte[] tokenBytes = Encoding.UTF8.GetBytes(link.Token);
        byte[] protectedToken;
        try
        {
            protectedToken = ProtectedData.Protect(
                tokenBytes,
                null,
                DataProtectionScope.CurrentUser
            );
        }
        finally
        {
            CryptographicOperations.ZeroMemory(tokenBytes);
        }
        Store.AddSubscription(link, info, name, Convert.ToBase64String(protectedToken));
        Start();
        Changed?.Invoke(true, true);
    }

    /// <summary>
    /// 从已提交进度恢复连接；暂时性网络错误重试，认证失败停止同步并保留缓存。
    /// </summary>
    /// <param name="id">本地订阅标识。</param>
    /// <param name="cancellation">应用关闭或订阅被删除时触发的取消信号。</param>
    /// <returns>订阅失效、数据损坏、订阅被删除或应用关闭后完成的任务。</returns>
    private async Task SynchronizeAsync(string id, CancellationToken cancellation)
    {
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                try
                {
                    LocalSubscription subscription = Store
                        .GetSubscriptions()
                        .Single(item => item.Id == id);
                    byte[] tokenBytes = ProtectedData.Unprotect(
                        Convert.FromBase64String(subscription.ProtectedToken),
                        null,
                        DataProtectionScope.CurrentUser
                    );
                    string token;
                    try
                    {
                        token = Encoding.UTF8.GetString(tokenBytes);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(tokenBytes);
                    }
                    using var client = new StationClient(
                        new SubscriptionLink(new Uri(subscription.BaseAddress), token)
                    );
                    Update(id, L.T("连接中", "Connecting"), false);
                    SubscriptionInfo info = await client.GetInfoAsync(cancellation);
                    Store.UpdateInfo(id, info);
                    await RefreshLogoAsync(client, info, cancellation);
                    Update(id, L.T("同步中", "Syncing"), true);
                    long cursor = subscription.Cursor;
                    bool initial = !subscription.IsInitialized;
                    int missed = 0;
                    MessageSyncBatch batch;
                    do
                    {
                        batch = await client.GetBatchAsync(initial ? null : cursor, cancellation);
                        if (batch.HasMore && batch.NextCursor <= cursor)
                        {
                            throw new InvalidDataException("消息站未推进补发游标。");
                        }
                        Store.ApplyBatch(id, batch);
                        // 首次同步的历史消息不通知；补发消息只计数，结束后合并为一条汇总。
                        if (!initial)
                            missed += TakeNotifiable(subscription, batch.Messages).Count;
                        cursor = Math.Max(cursor, batch.NextCursor);
                        initial = false;
                        Update(id, L.T("同步中", "Syncing"), false, batch.Messages.Count != 0);
                    } while (batch.HasMore);
                    if (missed != 0)
                    {
                        Notify(
                            new DesktopNotification(
                                subscription.Name,
                                L.T(
                                    $"离线期间收到 {missed} 条新消息",
                                    $"{missed} new messages while offline"
                                ),
                                id,
                                null,
                                null
                            )
                        );
                    }
                    Update(id, L.T("已连接", "Connected"), false);
                    await foreach (
                        MessageSyncBatch pushed in client.StreamAsync(cursor, cancellation)
                    )
                    {
                        Store.ApplyBatch(id, pushed);
                        bool directoryChanged = pushed.Messages.Any(message =>
                        {
                            SubscriptionChannel? channel = info.Channels.FirstOrDefault(item =>
                                item.Id == message.ChannelId
                            );
                            return channel is null
                                || message.Tags.Any(tag =>
                                    !info.Tags.Any(item => item.Id == tag)
                                    || (message.Revision == 1 && !channel.Tags.Contains(tag))
                                );
                        });
                        if (directoryChanged)
                        {
                            info = await client.GetInfoAsync(cancellation);
                            Store.UpdateInfo(id, info);
                            await RefreshLogoAsync(client, info, cancellation);
                        }
                        foreach (
                            MessageEnvelope message in TakeNotifiable(subscription, pushed.Messages)
                        )
                        {
                            string channel = info.Channels.FirstOrDefault(item =>
                                item.Id == message.ChannelId
                            )?.Name
                                ?? message.ChannelId;
                            Notify(
                                new DesktopNotification(
                                    $"{subscription.Name} · # {channel}",
                                    NotificationRules.Summarize(
                                        message,
                                        L.T("[新消息]", "[New message]")
                                    ),
                                    id,
                                    message.ChannelId,
                                    message.Id
                                )
                            );
                        }
                        Update(
                            id,
                            L.T("已连接", "Connected"),
                            directoryChanged,
                            pushed.Messages.Count != 0
                        );
                    }
                }
                catch (HttpRequestException exception)
                    when (exception.StatusCode
                            is HttpStatusCode.Unauthorized
                                or HttpStatusCode.Forbidden
                    )
                {
                    Store.MarkRevoked(id);
                    Update(id, L.T("已失效", "Revoked"), true);
                    return;
                }
                catch (Exception exception)
                    when (exception is HttpRequestException or WebSocketException
                        || exception is OperationCanceledException
                            && !cancellation.IsCancellationRequested
                    )
                {
                    Update(id, L.T("连接中断，5 秒后重试", "Disconnected, retrying in 5s"), false);
                    await Task.Delay(TimeSpan.FromSeconds(5), cancellation);
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception)
            when (exception
                    is InvalidDataException
                        or JsonException
                        or SqliteException
                        or CryptographicException
                        or FormatException
            )
        {
            Update(id, L.T("同步已停止：", "Sync stopped: ") + exception.Message, false);
        }
    }

    /// <summary>
    /// 消息站 logo 摘要与本地缓存不同时重新下载；logo 获取失败不影响消息同步，界面回退为首字母。
    /// </summary>
    /// <param name="client">已认证的消息站客户端。</param>
    /// <param name="info">最新订阅信息。</param>
    /// <param name="cancellation">应用关闭信号。</param>
    /// <returns>下载结束时完成的任务。</returns>
    private async Task RefreshLogoAsync(
        StationClient client,
        SubscriptionInfo info,
        CancellationToken cancellation
    )
    {
        if (
            string.IsNullOrEmpty(info.LogoSha1)
            || Store.GetStationLogo(info.StationId)?.Sha1 == info.LogoSha1
        )
            return;
        try
        {
            Store.SaveStationLogo(info.StationId, await client.GetLogoAsync(cancellation));
        }
        catch (Exception exception)
            when (exception
                    is HttpRequestException
                        or InvalidDataException
                        or MessageValidationException
            ) { }
    }

    /// <summary>
    /// 按该订阅各频道当前的通知设置筛选消息，并登记为已通知；同一条消息只会被登记一次。
    /// </summary>
    /// <param name="subscription">消息所属订阅。</param>
    /// <param name="messages">刚提交的消息。</param>
    /// <returns>需要提醒的消息。</returns>
    private List<MessageEnvelope> TakeNotifiable(
        LocalSubscription subscription,
        IReadOnlyList<MessageEnvelope> messages
    )
    {
        if (messages.Count == 0)
            return [];
        var channels = Store.GetChannelNotifications(subscription.Id);
        if (channels.Count == 0)
            return [];
        return messages
            .Where(message =>
                NotificationRules.Matches(message, channels)
                && _notified.TryMark(subscription.StationId, message.Id)
            )
            .ToList();
    }

    /// <summary>
    /// 将通知投递到 UI 线程。
    /// </summary>
    /// <param name="notification">待显示的通知。</param>
    private void Notify(DesktopNotification notification) =>
        _ui!.Post(
            _ =>
            {
                if (
                    !_stop.IsCancellationRequested
                    && _workers.ContainsKey(notification.SubscriptionId)
                )
                    Notified?.Invoke(notification);
            },
            null
        );

    /// <summary>
    /// 将后台状态和刷新事件投递到窗口所属的 UI 线程。
    /// </summary>
    /// <param name="id">状态所属订阅。</param>
    /// <param name="status">可直接显示的连接状态。</param>
    /// <param name="directoryChanged">是否同时刷新频道目录。</param>
    /// <param name="messagesChanged">是否已提交新的消息批次。</param>
    private void Update(
        string id,
        string status,
        bool directoryChanged,
        bool messagesChanged = false
    )
    {
        _ui!.Post(
            _ =>
            {
                // 订阅已删除时丢弃其同步任务残留的状态更新。
                if (_stop.IsCancellationRequested || !_workers.ContainsKey(id))
                    return;
                ConnectionStates[id] = status;
                Changed?.Invoke(directoryChanged, messagesChanged);
            },
            null
        );
    }

    /// <summary>
    /// 停止网络任务后再释放取消源，避免退出时遗留后台连接。
    /// </summary>
    /// <returns>全部订阅任务结束时完成的异步操作。</returns>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(_workers.Values.Select(worker => worker.Task)).ConfigureAwait(false);
        foreach (var worker in _workers.Values)
            worker.Cancellation.Dispose();
        _stop.Dispose();
    }
}

/// <summary>
/// 描述一条待显示的系统通知及点击后的定位目标。
/// </summary>
/// <param name="Title">通知标题。</param>
/// <param name="Text">通知正文。</param>
/// <param name="SubscriptionId">点击后打开的订阅。</param>
/// <param name="ChannelId">点击后打开的频道；为空表示整个订阅。</param>
/// <param name="MessageId">点击后定位的消息；为空表示不定位单条消息。</param>
internal sealed record DesktopNotification(
    string Title,
    string Text,
    string SubscriptionId,
    string? ChannelId,
    string? MessageId
);
