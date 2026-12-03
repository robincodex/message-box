using MessageBox.Core.Protocol;
using MessageBox.Core.Storage;
using RobinCode.MessageBox.Client;

namespace MessageBox.Server;

/// <summary>
/// 按消息站可配置保留期限定期清理过期消息。
/// </summary>
public sealed class MessageRetentionService : BackgroundService
{
    /// <summary>
    /// 获取消息持久化存储。
    /// </summary>
    private readonly MessageStore _messageStore;

    /// <summary>
    /// 获取消息站管理存储。
    /// </summary>
    private readonly StationStore _stationStore;

    /// <summary>
    /// 获取执行清理时使用的 UTC 时钟。
    /// </summary>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// 初始化保留清理后台服务。
    /// </summary>
    /// <param name="messageStore">消息持久化存储。</param>
    /// <param name="stationStore">消息站设置存储。</param>
    /// <param name="timeProvider">UTC 时钟。</param>
    public MessageRetentionService(
        MessageStore messageStore,
        StationStore stationStore,
        TimeProvider timeProvider
    )
    {
        _messageStore = messageStore;
        _stationStore = stationStore;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// 启动时执行一次清理，并在后续每小时读取最新设置执行清理。
    /// </summary>
    /// <param name="stoppingToken">宿主关闭取消令牌。</param>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), _timeProvider);
        do
        {
            StationSettings settings = _stationStore.GetSettings();
            DateTimeOffset cutoff = _timeProvider.GetUtcNow().AddDays(-settings.RetentionDays);
            _messageStore.DeleteMessagesCreatedBefore(cutoff);
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
