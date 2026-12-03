namespace RobinCode.MessageBox.Client;

/// <summary>
/// 配置 <see cref="MessageBoxClient"/> 连接的消息站和请求行为。
/// </summary>
public sealed class MessageBoxClientOptions
{
    /// <summary>
    /// 获取或设置消息站地址，例如 https://station.example；可包含路径前缀。
    /// </summary>
    public Uri? StationAddress { get; set; }

    /// <summary>
    /// 获取或设置发送凭据（API 密钥）。
    /// </summary>
    public string ApiToken { get; set; } = "";

    /// <summary>
    /// 获取或设置单次请求尝试的超时；重试会重新计时。默认 30 秒。
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 获取或设置重试策略。
    /// </summary>
    public MessageBoxRetryOptions Retry { get; set; } = new();

    /// <summary>
    /// 校验配置并返回规范化的消息站基地址（以 / 结尾）。
    /// </summary>
    /// <returns>消息站基地址。</returns>
    /// <exception cref="ArgumentException">配置不合法时抛出。</exception>
    internal Uri Validate()
    {
        if (
            StationAddress is not { IsAbsoluteUri: true } address
            || (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps)
        )
        {
            throw new ArgumentException(
                "StationAddress 必须是 http 或 https 绝对地址。",
                nameof(StationAddress)
            );
        }

        if (string.IsNullOrWhiteSpace(ApiToken))
        {
            throw new ArgumentException("ApiToken 不能为空。", nameof(ApiToken));
        }

        if (Timeout <= TimeSpan.Zero && Timeout != System.Threading.Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentException("Timeout 必须大于零。", nameof(Timeout));
        }

        ArgumentNullException.ThrowIfNull(Retry);
        Retry.Validate();
        string baseAddress = address.GetLeftPart(UriPartial.Path);
        return new Uri(baseAddress.EndsWith('/') ? baseAddress : baseAddress + "/");
    }
}

/// <summary>
/// 配置网络错误、超时以及 408、429、502、503、504 响应的重试。
/// </summary>
public sealed class MessageBoxRetryOptions
{
    /// <summary>
    /// 获取或设置首次请求之后的最大重试次数；0 表示不重试。默认 3。
    /// </summary>
    public int MaxRetries { get; set; } = 3;

    /// <summary>
    /// 获取或设置指数退避的基础等待时间。默认 0.5 秒。
    /// </summary>
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// 获取或设置单次等待的上限；消息站要求的 Retry-After 超过该值时不再重试。默认 30 秒。
    /// </summary>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 校验重试配置。
    /// </summary>
    /// <exception cref="ArgumentException">配置不合法时抛出。</exception>
    internal void Validate()
    {
        if (MaxRetries < 0)
        {
            throw new ArgumentException("MaxRetries 不能小于零。", nameof(MaxRetries));
        }

        if (BaseDelay < TimeSpan.Zero || MaxDelay < BaseDelay)
        {
            throw new ArgumentException(
                "BaseDelay 不能小于零，且 MaxDelay 不能小于 BaseDelay。",
                nameof(MaxDelay)
            );
        }
    }
}
