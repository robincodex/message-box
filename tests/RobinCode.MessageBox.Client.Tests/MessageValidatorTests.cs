namespace RobinCode.MessageBox.Client.Tests;

/// <summary>
/// 验证协议格式与正文大小边界。
/// </summary>
public sealed class MessageValidatorTests
{
    /// <summary>
    /// 验证频道和标签标识仅接受协议规定的小写字符集合。
    /// </summary>
    [Fact]
    public void Validate_AcceptsIdentifiersFromProtocolAlphabet()
    {
        var normalized = MessageValidator.Validate(
            new PublishMessageRequest { ChannelId = "a_9-z", Tags = ["tag_a-9"] }
        );

        Assert.Equal("a_9-z", normalized.ChannelId);
        Assert.Equal(["tag_a-9"], normalized.Tags);
    }

    /// <summary>
    /// 验证空值、大写字母、空白和标点符号均会导致标识校验失败。
    /// </summary>
    /// <param name="channelId">待测频道标识。</param>
    /// <param name="tagId">待测标签标识。</param>
    [Theory]
    [InlineData("", "tag")]
    [InlineData("Upper", "tag")]
    [InlineData("has space", "tag")]
    [InlineData("valid", "tag.dot")]
    [InlineData("valid", "标签")]
    public void Validate_RejectsIdentifiersOutsideProtocolAlphabet(string channelId, string tagId)
    {
        var exception = Assert.Throws<MessageValidationException>(() =>
            MessageValidator.Validate(
                new PublishMessageRequest { ChannelId = channelId, Tags = [tagId] }
            )
        );

        Assert.Equal("invalid_identifier", exception.Code);
    }

    /// <summary>
    /// 验证正文大小上限按 UTF-8 字节计算，且恰好达到上限时允许发送。
    /// </summary>
    [Fact]
    public void Validate_AcceptsBodyAtExactly128KiB()
    {
        string content = new string('界', 43_690) + "xy";

        var normalized = MessageValidator.Validate(
            new PublishMessageRequest { ChannelId = "alerts", Content = content }
        );

        Assert.Equal(
            MessageLimits.MaximumContentBytes,
            System.Text.Encoding.UTF8.GetByteCount(normalized.Content)
        );
    }

    /// <summary>
    /// 验证正文超过上限一个字节时会被拒绝。
    /// </summary>
    [Fact]
    public void Validate_RejectsBodyOneByteOver128KiB()
    {
        string content = new string('a', MessageLimits.MaximumContentBytes + 1);

        var exception = Assert.Throws<MessageValidationException>(() =>
            MessageValidator.Validate(
                new PublishMessageRequest { ChannelId = "alerts", Content = content }
            )
        );

        Assert.Equal("message_too_large", exception.Code);
    }

    /// <summary>
    /// 验证首版协议拒绝重复标签，而不是静默去重。
    /// </summary>
    [Fact]
    public void Validate_RejectsDuplicateTagIds()
    {
        var exception = Assert.Throws<MessageValidationException>(() =>
            MessageValidator.Validate(
                new PublishMessageRequest { ChannelId = "alerts", Tags = ["build", "build"] }
            )
        );

        Assert.Equal("duplicate_tag", exception.Code);
    }

    /// <summary>
    /// 验证协议拒绝 markdown 和 card 以外的内容格式。
    /// </summary>
    [Fact]
    public void Validate_RejectsUnsupportedContentType()
    {
        var exception = Assert.Throws<MessageValidationException>(() =>
            MessageValidator.Validate(
                new PublishMessageRequest { ChannelId = "alerts", ContentType = "html" }
            )
        );

        Assert.Equal("unsupported_content_type", exception.Code);
    }

    /// <summary>
    /// 验证卡片正文不合法时以 invalid_card 拒绝，并包含出错位置。
    /// </summary>
    [Fact]
    public void Validate_RejectsMalformedCardWithInvalidCardCode()
    {
        var exception = Assert.Throws<MessageValidationException>(() =>
            MessageValidator.Validate(
                new PublishMessageRequest
                {
                    ChannelId = "alerts",
                    ContentType = "card",
                    Content =
                        """[{"type":"card","modules":[{"type":"image-group","elements":[{"type":"image","src":"file:///c:/a.png"}]}]}]""",
                }
            )
        );

        Assert.Equal("invalid_card", exception.Code);
        Assert.Equal(
            "[0].modules[0].elements[0].src 必须为 http 或 https 地址。",
            exception.Message
        );
    }

    /// <summary>
    /// 验证合法卡片正文原样通过校验。
    /// </summary>
    [Fact]
    public void Validate_AcceptsWellFormedCard()
    {
        const string content = """[{"type":"card","modules":[{"type":"divider"}]}]""";

        var normalized = MessageValidator.Validate(
            new PublishMessageRequest
            {
                ChannelId = "alerts",
                ContentType = "card",
                Content = content,
            }
        );

        Assert.Equal("card", normalized.ContentType);
        Assert.Equal(content, normalized.Content);
    }

    /// <summary>
    /// 验证更新请求沿用消息内容校验并规范化标签，同时保留可选预期修订号。
    /// </summary>
    [Fact]
    public void ValidateUpdate_NormalizesTagsAndKeepsExpectedRevision()
    {
        UpdateMessageRequest normalized = MessageValidator.Validate(
            new UpdateMessageRequest
            {
                ContentType = MessageContentTypes.Card,
                Content = """[{"type":"card","modules":[{"type":"divider"}]}]""",
                Tags = ["ops", "build"],
                ExpectedRevision = 4,
            }
        );

        Assert.Equal(MessageContentTypes.Card, normalized.ContentType);
        Assert.Equal(["build", "ops"], normalized.Tags);
        Assert.Equal(4, normalized.ExpectedRevision);
    }

    /// <summary>
    /// 验证更新请求拒绝零或负数的预期修订号。
    /// </summary>
    /// <param name="revision">无效预期修订号。</param>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ValidateUpdate_RejectsNonPositiveExpectedRevision(long revision)
    {
        MessageValidationException exception = Assert.Throws<MessageValidationException>(() =>
            MessageValidator.Validate(
                new UpdateMessageRequest { Content = "body", ExpectedRevision = revision }
            )
        );

        Assert.Equal("invalid_revision", exception.Code);
    }
}
