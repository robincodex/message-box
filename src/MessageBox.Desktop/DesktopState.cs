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
    /// 获取已经启动的订阅任务，避免重复连接。
    /// </summary>
    private readonly Dictionary<string, Task> _workers = [];

    /// <summary>
    /// 获取 UI 线程的同步上下文。
    /// </summary>
    private SynchronizationContext? _ui;

    /// <summary>
    /// 获取本地消息和订阅存储。
    /// </summary>
    public ClientStore Store { get; }

    /// <summary>
    /// 获取各订阅当前的中文连接状态。
    /// </summary>
    public Dictionary<string, string> ConnectionStates { get; } = [];

    /// <summary>
    /// 在目录、消息或连接状态改变后通知窗口刷新。
    /// </summary>
    public event Action<bool, bool>? Changed;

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
        Store.DeleteExpired();
    }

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
                _workers.Add(subscription.Id, Task.Run(() => SynchronizeAsync(subscription.Id)));
            }
        }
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
    /// <returns>订阅失效、数据损坏或应用关闭后完成的任务。</returns>
    private async Task SynchronizeAsync(string id)
    {
        CancellationToken cancellation = _stop.Token;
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
                    Update(id, "连接中", false);
                    SubscriptionInfo info = await client.GetInfoAsync(cancellation);
                    Store.UpdateInfo(id, info);
                    Update(id, "同步中", true);
                    long cursor = subscription.Cursor;
                    bool initial = !subscription.IsInitialized;
                    MessageSyncBatch batch;
                    do
                    {
                        batch = await client.GetBatchAsync(initial ? null : cursor, cancellation);
                        if (batch.HasMore && batch.NextCursor <= cursor)
                        {
                            throw new InvalidDataException("消息站未推进补发游标。");
                        }
                        Store.ApplyBatch(id, batch);
                        cursor = Math.Max(cursor, batch.NextCursor);
                        initial = false;
                        Update(id, "同步中", false, batch.Messages.Count != 0);
                    } while (batch.HasMore);
                    Update(id, "已连接", false);
                    await foreach (
                        MessageSyncBatch pushed in client.StreamAsync(cursor, cancellation)
                    )
                    {
                        Store.ApplyBatch(id, pushed);
                        bool directoryChanged = pushed.Messages.Any(message =>
                            !info.Channels.Any(channel => channel.Id == message.ChannelId)
                            || message.Tags.Any(tag => !info.Tags.Any(item => item.Id == tag))
                        );
                        if (directoryChanged)
                        {
                            info = await client.GetInfoAsync(cancellation);
                            Store.UpdateInfo(id, info);
                        }
                        Update(id, "已连接", directoryChanged, pushed.Messages.Count != 0);
                    }
                }
                catch (HttpRequestException exception)
                    when (exception.StatusCode
                            is HttpStatusCode.Unauthorized
                                or HttpStatusCode.Forbidden
                    )
                {
                    Store.MarkRevoked(id);
                    Update(id, "已失效", true);
                    return;
                }
                catch (Exception exception)
                    when (exception is HttpRequestException or WebSocketException
                        || exception is OperationCanceledException
                            && !cancellation.IsCancellationRequested
                    )
                {
                    Update(id, "连接中断，5 秒后重试", false);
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
            Update(id, $"同步已停止：{exception.Message}", false);
        }
    }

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
                if (_stop.IsCancellationRequested)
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
        await Task.WhenAll(_workers.Values).ConfigureAwait(false);
        _stop.Dispose();
    }
}
