using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;

namespace RobinCode.MessageBox.Client.Tests;

/// <summary>
/// 验证依赖注入扩展的注册结果。
/// </summary>
public sealed class DependencyInjectionTests
{
    /// <summary>
    /// 验证解析出的客户端使用配置的地址与凭据，并通过 IHttpClientFactory 管道发送。
    /// </summary>
    [Fact]
    public async Task AddMessageBoxClient_ResolvesConfiguredClient()
    {
        HttpRequestMessage? sent = null;
        var services = new ServiceCollection();
        services
            .AddMessageBoxClient(options =>
            {
                options.StationAddress = new Uri("https://station.example/prefix");
                options.ApiToken = "secret";
            })
            .ConfigurePrimaryHttpMessageHandler(() =>
                new StubHandler(request =>
                {
                    sent = request;
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                })
            );
        using ServiceProvider provider = services.BuildServiceProvider();

        MessageBoxClient client = provider.GetRequiredService<MessageBoxClient>();
        await client.DeleteAsync("m1");

        Assert.Equal(
            ("https://station.example/prefix/v1/messages/m1", "secret"),
            (sent!.RequestUri!.AbsoluteUri, sent.Headers.Authorization!.Parameter)
        );
    }

    /// <summary>
    /// 仅替换网络边界的测试传输。
    /// </summary>
    /// <param name="respond">生成响应的函数。</param>
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        /// <summary>
        /// 把请求交给测试函数处理。
        /// </summary>
        /// <param name="request">客户端构建的请求。</param>
        /// <param name="cancellationToken">取消信号。</param>
        /// <returns>测试响应。</returns>
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => Task.FromResult(respond(request));
    }
}
