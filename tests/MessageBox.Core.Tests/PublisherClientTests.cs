using System.Net;
using System.Text;
using MessageBox.Core.Client;
using MessageBox.Core.Protocol;
using MessageBox.Core.Samples;
using MessageBox.Core.Validation;

namespace MessageBox.Core.Tests;

/// <summary>
/// 验证发布客户端的请求构建、错误映射，以及共享示例消息的有效性。
/// </summary>
public sealed class PublisherClientTests
{
    /// <summary>
    /// 验证发布请求使用 Bearer 头、幂等键和驼峰 JSON，并解析返回的消息。
    /// </summary>
    [Fact]
    public async Task PublishAsync_SendsAuthenticatedJsonAndParsesResult()
    {
        string? body = null;
        using var client = new PublisherClient(
            "https://station.example/prefix",
            " secret ",
            new StubHandler(request =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal(
                    "https://station.example/prefix/v1/messages",
                    request.RequestUri!.AbsoluteUri
                );
                Assert.Equal(
                    ("Bearer", "secret"),
                    (request.Headers.Authorization!.Scheme, request.Headers.Authorization.Parameter)
                );
                Assert.Equal(["key-1"], request.Headers.GetValues("Idempotency-Key"));
                body = request.Content!.ReadAsStringAsync().Result;
                return Response(
                    HttpStatusCode.OK,
                    """{"message":{"id":"m1","sequence":7,"channelId":"general","contentType":"card","content":"[]","tags":["build"],"createdAt":"2025-01-01T00:00:00+00:00"},"isDuplicate":true}"""
                );
            })
        );

        var result = await client.PublishAsync(
            new PublishMessageRequest
            {
                ChannelId = "general",
                ContentType = "card",
                Content = "[]",
                Tags = ["build"],
            },
            "key-1"
        );

        Assert.Equal(
            """{"channelId":"general","contentType":"card","content":"[]","tags":["build"]}""",
            body
        );
        Assert.True(result.IsDuplicate);
        Assert.Equal(
            ("m1", 7L, "general"),
            (result.Message.Id, result.Message.Sequence, result.Message.ChannelId)
        );
    }

    /// <summary>
    /// 验证错误响应映射为包含状态码、错误码和描述的异常。
    /// </summary>
    /// <param name="status">HTTP 状态码。</param>
    /// <param name="responseBody">响应正文。</param>
    /// <param name="code">期望错误码。</param>
    /// <param name="message">期望描述。</param>
    [Theory]
    [InlineData(
        400,
        """{"error":"invalid_card","message":"[0].type 必须为 card。"}""",
        "invalid_card",
        "[0].type 必须为 card。"
    )]
    [InlineData(404, """{"error":"channel_not_found"}""", "channel_not_found", "channel_not_found")]
    [InlineData(401, "", "unauthorized", "API 密钥无效、已撤销或不是发送凭据。")]
    [InlineData(502, "Bad Gateway", "request_failed", "Bad Gateway")]
    public async Task PublishAsync_MapsErrorResponses(
        int status,
        string responseBody,
        string code,
        string message
    )
    {
        using var client = new PublisherClient(
            "http://localhost:5278/",
            "token",
            new StubHandler(_ => Response((HttpStatusCode)status, responseBody))
        );

        var exception = await Assert.ThrowsAsync<PublishException>(() =>
            client.PublishAsync(new PublishMessageRequest { ChannelId = "general" })
        );

        Assert.Equal(
            (status, code, message),
            (exception.StatusCode, exception.Code, exception.Message)
        );
    }

    /// <summary>
    /// 验证更新请求使用认证 PUT、稳定 id 路径和完整请求体，并读取修订消息。
    /// </summary>
    [Fact]
    public async Task UpdateAsync_SendsRequestAndParsesRevision()
    {
        string? body = null;
        using var client = new PublisherClient(
            "https://station.example/prefix",
            "secret",
            new StubHandler(request =>
            {
                Assert.Equal(HttpMethod.Put, request.Method);
                Assert.Equal(
                    "https://station.example/prefix/v1/messages/m1",
                    request.RequestUri!.AbsoluteUri
                );
                Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
                Assert.Equal("secret", request.Headers.Authorization.Parameter);
                body = request.Content!.ReadAsStringAsync().Result;
                return Response(
                    HttpStatusCode.OK,
                    """{"id":"m1","sequence":8,"channelId":"general","contentType":"card","content":"[]","tags":["ops"],"createdAt":"2025-01-01T00:00:00+00:00","revision":2,"updatedAt":"2025-01-01T00:01:00+00:00","deleted":false}"""
                );
            })
        );

        MessageEnvelope updated = await client.UpdateAsync(
            "m1",
            new UpdateMessageRequest
            {
                ContentType = MessageContentTypes.Card,
                Content = "[]",
                Tags = ["ops"],
                ExpectedRevision = 1,
            }
        );

        Assert.Equal(
            """{"contentType":"card","content":"[]","tags":["ops"],"expectedRevision":1}""",
            body
        );
        Assert.Equal(
            ("m1", 8L, 2L, "[]", "ops"),
            (
                updated.Id,
                updated.Sequence,
                updated.Revision,
                updated.Content,
                Assert.Single(updated.Tags)
            )
        );
        Assert.Equal(DateTimeOffset.Parse("2025-01-01T00:01:00+00:00"), updated.UpdatedAt);
    }

    /// <summary>
    /// 验证版本冲突响应映射为保留状态码和错误码的发布异常。
    /// </summary>
    [Fact]
    public async Task UpdateAsync_MapsRevisionConflict()
    {
        using var client = new PublisherClient(
            "https://station.example",
            "secret",
            new StubHandler(_ =>
                Response(
                    HttpStatusCode.Conflict,
                    """{"error":"revision_conflict","message":"message changed"}"""
                )
            )
        );

        PublishException exception = await Assert.ThrowsAsync<PublishException>(() =>
            client.UpdateAsync("m1", new UpdateMessageRequest { Content = "change" })
        );

        Assert.Equal(
            (409, "revision_conflict", "message changed"),
            (exception.StatusCode, exception.Code, exception.Message)
        );
    }

    /// <summary>
    /// 验证删除请求使用认证 DELETE，并将无正文的成功响应映射为正常完成。
    /// </summary>
    [Fact]
    public async Task DeleteAsync_SendsAuthenticatedDelete()
    {
        using var client = new PublisherClient(
            "https://station.example/",
            "secret",
            new StubHandler(request =>
            {
                Assert.Equal(HttpMethod.Delete, request.Method);
                Assert.Equal(
                    "https://station.example/v1/messages/m1",
                    request.RequestUri!.AbsoluteUri
                );
                Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            })
        );

        await client.DeleteAsync("m1");
    }

    /// <summary>
    /// 验证只接受 http/https 地址和非空密钥。
    /// </summary>
    /// <param name="address">消息站地址。</param>
    /// <param name="token">API 密钥。</param>
    [Theory]
    [InlineData("ftp://station.example", "token")]
    [InlineData("station.example", "token")]
    [InlineData("https://station.example", " ")]
    public void Constructor_RejectsInvalidAddressOrToken(string address, string token)
    {
        Assert.Throws<ArgumentException>(() => new PublisherClient(address, token));
    }

    /// <summary>
    /// 验证每个共享示例都能通过消息站的协议校验，避免模板与开发数据发送失败。
    /// </summary>
    [Fact]
    public void Samples_AllPassProtocolValidation()
    {
        var samples = MessageSamples.Create(DateTimeOffset.UnixEpoch.AddYears(55));

        Assert.Equal(
            ["markdown", "markdown", "markdown", "card", "card", "card", "card"],
            samples.Select(sample => sample.ContentType)
        );
        foreach (var sample in samples)
        {
            var validated = MessageValidator.Validate(
                new PublishMessageRequest
                {
                    ChannelId = "general",
                    ContentType = sample.ContentType,
                    Content = sample.Content,
                }
            );
            Assert.Equal(sample.Content, validated.Content);
        }
    }

    /// <summary>
    /// 创建固定状态码和正文的响应。
    /// </summary>
    /// <param name="status">状态码。</param>
    /// <param name="body">正文。</param>
    /// <returns>HTTP 响应。</returns>
    private static HttpResponseMessage Response(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>
    /// 仅替换网络边界的测试传输。
    /// </summary>
    /// <param name="respond">验证请求并生成响应的函数。</param>
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        /// <summary>
        /// 把请求交给测试函数处理。
        /// </summary>
        /// <param name="request">客户端构建的请求。</param>
        /// <param name="cancellationToken">取消信号。</param>
        /// <returns>固定响应。</returns>
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => Task.FromResult(respond(request));
    }
}
