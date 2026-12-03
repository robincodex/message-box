using MessageBox.Core.Protocol;
using RobinCode.MessageBox.Client;

namespace MessageBox.Core.Validation;

/// <summary>
/// 校验发送凭据是否有权向频道发送带指定标签的消息。
/// </summary>
public static class PublishAuthorization
{
    /// <summary>
    /// 根据凭据授权及频道标签策略校验消息是否允许发送。
    /// </summary>
    /// <param name="request">待授权的消息请求。</param>
    /// <param name="credentialScope">API 凭据拥有的频道和标签权限。</param>
    /// <param name="channelPolicy">目标频道当前允许使用的标签。</param>
    /// <exception cref="MessageValidationException">凭据或频道不允许发送该请求时抛出。</exception>
    public static void Validate(
        PublishMessageRequest request,
        CredentialScope credentialScope,
        ChannelPublishPolicy channelPolicy
    )
    {
        request = MessageValidator.Validate(request);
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
}
