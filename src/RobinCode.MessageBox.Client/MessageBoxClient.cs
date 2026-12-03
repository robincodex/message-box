using System.Net;
using System.Net.Http.Headers;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RobinCode.MessageBox.Client;

/// <summary>
/// 使用发送凭据向消息站发布、更新和删除消息，并按配置自动重试临时故障。
/// </summary>
/// <remarks>实例是线程安全的，建议在应用内复用。</remarks>
public sealed class MessageBoxClient : IDisposable
{
    /// <summary>
    /// 发送请求使用的 HTTP 客户端。
    /// </summary>
    private readonly HttpClient _http;

    /// <summary>
    /// 是否由本实例创建并负责释放 <see cref="_http"/>。
    /// </summary>
    private readonly bool _ownsHttp;

    /// <summary>
    /// 以 / 结尾的消息站基地址。
    /// </summary>
    private readonly Uri _baseAddress;

    /// <summary>
    /// 去除首尾空白的发送凭据。
    /// </summary>
    private readonly string _token;

    /// <summary>
    /// 单次尝试的超时。
    /// </summary>
    private readonly TimeSpan _timeout;

    /// <summary>
    /// 重试配置的快照。
    /// </summary>
    private readonly MessageBoxRetryOptions _retry;

    /// <summary>
    /// 使用自建且不跟随重定向的 HTTP 连接创建客户端。
    /// </summary>
    /// <param name="options">客户端配置。</param>
    /// <exception cref="ArgumentException">配置不合法时抛出。</exception>
    public MessageBoxClient(MessageBoxClientOptions options)
        : this(
            new HttpClient(
                new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                }
            ),
            options,
            ownsHttp: true
        ) { }

    /// <summary>
    /// 使用外部提供的 HTTP 客户端创建客户端；释放本实例不会释放该 HTTP 客户端。
    /// </summary>
    /// <param name="http">HTTP 客户端，建议关闭自动重定向。</param>
    /// <param name="options">客户端配置。</param>
    /// <exception cref="ArgumentException">配置不合法时抛出。</exception>
    public MessageBoxClient(HttpClient http, MessageBoxClientOptions options)
        : this(http, options, ownsHttp: false) { }

    /// <summary>
    /// 校验配置并保存依赖。
    /// </summary>
    /// <param name="http">HTTP 客户端。</param>
    /// <param name="options">客户端配置。</param>
    /// <param name="ownsHttp">是否负责释放 HTTP 客户端。</param>
    private MessageBoxClient(HttpClient http, MessageBoxClientOptions options, bool ownsHttp)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        try
        {
            _baseAddress = options.Validate();
        }
        catch when (ownsHttp)
        {
            http.Dispose();
            throw;
        }

        _http = http;
        _ownsHttp = ownsHttp;
        if (ownsHttp)
        {
            _http.Timeout = Timeout.InfiniteTimeSpan;
        }

        _token = options.ApiToken.Trim();
        _timeout = options.Timeout;
        _retry = new MessageBoxRetryOptions
        {
            MaxRetries = options.Retry.MaxRetries,
            BaseDelay = options.Retry.BaseDelay,
            MaxDelay = options.Retry.MaxDelay,
        };
    }

    /// <summary>
    /// 获取或设置重试前的等待实现，测试中可替换为不实际等待的版本。
    /// </summary>
    internal Func<TimeSpan, CancellationToken, Task> DelayAsync { get; set; } = Task.Delay;

    /// <summary>
    /// 向频道发布一条消息。
    /// </summary>
    /// <param name="channelId">目标频道标识。</param>
    /// <param name="content">由 <see cref="MessageContent"/> 工厂方法或构建器生成的内容。</param>
    /// <param name="idempotencyKey">幂等键，1 到 128 个字符；为空时自动生成，且所有重试复用同一个键。</param>
    /// <param name="cancellationToken">取消信号。</param>
    /// <returns>已存储的消息；<see cref="PublishMessageResult.IsDuplicate"/> 表示复用了相同幂等键的结果。</returns>
    /// <exception cref="MessageValidationException">频道标识不合法时抛出。</exception>
    /// <exception cref="MessageBoxApiException">消息站拒绝请求时抛出。</exception>
    /// <exception cref="HttpRequestException">重试后仍无法连接时抛出。</exception>
    /// <exception cref="TimeoutException">重试后仍超时时抛出。</exception>
    public async Task<PublishMessageResult> PublishAsync(
        string channelId,
        MessageContent content,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default
    )
    {
        MessageValidator.ValidateIdentifier(channelId, "channelId");
        ArgumentNullException.ThrowIfNull(content);
        if (
            idempotencyKey is not null
            && (
                string.IsNullOrWhiteSpace(idempotencyKey)
                || idempotencyKey.Length > MessageLimits.MaximumIdempotencyKeyLength
            )
        )
        {
            throw new ArgumentException(
                $"幂等键长度必须为 1 至 {MessageLimits.MaximumIdempotencyKeyLength} 个字符。",
                nameof(idempotencyKey)
            );
        }

        string key = idempotencyKey ?? Guid.NewGuid().ToString("N");
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(
            new PublishMessageRequest
            {
                ChannelId = channelId,
                ContentType = content.ContentType,
                Content = content.Content,
                Tags = content.Tags,
            },
            PublisherJsonContext.Request.PublishMessageRequest
        );
        using HttpResponseMessage response = await SendAsync(
                HttpMethod.Post,
                "v1/messages",
                body,
                key,
                cancellationToken
            )
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadAsync(
                response,
                PublisherJsonContext.Default.PublishMessageResult,
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 用新内容替换已发布消息的正文与标签；频道不可更改。
    /// </summary>
    /// <param name="messageId">消息标识。</param>
    /// <param name="content">新内容。</param>
    /// <param name="expectedRevision">预期的当前修订号；不一致时抛出 <see cref="MessageBoxRevisionConflictException"/>。为空时直接覆盖。</param>
    /// <param name="cancellationToken">取消信号。</param>
    /// <returns>更新后的消息。</returns>
    /// <exception cref="MessageBoxRevisionConflictException">修订号冲突时抛出；网络重试后的冲突同样直接抛出。</exception>
    /// <exception cref="MessageBoxApiException">消息站拒绝请求时抛出。</exception>
    /// <exception cref="HttpRequestException">重试后仍无法连接时抛出。</exception>
    /// <exception cref="TimeoutException">重试后仍超时时抛出。</exception>
    public async Task<MessageEnvelope> UpdateAsync(
        string messageId,
        MessageContent content,
        long? expectedRevision = null,
        CancellationToken cancellationToken = default
    )
    {
        string path = MessagePath(messageId);
        ArgumentNullException.ThrowIfNull(content);
        if (expectedRevision is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(expectedRevision),
                "预期修订号必须大于零。"
            );
        }

        byte[] body = JsonSerializer.SerializeToUtf8Bytes(
            new UpdateMessageRequest
            {
                ContentType = content.ContentType,
                Content = content.Content,
                Tags = content.Tags,
                ExpectedRevision = expectedRevision,
            },
            PublisherJsonContext.Request.UpdateMessageRequest
        );
        using HttpResponseMessage response = await SendAsync(
                HttpMethod.Put,
                path,
                body,
                null,
                cancellationToken
            )
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await ReadAsync(
                response,
                PublisherJsonContext.Default.MessageEnvelope,
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 删除已发布的消息；重复删除同一消息视为成功。
    /// </summary>
    /// <param name="messageId">消息标识。</param>
    /// <param name="cancellationToken">取消信号。</param>
    /// <returns>表示删除完成的任务。</returns>
    /// <exception cref="MessageBoxApiException">消息站拒绝请求时抛出，例如 message_not_found。</exception>
    /// <exception cref="HttpRequestException">重试后仍无法连接时抛出。</exception>
    /// <exception cref="TimeoutException">重试后仍超时时抛出。</exception>
    public async Task DeleteAsync(string messageId, CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await SendAsync(
                HttpMethod.Delete,
                MessagePath(messageId),
                null,
                null,
                cancellationToken
            )
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 释放自建的 HTTP 客户端。
    /// </summary>
    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    /// <summary>
    /// 生成单条消息的相对路径。
    /// </summary>
    /// <param name="messageId">消息标识。</param>
    /// <returns>相对路径。</returns>
    private static string MessagePath(string messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId))
        {
            throw new ArgumentException("消息标识不能为空。", nameof(messageId));
        }

        return $"v1/messages/{Uri.EscapeDataString(messageId)}";
    }

    /// <summary>
    /// 发送请求，并对网络错误、超时和临时性状态码按退避策略重试。
    /// </summary>
    /// <param name="method">HTTP 方法。</param>
    /// <param name="path">相对消息站基地址的路径。</param>
    /// <param name="body">JSON 请求体；为空表示无正文。</param>
    /// <param name="idempotencyKey">可选的幂等键。</param>
    /// <param name="cancellationToken">调用方的取消信号。</param>
    /// <returns>最后一次尝试的响应，正文已缓冲。</returns>
    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        byte[]? body,
        string? idempotencyKey,
        CancellationToken cancellationToken
    )
    {
        var uri = new Uri(_baseAddress, path);
        for (int attempt = 0; ; attempt++)
        {
            bool canRetry = attempt < _retry.MaxRetries;
            using var request = new HttpRequestMessage(method, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
            if (idempotencyKey is not null)
            {
                request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
            }

            if (body is not null)
            {
                request.Content = new ByteArrayContent(body);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json")
                {
                    CharSet = "utf-8",
                };
            }

            using var attemptCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken
            );
            if (_timeout != Timeout.InfiniteTimeSpan)
            {
                attemptCancellation.CancelAfter(_timeout);
            }

            TimeSpan? retryAfter = null;
            try
            {
                HttpResponseMessage response = await _http
                    .SendAsync(request, attemptCancellation.Token)
                    .ConfigureAwait(false);
                if (!canRetry || !IsTransient(response.StatusCode))
                {
                    return response;
                }

                retryAfter = GetRetryAfter(response);
                if (retryAfter > _retry.MaxDelay)
                {
                    return response;
                }

                response.Dispose();
            }
            catch (HttpRequestException)
                when (canRetry && !cancellationToken.IsCancellationRequested) { }
            catch (OperationCanceledException exception)
                when (!cancellationToken.IsCancellationRequested)
            {
                if (!canRetry)
                {
                    throw new TimeoutException(
                        $"请求在 {_timeout.TotalSeconds:0.#} 秒内未完成。",
                        exception
                    );
                }
            }

            await DelayAsync(retryAfter ?? Backoff(attempt), cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 计算带随机抖动的指数退避等待时间。
    /// </summary>
    /// <param name="attempt">已失败的尝试序号，从 0 开始。</param>
    /// <returns>等待时间，不超过 <see cref="MessageBoxRetryOptions.MaxDelay"/>。</returns>
    private TimeSpan Backoff(int attempt)
    {
        double exponential =
            _retry.BaseDelay.TotalMilliseconds * Math.Pow(2, Math.Min(attempt, 30));
        double capped = Math.Min(exponential, _retry.MaxDelay.TotalMilliseconds);
        return TimeSpan.FromMilliseconds(capped * (0.5 + (Random.Shared.NextDouble() / 2)));
    }

    /// <summary>
    /// 判断状态码是否表示可重试的临时故障。
    /// </summary>
    /// <param name="status">状态码。</param>
    /// <returns>可重试时为 true。</returns>
    private static bool IsTransient(HttpStatusCode status) =>
        status
            is HttpStatusCode.RequestTimeout
                or HttpStatusCode.TooManyRequests
                or HttpStatusCode.BadGateway
                or HttpStatusCode.ServiceUnavailable
                or HttpStatusCode.GatewayTimeout;

    /// <summary>
    /// 读取 Retry-After 响应头。
    /// </summary>
    /// <param name="response">响应。</param>
    /// <returns>要求的等待时间；未提供时为空。</returns>
    private static TimeSpan? GetRetryAfter(HttpResponseMessage response)
    {
        RetryConditionHeaderValue? header = response.Headers.RetryAfter;
        if (header?.Delta is TimeSpan delta)
        {
            return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        }

        if (header?.Date is DateTimeOffset date)
        {
            TimeSpan wait = date - DateTimeOffset.UtcNow;
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        }

        return null;
    }

    /// <summary>
    /// 把非成功响应转换为异常。
    /// </summary>
    /// <param name="response">响应。</param>
    /// <param name="cancellationToken">取消信号。</param>
    /// <returns>表示检查完成的任务。</returns>
    /// <exception cref="MessageBoxApiException">响应不是 2xx 时抛出。</exception>
    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken
    )
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        int status = (int)response.StatusCode;
        string text = await response
            .Content.ReadAsStringAsync(cancellationToken)
            .ConfigureAwait(false);
        ErrorResponse? error = null;
        try
        {
            error = string.IsNullOrWhiteSpace(text)
                ? null
                : JsonSerializer.Deserialize(text, PublisherJsonContext.Default.ErrorResponse);
        }
        catch (JsonException) { }

        if (error?.Error is { Length: > 0 } code)
        {
            string message = string.IsNullOrEmpty(error.Message) ? code : error.Message;
            if (status == 409 && code == "revision_conflict")
            {
                throw new MessageBoxRevisionConflictException(message, error.CurrentRevision);
            }

            throw new MessageBoxApiException(status, code, message);
        }

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new MessageBoxApiException(
                status,
                "unauthorized",
                "API 密钥无效、已撤销或不是发送凭据。"
            );
        }

        throw new MessageBoxApiException(
            status,
            "request_failed",
            string.IsNullOrWhiteSpace(text)
                ? $"消息站返回 {status} {response.ReasonPhrase}。"
                : text
        );
    }

    /// <summary>
    /// 读取成功响应的 JSON 正文。
    /// </summary>
    /// <typeparam name="T">正文类型。</typeparam>
    /// <param name="response">成功响应。</param>
    /// <param name="typeInfo">源生成的类型元数据。</param>
    /// <param name="cancellationToken">取消信号。</param>
    /// <returns>正文对象。</returns>
    /// <exception cref="MessageBoxApiException">正文为空或不是有效 JSON 时抛出。</exception>
    private static async Task<T> ReadAsync<T>(
        HttpResponseMessage response,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo,
        CancellationToken cancellationToken
    )
        where T : class
    {
        try
        {
            using Stream stream = await response
                .Content.ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);
            T? value = await JsonSerializer
                .DeserializeAsync(stream, typeInfo, cancellationToken)
                .ConfigureAwait(false);
            if (value is not null)
            {
                return value;
            }
        }
        catch (JsonException) { }

        throw new MessageBoxApiException(
            (int)response.StatusCode,
            "invalid_response",
            "消息站返回了无法识别的响应。"
        );
    }
}

/// <summary>
/// 消息站返回的错误正文。
/// </summary>
internal sealed class ErrorResponse
{
    /// <summary>
    /// 获取稳定的错误码。
    /// </summary>
    public string? Error { get; init; }

    /// <summary>
    /// 获取错误说明。
    /// </summary>
    public string? Message { get; init; }

    /// <summary>
    /// 获取修订冲突时消息站上的当前修订号。
    /// </summary>
    public long? CurrentRevision { get; init; }
}

/// <summary>
/// 发送客户端使用的源生成 JSON 元数据，属性名为驼峰形式。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
)]
[JsonSerializable(typeof(PublishMessageRequest))]
[JsonSerializable(typeof(UpdateMessageRequest))]
[JsonSerializable(typeof(PublishMessageResult))]
[JsonSerializable(typeof(MessageEnvelope))]
[JsonSerializable(typeof(ErrorResponse))]
internal sealed partial class PublisherJsonContext : JsonSerializerContext
{
    /// <summary>
    /// 获取写出请求体用的上下文：引号以 \" 转义且不转义非 ASCII 字符，避免中文与卡片 JSON 正文膨胀。
    /// </summary>
    public static PublisherJsonContext Request => RequestContextHolder.Value;

    /// <summary>
    /// 延迟创建请求上下文，确保生成代码中的 <see cref="Default"/> 已初始化。
    /// </summary>
    private static class RequestContextHolder
    {
        /// <summary>
        /// 写出请求体用的上下文实例。
        /// </summary>
        public static readonly PublisherJsonContext Value = new(
            new JsonSerializerOptions(Default.Options)
            {
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }
        );
    }
}
