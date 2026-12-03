using System.Text;
using RobinCode.MessageBox.Client.Cards;

namespace RobinCode.MessageBox.Client;

/// <summary>
/// 按消息站协议校验消息内容、标识和标签。
/// </summary>
public static class MessageValidator
{
    /// <summary>
    /// 校验标识、内容格式、正文大小及重复标签。
    /// </summary>
    /// <param name="request">待校验的消息请求。</param>
    /// <returns>标签按序号排序后的规范化请求。</returns>
    /// <exception cref="MessageValidationException">请求违反协议约束时抛出。</exception>
    public static PublishMessageRequest Validate(PublishMessageRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateIdentifier(request.ChannelId, "channelId");
        string[] tags = ValidateContent(request.ContentType, request.Content, request.Tags);
        return new PublishMessageRequest
        {
            ChannelId = request.ChannelId,
            ContentType = request.ContentType,
            Content = request.Content,
            Tags = tags,
        };
    }

    /// <summary>
    /// 校验消息更新的内容和可选预期修订号。
    /// </summary>
    /// <param name="request">待校验的更新。</param>
    /// <returns>标签规范化后的更新请求。</returns>
    /// <exception cref="MessageValidationException">更新内容或预期修订号不合法时抛出。</exception>
    public static UpdateMessageRequest Validate(UpdateMessageRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ExpectedRevision is <= 0)
        {
            throw new MessageValidationException("invalid_revision", "预期修订号必须大于零。");
        }

        string[] tags = ValidateContent(request.ContentType, request.Content, request.Tags);
        return new UpdateMessageRequest
        {
            ContentType = request.ContentType,
            Content = request.Content,
            Tags = tags,
            ExpectedRevision = request.ExpectedRevision,
        };
    }

    /// <summary>
    /// 校验内容格式、正文大小、卡片结构与标签，不涉及频道。
    /// </summary>
    /// <param name="contentType">内容格式标识。</param>
    /// <param name="content">消息正文。</param>
    /// <param name="tags">标签标识列表。</param>
    /// <returns>按序号排序的标签。</returns>
    /// <exception cref="MessageValidationException">内容违反协议约束时抛出。</exception>
    public static string[] ValidateContent(
        string contentType,
        string content,
        IEnumerable<string> tags
    )
    {
        if (contentType is not (MessageContentTypes.Markdown or MessageContentTypes.Card))
        {
            throw new MessageValidationException(
                "unsupported_content_type",
                "目前仅支持 markdown 和 card 格式消息。"
            );
        }

        if (content is null)
        {
            throw new MessageValidationException("invalid_content", "消息正文不能为空。");
        }

        int contentBytes = Encoding.UTF8.GetByteCount(content);
        if (contentBytes > MessageLimits.MaximumContentBytes)
        {
            throw new MessageValidationException(
                "message_too_large",
                "Message content exceeds the 128 KiB limit."
            );
        }

        if (contentType == MessageContentTypes.Card)
        {
            try
            {
                CardParser.Parse(content);
            }
            catch (CardFormatException exception)
            {
                throw new MessageValidationException("invalid_card", exception.Message);
            }
        }

        if (tags is null)
        {
            throw new MessageValidationException("invalid_tags", "标签列表不能为空。");
        }

        var distinctTags = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? tagId in tags)
        {
            if (tagId is null)
            {
                throw new MessageValidationException("invalid_tag_id", "标签标识不能为 null。");
            }

            ValidateIdentifier(tagId, "tagId");
            if (!distinctTags.Add(tagId))
            {
                throw new MessageValidationException("duplicate_tag", $"标签“{tagId}”重复。");
            }
        }

        return distinctTags.Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// 按协议规定的小写字符集合校验频道或标签标识。
    /// </summary>
    /// <param name="value">待校验的标识。</param>
    /// <param name="field">错误信息中使用的协议字段名。</param>
    /// <exception cref="MessageValidationException">标识为空或包含不支持的字符时抛出。</exception>
    public static void ValidateIdentifier(string value, string field)
    {
        if (string.IsNullOrEmpty(value))
        {
            throw new MessageValidationException("invalid_identifier", $"{field}不能为空。");
        }

        foreach (char character in value)
        {
            if (
                character
                is not (>= 'a' and <= 'z')
                    and not (>= '0' and <= '9')
                    and not '_'
                    and not '-'
            )
            {
                throw new MessageValidationException(
                    "invalid_identifier",
                    $"{field}必须匹配 [a-z0-9_-]+。"
                );
            }
        }
    }
}

/// <summary>
/// 定义消息站与客户端共用的协议限制。
/// </summary>
public static class MessageLimits
{
    /// <summary>
    /// 获取消息正文允许的最大 UTF-8 字节数。
    /// </summary>
    public const int MaximumContentBytes = 128 * 1024;

    /// <summary>
    /// 获取单批同步消息的最大数量。
    /// </summary>
    public const int MaximumBatchSize = 100;

    /// <summary>
    /// 获取幂等键允许的最大字符数。
    /// </summary>
    public const int MaximumIdempotencyKeyLength = 128;

    /// <summary>
    /// 获取表示无标签消息的保留标识。
    /// </summary>
    public const string UncategorizedTagId = "uncategorized";

    /// <summary>
    /// 获取发送幂等键的有效期。
    /// </summary>
    public static readonly TimeSpan IdempotencyKeyLifetime = TimeSpan.FromMinutes(5);
}
