using MessageBox.Core.Protocol;
using MessageBox.Core.Validation;

namespace MessageBox.Core.Client;

/// <summary>
/// 判断消息是否命中订阅的通知标签；无标签消息归入“未分类”。
/// </summary>
public static class NotificationRules
{
    /// <summary>
    /// 判断消息是否应按订阅的通知设置提醒。
    /// </summary>
    /// <param name="message">收到的消息。</param>
    /// <param name="tags">订阅选择的通知标签，可包含未分类伪标签。</param>
    /// <returns>命中任一通知标签时为 true。</returns>
    public static bool Matches(MessageEnvelope message, IReadOnlySet<string> tags) =>
        message.Tags.Count == 0
            ? tags.Contains(MessageLimits.UncategorizedTagId)
            : message.Tags.Any(tags.Contains);
}

/// <summary>
/// 记录最近已通知的消息，保证同一条消息被多个订阅收到时只提醒一次。
/// </summary>
/// <param name="capacity">最多记住的消息数，超出后淘汰最早的记录。</param>
public sealed class NotificationTracker(int capacity = 2048)
{
    /// <summary>
    /// 获取按记录顺序排列的消息键，用于淘汰最早记录。
    /// </summary>
    private readonly Queue<string> _order = new();

    /// <summary>
    /// 获取已通知的消息键集合。
    /// </summary>
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    /// <summary>
    /// 获取保护集合的锁，多个订阅任务可能并发调用。
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// 尝试登记一条消息，首次登记返回 true，重复登记返回 false。
    /// </summary>
    /// <param name="stationId">消息站标识。</param>
    /// <param name="messageId">站内消息标识。</param>
    /// <returns>此前未通知过时为 true。</returns>
    public bool TryMark(string stationId, string messageId)
    {
        string key = $"{stationId}\n{messageId}";
        lock (_gate)
        {
            if (!_seen.Add(key))
                return false;
            _order.Enqueue(key);
            if (_order.Count > capacity)
                _seen.Remove(_order.Dequeue());
            return true;
        }
    }
}
