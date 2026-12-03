using MessageBox.Core.Protocol;
using MessageBox.Core.Validation;
using RobinCode.MessageBox.Client;

namespace MessageBox.Core.Tests;

/// <summary>
/// 验证发送凭据与频道策略对消息投递目标的授权边界。
/// </summary>
public sealed class PublishAuthorizationTests
{
    /// <summary>
    /// 验证凭据必须明确授权目标频道，除非其包含全部频道权限。
    /// </summary>
    [Fact]
    public void Validate_RequiresChannelGrant()
    {
        var request = ValidatedRequest(channelId: "alerts");
        var scope = new CredentialScope
        {
            ChannelIds = new HashSet<string>(["build"], StringComparer.Ordinal),
        };

        var exception = Assert.Throws<MessageValidationException>(() =>
            PublishAuthorization.Validate(request, scope, EmptyChannelPolicy())
        );

        Assert.Equal("channel_not_authorized", exception.Code);
    }

    /// <summary>
    /// 验证消息的每个标签都必须同时得到凭据和目标频道授权。
    /// </summary>
    [Fact]
    public void Validate_RequiresEveryMessageTagInCredentialAndChannel()
    {
        var request = ValidatedRequest("alerts", "build", "internal");
        var scope = new CredentialScope
        {
            AllChannels = true,
            TagIds = new HashSet<string>(["build"], StringComparer.Ordinal),
        };
        var channel = new ChannelPublishPolicy
        {
            AllowedTagIds = new HashSet<string>(["build", "internal"], StringComparer.Ordinal),
        };

        var exception = Assert.Throws<MessageValidationException>(() =>
            PublishAuthorization.Validate(request, scope, channel)
        );

        Assert.Equal("tag_not_authorized", exception.Code);
    }

    /// <summary>
    /// 验证无标签消息需要单独授予未分类权限。
    /// </summary>
    [Fact]
    public void Validate_UntaggedMessageRequiresUncategorizedGrant()
    {
        var request = ValidatedRequest("alerts");
        var scope = new CredentialScope { AllChannels = true };

        var exception = Assert.Throws<MessageValidationException>(() =>
            PublishAuthorization.Validate(request, scope, EmptyChannelPolicy())
        );

        Assert.Equal("tag_not_authorized", exception.Code);
    }

    /// <summary>
    /// 验证全部范围凭据也包含未来新增的频道和标签。
    /// </summary>
    [Fact]
    public void Validate_AllScopeAllowsAssignedTags()
    {
        var request = ValidatedRequest("future_channel", "new_tag");
        var scope = new CredentialScope { AllChannels = true, AllTags = true };
        var channel = new ChannelPublishPolicy
        {
            AllowedTagIds = new HashSet<string>(["new_tag"], StringComparer.Ordinal),
        };

        PublishAuthorization.Validate(request, scope, channel);
    }

    /// <summary>
    /// 为权限断言创建有效且规范化的请求。
    /// </summary>
    /// <param name="channelId">目标频道标识。</param>
    /// <param name="tags">可选消息标签。</param>
    /// <returns>已校验的 Markdown 请求。</returns>
    private static PublishMessageRequest ValidatedRequest(string channelId, params string[] tags) =>
        MessageValidator.Validate(new PublishMessageRequest { ChannelId = channelId, Tags = tags });

    /// <summary>
    /// 创建未分配任何标签的频道策略。
    /// </summary>
    /// <returns>不允许任何标签的频道发送策略。</returns>
    private static ChannelPublishPolicy EmptyChannelPolicy() =>
        new() { AllowedTagIds = new HashSet<string>(StringComparer.Ordinal) };
}
