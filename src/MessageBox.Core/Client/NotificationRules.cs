using System.Text;
using MessageBox.Core.Protocol;
using MessageBox.Core.Validation;
using RobinCode.MessageBox.Client;
using RobinCode.MessageBox.Client.Cards;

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

    /// <summary>
    /// 生成通知正文的单行摘要：卡片取首个标题或文本，Markdown 去掉常见标记；不可解析时返回占位文本。
    /// </summary>
    /// <param name="message">收到的消息。</param>
    /// <param name="fallback">无法提取文本时显示的占位文本。</param>
    /// <param name="maxLength">摘要最大字符数，超出部分以省略号结尾。</param>
    /// <returns>可直接显示的纯文本摘要。</returns>
    public static string Summarize(MessageEnvelope message, string fallback, int maxLength = 120)
    {
        string text = message.ContentType switch
        {
            MessageContentTypes.Card => CardSummary(message.Content),
            _ => message.Content,
        };
        var builder = new StringBuilder(Math.Min(text.Length, maxLength + 1));
        bool space = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                space = builder.Length != 0;
                continue;
            }
            if (c is '#' or '*' or '_' or '`' or '>' or '~')
                continue;
            if (space)
                builder.Append(' ');
            space = false;
            builder.Append(c);
            if (builder.Length > maxLength)
                break;
        }
        if (builder.Length == 0)
            return fallback;
        return builder.Length > maxLength
            ? $"{builder.ToString(0, maxLength - 1)}…"
            : builder.ToString();
    }

    /// <summary>
    /// 提取卡片中首个可读文本，格式错误时返回空字符串。
    /// </summary>
    /// <param name="json">卡片 JSON。</param>
    /// <returns>首个标题或文本。</returns>
    private static string CardSummary(string json)
    {
        if (!CardParser.TryParse(json, out CardMessage? card, out _) || card is null)
            return "";
        foreach (CardModule module in card.Cards.SelectMany(item => item.Modules))
        {
            switch (module)
            {
                case HeaderModule header when header.Text.Length != 0:
                    return header.Text;
                case SectionModule { Text: PlainText plain } when plain.Content.Length != 0:
                    return plain.Content;
                case SectionModule { Text: MarkdownText markdown }
                    when markdown.Content.Length != 0:
                    return markdown.Content;
            }
        }
        return "";
    }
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
