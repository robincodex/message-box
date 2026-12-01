using MessageBox.Core.Client;

namespace MessageBox.Core.Tests;

/// <summary>
/// 验证订阅链接不会将令牌混入 API 地址，且保留反向代理前缀。
/// </summary>
public sealed class SubscriptionLinkTests
{
    /// <summary>
    /// 验证片段令牌与基地址被分离，并保留端口和路径前缀。
    /// </summary>
    [Fact]
    public void Parse_PreservesProxyPrefixAndSeparatesToken()
    {
        SubscriptionLink link = SubscriptionLink.Parse(
            " https://station.example:8443/messages/subscribe#token=mbx_abcdefghijklmnop "
        );
        Assert.Equal("https://station.example:8443/messages/", link.BaseUri.AbsoluteUri);
        Assert.Equal("mbx_abcdefghijklmnop", link.Token);
    }

    /// <summary>
    /// 验证格式错误、隐式用户凭据、查询令牌及附加片段字段均显式拒绝。
    /// </summary>
    /// <param name="value">不会泄露真实令牌的固定测试输入。</param>
    [Theory]
    [InlineData("file:///subscribe#token=mbx_abcdefghijklmnop")]
    [InlineData("https://user:pass@station.example/subscribe#token=mbx_abcdefghijklmnop")]
    [InlineData("https://station.example/subscribe?token=mbx_abcdefghijklmnop")]
    [InlineData("https://station.example/subscribe#token=short")]
    [InlineData("https://station.example/subscribe#token=mbx_abcdefghijklmnop&x=1")]
    [InlineData("https://station.example/other#token=mbx_abcdefghijklmnop")]
    public void Parse_RejectsInvalidLinks(string value)
    {
        Assert.Throws<FormatException>(() => SubscriptionLink.Parse(value));
    }
}
