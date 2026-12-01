using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using MessageBox.Core.Protocol;
using MessageBox.Core.Storage;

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
    /// <param name="apiToken">服务端配置的 API 令牌。</param>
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
        while (
            socket.State == WebSocketState.Open && !context.RequestAborted.IsCancellationRequested
        )
        {
            credential = stationStore.Authenticate(token!);
            if (credential?.Kind != CredentialKinds.Subscription)
            {
                await socket.CloseAsync(
                    WebSocketCloseStatus.PolicyViolation,
                    "Subscription revoked",
                    context.RequestAborted
                );
                return;
            }

            MessageSyncBatch batch = store.GetBatch(cursor, credential.Scope);
            if (batch.Messages.Count == 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), context.RequestAborted);
                continue;
            }

            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(
                batch,
                ProtocolJsonContext.Default.MessageSyncBatch
            );
            await socket.SendAsync(
                payload,
                WebSocketMessageType.Text,
                true,
                context.RequestAborted
            );
            cursor = batch.NextCursor;
        }
    }
}
