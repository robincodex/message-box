using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using MessageBox.Core.Protocol;

namespace MessageBox.Core.Client;

/// <summary>
/// 使用发送凭据向消息站发布、更新和删除消息，禁止重定向以免转发令牌。
/// </summary>
public sealed class PublisherClient : IDisposable
{
    /// <summary>
    /// 当前客户端独占的 HTTP 客户端。
    /// </summary>
    private readonly HttpClient _http;

    /// <summary>
    /// 创建发布客户端。
    /// </summary>
    /// <param name="stationAddress">消息站根地址，只允许 http 或 https。</param>
    /// <param name="token">发送凭据令牌。</param>
    /// <param name="handler">可选测试传输；由此客户端释放。</param>
    /// <exception cref="ArgumentException">地址或令牌不合法时抛出。</exception>
    public PublisherClient(string stationAddress, string token, HttpMessageHandler? handler = null)
    {
        if (
            !Uri.TryCreate(stationAddress?.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        )
        {
            throw new ArgumentException(
                "消息站地址必须是 http 或 https 绝对地址。",
                nameof(stationAddress)
            );
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            throw new ArgumentException("API 密钥不能为空。", nameof(token));
        }

        string root = uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/";
        _http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(root),
            Timeout = TimeSpan.FromSeconds(30),
        };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            token.Trim()
        );
    }

    /// <summary>
    /// 发布一条消息。
    /// </summary>
    /// <param name="request">消息请求。</param>
    /// <param name="idempotencyKey">可选幂等键，5 分钟内重复提交返回同一条消息。</param>
    /// <param name="cancellationToken">取消信号。</param>
    /// <returns>发布结果。</returns>
    /// <exception cref="PublishException">消息站拒绝请求时抛出，包含错误码与描述。</exception>
    public async Task<PublishMessageResult> PublishAsync(
        PublishMessageRequest request,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default
    )
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "v1/messages")
        {
            Content = JsonContent.Create(request, ClientJsonContext.Default.PublishMessageRequest),
        };
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            message.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        using var response = await _http.SendAsync(message, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return await response.Content.ReadFromJsonAsync(
                ClientJsonContext.Default.PublishMessageResult,
                cancellationToken
            ) ?? throw new InvalidDataException("消息站未返回发布结果。");
        }

        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        throw CreateException(response.StatusCode, body);
    }

    /// <summary>
    /// 更新由当前发送凭据创建的消息。
    /// </summary>
    /// <param name="messageId">发布时返回的稳定消息标识。</param>
    /// <param name="request">新的内容、格式、标签和可选预期修订号。</param>
    /// <param name="cancellationToken">取消请求的信号。</param>
    /// <returns>服务端返回的最新消息。</returns>
    /// <exception cref="PublishException">消息站拒绝更新请求时抛出。</exception>
    public async Task<MessageEnvelope> UpdateAsync(
        string messageId,
        UpdateMessageRequest request,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        using var message = new HttpRequestMessage(
            HttpMethod.Put,
            $"v1/messages/{Uri.EscapeDataString(messageId)}"
        )
        {
            Content = JsonContent.Create(request, ClientJsonContext.Default.UpdateMessageRequest),
        };
        using var response = await _http.SendAsync(message, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return await response.Content.ReadFromJsonAsync(
                ClientJsonContext.Default.MessageEnvelope,
                cancellationToken
            ) ?? throw new InvalidDataException("消息站未返回更新后的消息。");
        }

        throw CreateException(
            response.StatusCode,
            await response.Content.ReadAsStringAsync(cancellationToken)
        );
    }

    /// <summary>
    /// 删除由当前发送凭据创建的消息。
    /// </summary>
    /// <param name="messageId">发布时返回的稳定消息标识。</param>
    /// <param name="cancellationToken">取消请求的信号。</param>
    /// <exception cref="PublishException">消息站拒绝删除请求时抛出。</exception>
    public async Task DeleteAsync(string messageId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        using var response = await _http.DeleteAsync(
            $"v1/messages/{Uri.EscapeDataString(messageId)}",
            cancellationToken
        );
        if (response.IsSuccessStatusCode)
            return;

        throw CreateException(
            response.StatusCode,
            await response.Content.ReadAsStringAsync(cancellationToken)
        );
    }

    /// <summary>
    /// 释放 HTTP 客户端。
    /// </summary>
    public void Dispose() => _http.Dispose();

    /// <summary>
    /// 从错误响应中读取 error 与 message 字段。
    /// </summary>
    /// <param name="body">响应正文。</param>
    /// <returns>错误码与描述；无法解析时使用通用值。</returns>
    private static (string Code, string Message) ParseError(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                string? code = document.RootElement.TryGetProperty("error", out var error)
                    ? error.GetString()
                    : null;
                string? message = document.RootElement.TryGetProperty("message", out var text)
                    ? text.GetString()
                    : null;
                return (code ?? "request_failed", message ?? code ?? "请求失败。");
            }
        }
        catch (JsonException) { }
        catch (InvalidOperationException) { }

        return ("request_failed", string.IsNullOrWhiteSpace(body) ? "请求失败。" : body);
    }

    /// <summary>
    /// 根据 HTTP 状态码和协议错误正文创建统一异常。
    /// </summary>
    /// <param name="statusCode">服务端状态码。</param>
    /// <param name="body">错误正文。</param>
    /// <returns>包含状态码、错误码和描述的异常。</returns>
    private static PublishException CreateException(
        System.Net.HttpStatusCode statusCode,
        string body
    )
    {
        if (statusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            return new PublishException(
                401,
                "unauthorized",
                "API 密钥无效、已撤销或不是发送凭据。"
            );
        }

        (string code, string description) = ParseError(body);
        return new PublishException((int)statusCode, code, description);
    }
}

/// <summary>
/// 消息站拒绝发布请求时抛出的异常。
/// </summary>
/// <param name="statusCode">HTTP 状态码。</param>
/// <param name="code">协议错误码。</param>
/// <param name="message">错误描述。</param>
public sealed class PublishException(int statusCode, string code, string message)
    : Exception(message)
{
    /// <summary>
    /// 获取 HTTP 状态码。
    /// </summary>
    public int StatusCode { get; } = statusCode;

    /// <summary>
    /// 获取协议错误码。
    /// </summary>
    public string Code { get; } = code;
}
