using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using MessageBox.Core.Protocol;
using RobinCode.MessageBox.Client;

namespace MessageBox.Core.Client;

/// <summary>
/// 使用 Bearer 令牌读取订阅目录和批次，禁止重定向时转发凭据。
/// </summary>
public sealed class StationClient : IDisposable
{
    /// <summary>
    /// 限制单次响应；为 100 条最坏转义比例的 128 KiB 正文预留空间。
    /// </summary>
    private const int MaximumBatchBytes = 80 * 1024 * 1024;

    /// <summary>
    /// 获取不含令牌的 API 地址及独立认证令牌。
    /// </summary>
    private readonly SubscriptionLink _link;

    /// <summary>
    /// 获取当前订阅独占的 HTTP 客户端。
    /// </summary>
    private readonly HttpClient _http;

    /// <summary>
    /// 创建不跟随重定向的认证客户端。
    /// </summary>
    /// <param name="link">已校验的订阅连接信息。</param>
    /// <param name="handler">可选测试传输；由此客户端释放。</param>
    public StationClient(SubscriptionLink link, HttpMessageHandler? handler = null)
    {
        _link = link;
        _http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = link.BaseUri,
            Timeout = TimeSpan.FromSeconds(30),
            MaxResponseContentBufferSize = MaximumBatchBytes,
        };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            link.Token
        );
    }

    /// <summary>
    /// 取得订阅授权目录，不产生本地订阅副作用。
    /// </summary>
    /// <param name="cancellationToken">取消预览或连接的信号。</param>
    /// <returns>包含稳定站点标识的授权目录。</returns>
    public async Task<SubscriptionInfo> GetInfoAsync(CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await _http.GetAsync(
            "v1/subscription",
            cancellationToken
        );
        response.EnsureSuccessStatusCode();
        SubscriptionInfo info = await response.Content.ReadFromJsonAsync(
            ClientJsonContext.Default.SubscriptionInfo,
            cancellationToken
        ) ?? throw new InvalidDataException("消息站未返回订阅信息。");
        if (
            string.IsNullOrWhiteSpace(info.StationId)
            || string.IsNullOrWhiteSpace(info.Id)
            || string.IsNullOrWhiteSpace(info.Name)
        )
        {
            throw new InvalidDataException("消息站未返回有效的订阅身份。");
        }
        return info;
    }

    /// <summary>
    /// 下载消息站当前 logo。
    /// </summary>
    /// <param name="cancellationToken">取消下载的信号。</param>
    /// <returns>不超过 <see cref="Storage.StationLogo.MaximumBytes"/> 的图片字节。</returns>
    public async Task<byte[]> GetLogoAsync(CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await _http.GetAsync(
            "v1/station/logo",
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken
        );
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > Storage.StationLogo.MaximumBytes)
        {
            throw new InvalidDataException("消息站 logo 过大。");
        }
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) != 0)
        {
            if (buffer.Length + read > Storage.StationLogo.MaximumBytes)
            {
                throw new InvalidDataException("消息站 logo 过大。");
            }
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    /// <summary>
    /// 读取首次最近 100 条或指定游标之后的一批保留消息。
    /// </summary>
    /// <param name="after">为空表示首次同步，否则表示独占起始游标。</param>
    /// <param name="cancellationToken">取消读取的信号。</param>
    /// <returns>有序消息及下一游标。</returns>
    public async Task<MessageSyncBatch> GetBatchAsync(
        long? after,
        CancellationToken cancellationToken
    )
    {
        string path = after is null ? "v1/messages/initial" : $"v1/messages?after={after.Value}";
        using HttpResponseMessage response = await _http.GetAsync(path, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(
            ClientJsonContext.Default.MessageSyncBatch,
            cancellationToken
        ) ?? throw new InvalidDataException("消息站未返回消息批次。");
    }

    /// <summary>
    /// 从已提交游标衔接 WebSocket，处理分片并拒绝二进制或超限消息。
    /// </summary>
    /// <param name="after">最后成功提交的序列游标。</param>
    /// <param name="cancellationToken">取消连接的信号。</param>
    /// <returns>实时或追补的完整消息批次。</returns>
    public async IAsyncEnumerable<MessageSyncBatch> StreamAsync(
        long after,
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        var uri = new UriBuilder(new Uri(_link.BaseUri, $"v1/stream?after={after}"))
        {
            Scheme = _link.BaseUri.Scheme == "https" ? "wss" : "ws",
        };
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", $"Bearer {_link.Token}");
        await socket.ConnectAsync(uri.Uri, cancellationToken);
        byte[] buffer = new byte[16 * 1024];
        using var payload = new MemoryStream();
        while (!cancellationToken.IsCancellationRequested)
        {
            ValueWebSocketReceiveResult result = await socket.ReceiveAsync(
                buffer.AsMemory(),
                cancellationToken
            );
            if (result.MessageType == WebSocketMessageType.Close)
            {
                if (socket.CloseStatus == WebSocketCloseStatus.PolicyViolation)
                {
                    throw new HttpRequestException(
                        "订阅已失效或被撤销。",
                        null,
                        System.Net.HttpStatusCode.Unauthorized
                    );
                }
                throw new WebSocketException("消息站关闭了连接。");
            }
            if (
                result.MessageType != WebSocketMessageType.Text
                || payload.Length + result.Count > MaximumBatchBytes
            )
            {
                throw new InvalidDataException("消息站返回了不支持或过大的推送。");
            }
            payload.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage)
            {
                continue;
            }
            MessageSyncBatch batch = JsonSerializer.Deserialize(
                payload.GetBuffer().AsSpan(0, (int)payload.Length),
                ClientJsonContext.Default.MessageSyncBatch
            ) ?? throw new InvalidDataException("推送批次为空。");
            payload.SetLength(0);
            yield return batch;
        }
    }

    /// <summary>
    /// 释放 HTTP 传输和对应的连接资源。
    /// </summary>
    public void Dispose() => _http.Dispose();
}
