using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace RobinCode.MessageBox.Client;

/// <summary>
/// 把 <see cref="MessageBoxClient"/> 注册到依赖注入容器的扩展方法。
/// </summary>
public static class MessageBoxClientServiceCollectionExtensions
{
    /// <summary>
    /// 注册由 IHttpClientFactory 管理连接的 <see cref="MessageBoxClient"/>（瞬态）。
    /// </summary>
    /// <param name="services">服务集合。</param>
    /// <param name="configure">配置消息站地址、发送凭据、超时与重试。</param>
    /// <returns>可继续配置 HTTP 管道的构建器。</returns>
    public static IHttpClientBuilder AddMessageBoxClient(
        this IServiceCollection services,
        Action<MessageBoxClientOptions> configure
    )
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        services.AddOptions<MessageBoxClientOptions>().Configure(configure);
        return services
            .AddHttpClient(nameof(MessageBoxClient))
            .ConfigureHttpClient(http => http.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() =>
                new SocketsHttpHandler { AllowAutoRedirect = false }
            )
            .AddTypedClient(
                (http, provider) =>
                    new MessageBoxClient(
                        http,
                        provider.GetRequiredService<IOptions<MessageBoxClientOptions>>().Value
                    )
            );
    }
}
