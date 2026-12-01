using System.Net;
using System.Text;
using MessageBox.Core.Client;

namespace MessageBox.Core.Tests;

/// <summary>
/// 验证网络边界的认证、路径和错误传播，而不依赖运行中的服务端。
/// </summary>
public sealed class StationClientTests
{
    /// <summary>
    /// 验证认证只使用请求头，代理前缀被保留，目录字段完整解析。
    /// </summary>
    [Fact]
    public async Task GetInfoAsync_UsesBearerHeaderAndParsesDirectory()
    {
        using var handler = new StubHandler(request =>
        {
            Assert.Equal(
                "https://station.example/prefix/v1/subscription",
                request.RequestUri!.AbsoluteUri
            );
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal("test-token", request.Headers.Authorization.Parameter);
            return Json(
                """
                {"stationId":"station","id":"sub","name":"站点",
                 "channels":[{"id":"general","name":"常规","tags":["build"]}],
                 "tags":[{"id":"build","name":"构建"}],"includesUncategorized":true}
                """
            );
        });
        using var client = Client(handler);
        var info = await client.GetInfoAsync(CancellationToken.None);
        Assert.Equal("station", info.StationId);
        Assert.Equal("sub", info.Id);
        Assert.Equal("站点", info.Name);
        Assert.Equal(
            ("general", "常规"),
            (Assert.Single(info.Channels).Id, Assert.Single(info.Channels).Name)
        );
        Assert.Equal(new[] { "build" }, info.Channels[0].Tags);
        Assert.Equal(("build", "构建"), (Assert.Single(info.Tags).Id, info.Tags[0].Name));
        Assert.True(info.IncludesUncategorized);
    }

    /// <summary>
    /// 验证首次同步和重连补发选择不同端点，并完整保留响应游标和消息。
    /// </summary>
    /// <param name="after">可空的已提交游标。</param>
    /// <param name="expectedPath">请求中预期出现的相对 API 路径。</param>
    [Theory]
    [InlineData(null, "/prefix/v1/messages/initial")]
    [InlineData(12L, "/prefix/v1/messages?after=12")]
    public async Task GetBatchAsync_SelectsInitialOrReplayEndpoint(long? after, string expectedPath)
    {
        using var handler = new StubHandler(request =>
        {
            Assert.Equal(expectedPath, request.RequestUri!.PathAndQuery);
            return Json(
                """
                {"messages":[{"id":"message","sequence":13,"channelId":"general","contentType":"markdown",
                "content":"# Build","tags":["build"],"createdAt":"2026-12-01T00:00:00Z"}],"nextCursor":13,"hasMore":true}
                """
            );
        });
        using var client = Client(handler);
        var batch = await client.GetBatchAsync(after, CancellationToken.None);
        Assert.Equal(13, batch.NextCursor);
        Assert.True(batch.HasMore);
        var message = Assert.Single(batch.Messages);
        Assert.Equal(
            ("message", 13L, "general", "markdown", "# Build"),
            (message.Id, message.Sequence, message.ChannelId, message.ContentType, message.Content)
        );
        Assert.Equal(new[] { "build" }, message.Tags);
        Assert.Equal(DateTimeOffset.Parse("2026-12-01T00:00:00Z"), message.CreatedAt);
    }

    /// <summary>
    /// 验证认证失败保留 HTTP 状态码，供桌面停止重试并保留缓存。
    /// </summary>
    [Fact]
    public async Task GetInfoAsync_PreservesUnauthorizedStatus()
    {
        using var handler = new StubHandler(_ => new HttpResponseMessage(
            HttpStatusCode.Unauthorized
        ));
        using var client = Client(handler);
        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetInfoAsync(CancellationToken.None)
        );
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
    }

    /// <summary>
    /// 验证没有稳定站点身份的响应不能作为可用订阅。
    /// </summary>
    [Fact]
    public async Task GetInfoAsync_RejectsMissingIdentity()
    {
        using var handler = new StubHandler(_ => Json("""{"id":"sub","name":"Station"}"""));
        using var client = Client(handler);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.GetInfoAsync(CancellationToken.None)
        );
    }

    /// <summary>
    /// 创建固定基地址与测试传输的客户端。
    /// </summary>
    /// <param name="handler">测试 HTTP 处理程序。</param>
    /// <returns>待验证的网络客户端。</returns>
    private static StationClient Client(HttpMessageHandler handler) =>
        new(
            new SubscriptionLink(new Uri("https://station.example/prefix/"), "test-token"),
            handler
        );

    /// <summary>
    /// 创建可由源码生成 JSON 元数据读取的固定响应。
    /// </summary>
    /// <param name="json">预期协议负载。</param>
    /// <returns>HTTP 200 JSON 响应。</returns>
    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    /// <summary>
    /// 仅替换外部网络边界，保留真实 HTTP 请求构建和 JSON 解析。
    /// </summary>
    /// <param name="respond">验证请求并生成响应的函数。</param>
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        /// <summary>
        /// 将当前请求交给测试断言，不发起真实网络访问。
        /// </summary>
        /// <param name="request">生产客户端构建的请求。</param>
        /// <param name="cancellationToken">取消请求的信号。</param>
        /// <returns>固定测试响应。</returns>
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => Task.FromResult(respond(request));
    }
}
