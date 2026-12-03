using RobinCode.MessageBox.Client.Cards;

namespace RobinCode.MessageBox.Client;

/// <summary>
/// 表示已通过协议校验的消息内容：内容格式、正文和标签，不包含目标频道。
/// </summary>
public sealed class MessageContent
{
    /// <summary>
    /// 使用已校验的值初始化消息内容。
    /// </summary>
    /// <param name="contentType">内容格式标识。</param>
    /// <param name="content">消息正文。</param>
    /// <param name="tags">已排序且无重复的标签。</param>
    private MessageContent(string contentType, string content, IReadOnlyList<string> tags)
    {
        ContentType = contentType;
        Content = content;
        Tags = tags;
    }

    /// <summary>
    /// 获取内容格式标识，见 <see cref="MessageContentTypes"/>。
    /// </summary>
    public string ContentType { get; }

    /// <summary>
    /// 获取消息正文。
    /// </summary>
    public string Content { get; }

    /// <summary>
    /// 获取按序号排序的标签标识。
    /// </summary>
    public IReadOnlyList<string> Tags { get; }

    /// <summary>
    /// 创建 Markdown 消息内容。
    /// </summary>
    /// <param name="markdown">Markdown 正文。</param>
    /// <param name="tags">标签标识；为空时表示未分类消息。</param>
    /// <returns>已校验的消息内容。</returns>
    /// <exception cref="MessageValidationException">正文超过大小限制或标签不合法时抛出。</exception>
    public static MessageContent Markdown(string markdown, params string[] tags) =>
        Create(MessageContentTypes.Markdown, markdown, tags);

    /// <summary>
    /// 使用卡片 JSON 数组创建卡片消息内容。
    /// </summary>
    /// <param name="json">卡片 JSON 数组。</param>
    /// <param name="tags">标签标识；为空时表示未分类消息。</param>
    /// <returns>已校验的消息内容。</returns>
    /// <exception cref="MessageValidationException">卡片格式、大小或标签不合法时抛出。</exception>
    public static MessageContent Card(string json, params string[] tags) =>
        Create(MessageContentTypes.Card, json, tags);

    /// <summary>
    /// 把卡片模型序列化为紧凑 JSON 并创建卡片消息内容。
    /// </summary>
    /// <param name="message">卡片消息模型。</param>
    /// <param name="tags">标签标识；为空时表示未分类消息。</param>
    /// <returns>已校验的消息内容。</returns>
    /// <exception cref="MessageValidationException">卡片违反协议约束或标签不合法时抛出。</exception>
    public static MessageContent Card(CardMessage message, params string[] tags) =>
        Create(MessageContentTypes.Card, CardSerializer.Serialize(message), tags);

    /// <summary>
    /// 校验并创建任意格式的消息内容。
    /// </summary>
    /// <param name="contentType">内容格式标识。</param>
    /// <param name="content">消息正文。</param>
    /// <param name="tags">标签标识。</param>
    /// <returns>已校验的消息内容。</returns>
    /// <exception cref="MessageValidationException">内容违反协议约束时抛出。</exception>
    public static MessageContent Create(
        string contentType,
        string content,
        IEnumerable<string> tags
    ) => new(contentType, content, MessageValidator.ValidateContent(contentType, content, tags));
}
