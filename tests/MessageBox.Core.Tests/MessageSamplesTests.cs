using MessageBox.Core.Samples;
using RobinCode.MessageBox.Client;

namespace MessageBox.Core.Tests;

/// <summary>
/// 验证共享示例消息的有效性。
/// </summary>
public sealed class MessageSamplesTests
{
    /// <summary>
    /// 验证每个共享示例都能通过消息站的协议校验，避免模板与开发数据发送失败。
    /// </summary>
    [Fact]
    public void Samples_AllPassProtocolValidation()
    {
        var samples = MessageSamples.Create(DateTimeOffset.UnixEpoch.AddYears(55));

        Assert.Equal(
            ["markdown", "markdown", "markdown", "card", "card", "card", "card"],
            samples.Select(sample => sample.Content.ContentType)
        );
        foreach (var sample in samples)
        {
            var validated = MessageValidator.Validate(
                new PublishMessageRequest
                {
                    ChannelId = "general",
                    ContentType = sample.Content.ContentType,
                    Content = sample.Content.Content,
                }
            );
            Assert.Equal(sample.Content.Content, validated.Content);
        }
    }
}
