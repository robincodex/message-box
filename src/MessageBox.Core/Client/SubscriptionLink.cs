namespace MessageBox.Core.Client;

/// <summary>
/// 解析将订阅令牌保存在 URI 片段中的链接；片段不会随普通 HTTP 请求发送。
/// </summary>
/// <param name="BaseUri">消息站或反向代理前缀的基地址。</param>
/// <param name="Token">仅用于 Bearer 认证的订阅令牌。</param>
public sealed record SubscriptionLink(Uri BaseUri, string Token)
{
    /// <summary>
    /// 校验订阅链接格式并将展示页面地址转换为 API 基地址。
    /// </summary>
    /// <param name="value">以 /subscribe#token= 结尾的完整链接。</param>
    /// <returns>不包含令牌的基地址及独立令牌。</returns>
    /// <exception cref="FormatException">链接或令牌格式不合法时抛出。</exception>
    public static SubscriptionLink Parse(string value)
    {
        if (
            !Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri? uri)
            || uri.Scheme is not ("http" or "https")
            || uri.UserInfo.Length != 0
            || uri.Query.Length != 0
            || !uri.AbsolutePath.EndsWith("/subscribe", StringComparison.Ordinal)
            || !uri.Fragment.StartsWith("#token=", StringComparison.Ordinal)
        )
        {
            throw new FormatException("请输入完整的订阅链接。");
        }

        string token = Uri.UnescapeDataString(uri.Fragment[7..]);
        if (
            token.Length is < 16 or > 512
            || token.Any(character =>
                !char.IsAsciiLetterOrDigit(character) && character is not ('_' or '-')
            )
        )
        {
            throw new FormatException("订阅链接中的令牌不合法。");
        }

        var address = new UriBuilder(uri)
        {
            Fragment = "",
            Path = uri.AbsolutePath[..^"subscribe".Length],
        };
        return new SubscriptionLink(address.Uri, token);
    }
}
