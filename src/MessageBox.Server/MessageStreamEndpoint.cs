using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using MessageBox.Core.Protocol;
using MessageBox.Core.Storage;
using RobinCode.MessageBox.Client;

namespace MessageBox.Server;

/// <summary>
/// 从独占游标之后读取持久化消息，并轮询序列以发送新到达的消息。
/// </summary>
public static class MessageStreamEndpoint
{
    /// <summary>
    /// 校验 WebSocket 请求，先发送有界历史批次，再持续发送新持久化的消息。
    /// </summary>
    /// <param name="context">包含 HTTP 请求及取消信号的上下文。</param>
    /// <param name="store">消息站的持久化存储。</param>
    /// <param name="stationStore">用于实时检查订阅撤销的凭据存储。</param>
    /// <returns>客户端断开或请求取消后完成的异步任务。</returns>
    public static async Task HandleAsync(
        HttpContext context,
        MessageStore store,
        StationStore stationStore
    )
    {
        string? token = ApiTokenAuthenticator.GetBearerToken(context);
        AuthenticatedCredential? credential = token is null
            ? null
            : stationStore.Authenticate(token);
        if (credential?.Kind != CredentialKinds.Subscription)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (
            !long.TryParse(
                context.Request.Query["after"],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out long cursor
            )
        )
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (cursor < 0)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(
            context.RequestAborted
        );
        Task receiver = ObserveDisconnectAsync(socket, lifetime);
        ILogger logger = context
            .RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger("MessageBox.Server.MessageStreamEndpoint");
        try
        {
            await SendMessagesAsync(socket, store, stationStore, token!, cursor, lifetime.Token);
            if (socket.State == WebSocketState.CloseSent)
            {
                await receiver.WaitAsync(TimeSpan.FromSeconds(2), context.RequestAborted);
            }
        }
        catch (TimeoutException)
        {
            logger.LogDebug("订阅连接未及时回复关闭握手，结束连接。");
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (WebSocketException exception)
        {
            logger.LogDebug(exception, "订阅推送连接已断开。");
        }
        finally
        {
            await lifetime.CancelAsync();
            try
            {
                await receiver;
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (WebSocketException exception)
            {
                logger.LogDebug(exception, "订阅接收连接已断开。");
            }
            if (socket.State == WebSocketState.CloseReceived)
            {
                using var closing = CancellationTokenSource.CreateLinkedTokenSource(
                    context.RequestAborted
                );
                closing.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    await socket.CloseOutputAsync(
                        WebSocketCloseStatus.NormalClosure,
                        null,
                        closing.Token
                    );
                }
                catch (OperationCanceledException) when (closing.IsCancellationRequested)
                {
                    logger.LogDebug("订阅连接的关闭帧发送已取消。");
                }
                catch (WebSocketException exception)
                {
                    logger.LogDebug(exception, "订阅连接已在关闭握手期间断开。");
                }
            }
        }
    }

    /// <summary>
    /// 消费客户端帧并在断开时取消发送循环，避免空闲连接持续轮询数据库。
    /// </summary>
    /// <param name="socket">当前订阅连接。</param>
    /// <param name="lifetime">任一网络方向结束时取消整个连接。</param>
    /// <returns>客户端关闭或网络中断后完成的任务。</returns>
    private static async Task ObserveDisconnectAsync(
        WebSocket socket,
        CancellationTokenSource lifetime
    )
    {
        byte[] buffer = new byte[1024];
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                ValueWebSocketReceiveResult result = await socket.ReceiveAsync(
                    buffer.AsMemory(),
                    lifetime.Token
                );
                if (result.MessageType == WebSocketMessageType.Close)
                    return;
            }
        }
        finally
        {
            await lifetime.CancelAsync();
        }
    }

    /// <summary>
    /// 按已提交游标轮询消息，订阅被撤销时发送关闭帧，由连接所有者限时等待握手。
    /// </summary>
    /// <param name="socket">当前订阅连接。</param>
    /// <param name="store">持久化消息存储。</param>
    /// <param name="stationStore">可实时更新的授权存储。</param>
    /// <param name="token">本次连接的认证令牌。</param>
    /// <param name="cursor">独占起始游标。</param>
    /// <param name="cancellation">连接结束的取消信号。</param>
    /// <returns>连接断开或订阅失效后完成的任务。</returns>
    private static async Task SendMessagesAsync(
        WebSocket socket,
        MessageStore store,
        StationStore stationStore,
        string token,
        long cursor,
        CancellationToken cancellation
    )
    {
        while (socket.State == WebSocketState.Open && !cancellation.IsCancellationRequested)
        {
            AuthenticatedCredential? credential = stationStore.Authenticate(token);
            if (credential?.Kind != CredentialKinds.Subscription)
            {
                await socket.CloseOutputAsync(
                    WebSocketCloseStatus.PolicyViolation,
                    "Subscription revoked",
                    cancellation
                );
                return;
            }

            MessageSyncBatch batch = store.GetBatch(cursor, credential.Scope);
            if (batch.Messages.Count == 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), cancellation);
                continue;
            }

            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(
                batch,
                ProtocolJsonContext.Default.MessageSyncBatch
            );
            await socket.SendAsync(payload, WebSocketMessageType.Text, true, cancellation);
            cursor = batch.NextCursor;
        }
    }
}
