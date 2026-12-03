using System.Text;
using MessageBox.Core.Cards;
using MessageBox.Core.Protocol;

namespace MessageBox.Core.Validation;

/// <summary>
/// 校验消息内容格式及发送凭据权限。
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

        if (request.ContentType is not (MessageContentTypes.Markdown or MessageContentTypes.Card))
        {
            throw new MessageValidationException(
                "unsupported_content_type",
                "目前仅支持 markdown 和 card 格式消息。"
            );
        }

        if (request.Content is null)
        {
            throw new MessageValidationException("invalid_content", "消息正文不能为空。");
        }

        int contentBytes = Encoding.UTF8.GetByteCount(request.Content);
        if (contentBytes > MessageLimits.MaximumContentBytes)
        {
            throw new MessageValidationException(
                "message_too_large",
                "Message content exceeds the 128 KiB limit."
            );
        }

        if (request.ContentType == MessageContentTypes.Card)
        {
            try
            {
                CardParser.Parse(request.Content);
            }
            catch (CardFormatException exception)
            {
                throw new MessageValidationException("invalid_card", exception.Message);
            }
        }

        var tags = request.Tags
            ?? throw new MessageValidationException("invalid_tags", "标签列表不能为空。");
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

        return new PublishMessageRequest
        {
            ChannelId = request.ChannelId,
            ContentType = request.ContentType,
            Content = request.Content,
            Tags = distinctTags.Order(StringComparer.Ordinal).ToArray(),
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

        PublishMessageRequest normalized = Validate(
            new PublishMessageRequest
            {
                ChannelId = "update",
                ContentType = request.ContentType,
                Content = request.Content,
                Tags = request.Tags,
            }
        );
        return new UpdateMessageRequest
        {
            ContentType = normalized.ContentType,
            Content = normalized.Content,
            Tags = normalized.Tags,
            ExpectedRevision = request.ExpectedRevision,
        };
    }

    /// <summary>
    /// 根据凭据授权及频道标签策略校验消息是否允许发送。
    /// </summary>
    /// <param name="request">待授权的消息请求。</param>
    /// <param name="credentialScope">API 凭据拥有的频道和标签权限。</param>
    /// <param name="channelPolicy">目标频道当前允许使用的标签。</param>
    /// <exception cref="MessageValidationException">凭据或频道不允许发送该请求时抛出。</exception>
    public static void ValidateAuthorization(
        PublishMessageRequest request,
        CredentialScope credentialScope,
        ChannelPublishPolicy channelPolicy
    )
    {
        request = Validate(request);
        ArgumentNullException.ThrowIfNull(credentialScope);
        ArgumentNullException.ThrowIfNull(channelPolicy);

        if (!credentialScope.AllChannels && !credentialScope.ChannelIds.Contains(request.ChannelId))
        {
            throw new MessageValidationException(
                "channel_not_authorized",
                "此 API 凭据无权向该频道发送消息。"
            );
        }

        if (request.Tags.Count == 0)
        {
            if (
                !credentialScope.AllTags
                && !credentialScope.TagIds.Contains(MessageLimits.UncategorizedTagId)
            )
            {
                throw new MessageValidationException(
                    "tag_not_authorized",
                    "发送无标签消息需要单独授予未分类权限。"
                );
            }

            return;
        }

        foreach (string tagId in request.Tags)
        {
            if (!channelPolicy.AllowedTagIds.Contains(tagId))
            {
                throw new MessageValidationException(
                    "tag_not_allowed_in_channel",
                    $"标签“{tagId}”未分配给该频道。"
                );
            }

            if (!credentialScope.AllTags && !credentialScope.TagIds.Contains(tagId))
            {
                throw new MessageValidationException(
                    "tag_not_authorized",
                    $"此 API 凭据无权使用标签“{tagId}”发送消息。"
                );
            }
        }
    }

    /// <summary>
    /// 按协议规定的小写字符集合校验频道或标签标识。
    /// </summary>
    /// <param name="value">待校验的标识。</param>
    /// <param name="field">错误信息中使用的协议字段名。</param>
    /// <exception cref="MessageValidationException">标识为空或包含不支持的字符时抛出。</exception>
    private static void ValidateIdentifier(string value, string field)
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
/// 定义消息站与桌面客户端共用的协议限制。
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
    /// 获取表示无标签消息的保留标识。
    /// </summary>
    public const string UncategorizedTagId = "uncategorized";

    /// <summary>
    /// 获取发送幂等键的有效期。
    /// </summary>
    public static readonly TimeSpan IdempotencyKeyLifetime = TimeSpan.FromMinutes(5);
}
