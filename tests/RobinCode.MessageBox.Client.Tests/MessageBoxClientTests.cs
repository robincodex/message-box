using System.Net;
using System.Text;

namespace RobinCode.MessageBox.Client.Tests;

/// <summary>
/// 验证发送客户端的请求构建、错误映射、超时与重试策略。
/// </summary>
public sealed class MessageBoxClientTests
{
    /// <summary>
    /// 验证发布请求保留路径前缀、使用去除空白的 Bearer 凭据、幂等键和驼峰 JSON，并解析返回的消息。
    /// </summary>
    [Fact]
    public async Task PublishAsync_SendsAuthenticatedJsonAndParsesResult()
    {
        string? body = null;
        using MessageBoxClient client = CreateClient(
            async (request, _) =>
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
                body = await request.Content!.ReadAsStringAsync();
                return Response(
                    HttpStatusCode.OK,
                    """{"message":{"id":"m1","sequence":7,"channelId":"general","contentType":"card","content":"[]","tags":["build"],"createdAt":"2025-01-01T00:00:00+00:00"},"isDuplicate":true}"""
                );
            },
            address: "https://station.example/prefix",
            token: " secret "
        );

        PublishMessageResult result = await client.PublishAsync(
            "general",
            MessageContent.Markdown("**hi**", "ops", "build"),
            "key-1"
        );

        Assert.Equal(
            """{"channelId":"general","contentType":"markdown","content":"**hi**","tags":["build","ops"]}""",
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
        using MessageBoxClient client = CreateClient(
            (_, _) => Task.FromResult(Response((HttpStatusCode)status, responseBody)),
            maxRetries: 0
        );

        var exception = await Assert.ThrowsAsync<MessageBoxApiException>(() =>
            client.PublishAsync("general", MessageContent.Markdown("x"))
        );

        Assert.Equal(
            (status, code, message),
            (exception.StatusCode, exception.Code, exception.Message)
        );
    }

    /// <summary>
    /// 验证更新请求使用认证 PUT、转义后的 id 路径和完整请求体，并读取修订消息。
    /// </summary>
    [Fact]
    public async Task UpdateAsync_SendsRequestAndParsesRevision()
    {
        string? body = null;
        using MessageBoxClient client = CreateClient(
            async (request, _) =>
            {
                Assert.Equal(HttpMethod.Put, request.Method);
                Assert.Equal(
                    "https://station.example/v1/messages/m%2F1",
                    request.RequestUri!.AbsoluteUri
                );
                Assert.False(request.Headers.Contains("Idempotency-Key"));
                body = await request.Content!.ReadAsStringAsync();
                return Response(
                    HttpStatusCode.OK,
                    """{"id":"m/1","sequence":8,"channelId":"general","contentType":"card","content":"[]","tags":["ops"],"createdAt":"2025-01-01T00:00:00+00:00","revision":2,"updatedAt":"2025-01-01T00:01:00+00:00","deleted":false}"""
                );
            }
        );

        MessageEnvelope updated = await client.UpdateAsync(
            "m/1",
            MessageContent.Card("""[{"type":"card","modules":[]}]""", "ops"),
            expectedRevision: 1
        );

        Assert.Equal(
            """{"contentType":"card","content":"[{\"type\":\"card\",\"modules\":[]}]","tags":["ops"],"expectedRevision":1}""",
            body
        );
        Assert.Equal(("m/1", 8L, 2L), (updated.Id, updated.Sequence, updated.Revision));
        Assert.Equal(DateTimeOffset.Parse("2025-01-01T00:01:00+00:00"), updated.UpdatedAt);
    }

    /// <summary>
    /// 验证修订冲突映射为带当前修订号的专用异常。
    /// </summary>
    [Fact]
    public async Task UpdateAsync_MapsRevisionConflict()
    {
        using MessageBoxClient client = CreateClient(
            (_, _) =>
                Task.FromResult(
                    Response(
                        HttpStatusCode.Conflict,
                        """{"error":"revision_conflict","message":"message changed","currentRevision":5}"""
                    )
                )
        );

        var exception = await Assert.ThrowsAsync<MessageBoxRevisionConflictException>(() =>
            client.UpdateAsync("m1", MessageContent.Markdown("change"), 4)
        );

        Assert.Equal(
            (409, "revision_conflict", "message changed", 5L),
            (exception.StatusCode, exception.Code, exception.Message, exception.CurrentRevision)
        );
    }

    /// <summary>
    /// 验证删除请求使用认证 DELETE，并将无正文的成功响应视为正常完成。
    /// </summary>
    [Fact]
    public async Task DeleteAsync_SendsAuthenticatedDelete()
    {
        HttpRequestMessage? sent = null;
        using MessageBoxClient client = CreateClient(
            (request, _) =>
            {
                sent = request;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
        );

        await client.DeleteAsync("m1");

        Assert.Equal(
            (HttpMethod.Delete, "https://station.example/v1/messages/m1", "Bearer"),
            (sent!.Method, sent.RequestUri!.AbsoluteUri, sent.Headers.Authorization!.Scheme)
        );
    }

    /// <summary>
    /// 验证临时故障会重试，且未指定幂等键时所有尝试复用同一个自动生成的键。
    /// </summary>
    [Fact]
    public async Task PublishAsync_RetriesTransientFailureWithSameGeneratedKey()
    {
        var keys = new List<string>();
        int attempts = 0;
        using MessageBoxClient client = CreateClient(
            (request, _) =>
            {
                keys.Add(request.Headers.GetValues("Idempotency-Key").Single());
                return ++attempts switch
                {
                    1 => throw new HttpRequestException("connection reset"),
                    2 => Task.FromResult(Response(HttpStatusCode.ServiceUnavailable, "")),
                    _ => Task.FromResult(PublishedResponse()),
                };
            },
            out List<TimeSpan> delays
        );

        PublishMessageResult result = await client.PublishAsync(
            "general",
            MessageContent.Markdown("x")
        );

        Assert.Equal("m1", result.Message.Id);
        Assert.Equal(3, keys.Count);
        Assert.Single(keys.Distinct());
        Assert.Matches("^[0-9a-f]{32}$", keys[0]);
        Assert.Equal(2, delays.Count);
        Assert.InRange(delays[0], TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100));
        Assert.InRange(delays[1], TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200));
    }

    /// <summary>
    /// 验证 Retry-After 不超过上限时按消息站要求等待后重试。
    /// </summary>
    [Fact]
    public async Task PublishAsync_HonorsRetryAfter()
    {
        int attempts = 0;
        using MessageBoxClient client = CreateClient(
            (_, _) =>
                Task.FromResult(
                    ++attempts == 1 ? TooManyRequests(TimeSpan.FromSeconds(2)) : PublishedResponse()
                ),
            out List<TimeSpan> delays
        );

        await client.PublishAsync("general", MessageContent.Markdown("x"));

        Assert.Equal([TimeSpan.FromSeconds(2)], delays);
    }

    /// <summary>
    /// 验证 Retry-After 超过单次等待上限时不再重试，直接报告限流错误。
    /// </summary>
    [Fact]
    public async Task PublishAsync_StopsWhenRetryAfterExceedsMaxDelay()
    {
        int attempts = 0;
        using MessageBoxClient client = CreateClient(
            (_, _) =>
            {
                attempts++;
                return Task.FromResult(TooManyRequests(TimeSpan.FromMinutes(5)));
            },
            out List<TimeSpan> delays
        );

        var exception = await Assert.ThrowsAsync<MessageBoxApiException>(() =>
            client.PublishAsync("general", MessageContent.Markdown("x"))
        );

        Assert.Equal((429, 1), (exception.StatusCode, attempts));
        Assert.Empty(delays);
    }

    /// <summary>
    /// 验证非临时性错误不会重试。
    /// </summary>
    [Fact]
    public async Task PublishAsync_DoesNotRetryClientErrors()
    {
        int attempts = 0;
        using MessageBoxClient client = CreateClient(
            (_, _) =>
            {
                attempts++;
                return Task.FromResult(
                    Response(HttpStatusCode.BadRequest, """{"error":"invalid_identifier"}""")
                );
            },
            out List<TimeSpan> delays
        );

        await Assert.ThrowsAsync<MessageBoxApiException>(() =>
            client.PublishAsync("general", MessageContent.Markdown("x"))
        );

        Assert.Equal(1, attempts);
        Assert.Empty(delays);
    }

    /// <summary>
    /// 验证重试耗尽后抛出最后一次的网络异常，退避时间受上限约束。
    /// </summary>
    [Fact]
    public async Task PublishAsync_ThrowsAfterRetriesExhausted()
    {
        int attempts = 0;
        using MessageBoxClient client = CreateClient(
            (_, _) =>
            {
                attempts++;
                throw new HttpRequestException("offline");
            },
            out List<TimeSpan> delays,
            maxRetries: 3,
            maxDelay: TimeSpan.FromMilliseconds(150)
        );

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.PublishAsync("general", MessageContent.Markdown("x"))
        );

        Assert.Equal(4, attempts);
        Assert.Equal(3, delays.Count);
        Assert.All(delays, delay =>
            Assert.InRange(delay, TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(150))
        );
    }

    /// <summary>
    /// 验证单次尝试超时会转换为 TimeoutException。
    /// </summary>
    [Fact]
    public async Task PublishAsync_ConvertsAttemptTimeoutToTimeoutException()
    {
        using MessageBoxClient client = CreateClient(
            async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return PublishedResponse();
            },
            maxRetries: 0,
            timeout: TimeSpan.FromMilliseconds(50)
        );

        await Assert.ThrowsAsync<TimeoutException>(() =>
            client.PublishAsync("general", MessageContent.Markdown("x"))
        );
    }

    /// <summary>
    /// 验证调用方取消时立即停止，不重试也不转换为超时。
    /// </summary>
    [Fact]
    public async Task PublishAsync_CallerCancellationIsNotRetried()
    {
        using var cancellation = new CancellationTokenSource();
        int attempts = 0;
        using MessageBoxClient client = CreateClient(
            async (_, cancellationToken) =>
            {
                attempts++;
                await cancellation.CancelAsync();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return PublishedResponse();
            },
            out List<TimeSpan> delays
        );

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.PublishAsync("general", MessageContent.Markdown("x"), null, cancellation.Token)
        );

        Assert.Equal(1, attempts);
        Assert.Empty(delays);
    }

    /// <summary>
    /// 验证只接受 http/https 绝对地址和非空凭据。
    /// </summary>
    /// <param name="address">消息站地址；为空表示未配置。</param>
    /// <param name="token">发送凭据。</param>
    [Theory]
    [InlineData("ftp://station.example", "token")]
    [InlineData(null, "token")]
    [InlineData("https://station.example", " ")]
    public void Constructor_RejectsInvalidOptions(string? address, string token)
    {
        Assert.Throws<ArgumentException>(() =>
            new MessageBoxClient(
                new MessageBoxClientOptions
                {
                    StationAddress = address is null ? null : new Uri(address),
                    ApiToken = token,
                }
            )
        );
    }

    /// <summary>
    /// 使用测试传输创建客户端，并丢弃等待记录。
    /// </summary>
    /// <param name="respond">处理请求的函数。</param>
    /// <param name="address">消息站地址。</param>
    /// <param name="token">发送凭据。</param>
    /// <param name="maxRetries">最大重试次数。</param>
    /// <param name="timeout">单次尝试超时。</param>
    /// <returns>客户端。</returns>
    private static MessageBoxClient CreateClient(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond,
        string address = "https://station.example",
        string token = "secret",
        int maxRetries = 3,
        TimeSpan? timeout = null
    ) => CreateClient(respond, out _, maxRetries, address: address, token: token, timeout: timeout);

    /// <summary>
    /// 使用测试传输创建客户端，并记录每次重试前的等待时间而不实际等待。
    /// </summary>
    /// <param name="respond">处理请求的函数。</param>
    /// <param name="delays">重试等待记录。</param>
    /// <param name="maxRetries">最大重试次数。</param>
    /// <param name="maxDelay">单次等待上限。</param>
    /// <param name="address">消息站地址。</param>
    /// <param name="token">发送凭据。</param>
    /// <param name="timeout">单次尝试超时。</param>
    /// <returns>客户端。</returns>
    private static MessageBoxClient CreateClient(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond,
        out List<TimeSpan> delays,
        int maxRetries = 3,
        TimeSpan? maxDelay = null,
        string address = "https://station.example",
        string token = "secret",
        TimeSpan? timeout = null
    )
    {
        var recorded = new List<TimeSpan>();
        delays = recorded;
        return new MessageBoxClient(
            new HttpClient(new StubHandler(respond)),
            new MessageBoxClientOptions
            {
                StationAddress = new Uri(address),
                ApiToken = token,
                Timeout = timeout ?? TimeSpan.FromSeconds(30),
                Retry = new MessageBoxRetryOptions
                {
                    MaxRetries = maxRetries,
                    BaseDelay = TimeSpan.FromMilliseconds(100),
                    MaxDelay = maxDelay ?? TimeSpan.FromSeconds(30),
                },
            }
        )
        {
            DelayAsync = (delay, _) =>
            {
                recorded.Add(delay);
                return Task.CompletedTask;
            },
        };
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
    /// 创建发布成功的响应。
    /// </summary>
    /// <returns>HTTP 响应。</returns>
    private static HttpResponseMessage PublishedResponse() =>
        Response(
            HttpStatusCode.OK,
            """{"message":{"id":"m1","sequence":1,"channelId":"general","contentType":"markdown","content":"x","tags":[],"createdAt":"2025-01-01T00:00:00+00:00"},"isDuplicate":false}"""
        );

    /// <summary>
    /// 创建带 Retry-After 的限流响应。
    /// </summary>
    /// <param name="retryAfter">要求的等待时间。</param>
    /// <returns>HTTP 响应。</returns>
    private static HttpResponseMessage TooManyRequests(TimeSpan retryAfter)
    {
        HttpResponseMessage response = Response(HttpStatusCode.TooManyRequests, "");
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(
            retryAfter
        );
        return response;
    }

    /// <summary>
    /// 仅替换网络边界的测试传输。
    /// </summary>
    /// <param name="respond">验证请求并生成响应的函数。</param>
    private sealed class StubHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond
    ) : HttpMessageHandler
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
        ) => respond(request, cancellationToken);
    }
}
