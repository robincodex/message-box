using System.Net;
using System.Net.WebSockets;
using MessageBox.Core.Client;
using MessageBox.Core.Protocol;
using MessageBox.Core.Storage;
using MessageBox.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using RobinCode.MessageBox.Client;

namespace MessageBox.Core.Tests;

/// <summary>
/// 使用随机本机端口验证真实 WebSocket 协议和连接回收。
/// </summary>
public sealed class MessageStreamTests
{
    /// <summary>
    /// 验证服务端推送可由客户端直接解析，撤销保留可识别的认证错误。
    /// </summary>
    [Fact]
    public async Task HandleAsync_StreamsCamelCaseAndRevocationToClient()
    {
        await using var server = await StreamServer.StartAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        server.Messages.Publish(
            new PublishMessageRequest
            {
                ChannelId = "general",
                ContentType = "markdown",
                Content = "# 实时消息",
                Tags = [],
            },
            "publisher"
        );
        using var client = new StationClient(
            new SubscriptionLink(server.Address, server.Credential.Token)
        );
        await using var stream = client.StreamAsync(0, timeout.Token).GetAsyncEnumerator();

        Assert.True(await stream.MoveNextAsync());
        MessageSyncBatch batch = stream.Current;
        MessageEnvelope message = Assert.Single(batch.Messages);
        Assert.Equal(1, batch.NextCursor);
        Assert.False(batch.HasMore);
        Assert.Equal(
            (1L, "general", "markdown", "# 实时消息"),
            (message.Sequence, message.ChannelId, message.ContentType, message.Content)
        );
        Assert.Empty(message.Tags);
        Assert.Equal(DateTimeOffset.UnixEpoch, message.CreatedAt);
        Assert.True(Guid.TryParseExact(message.Id, "N", out _));
        server.Station.RevokeCredential(server.Credential.Credential.Id);

        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(async () =>
            await stream.MoveNextAsync()
        );
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
        await server.Completed.Task.WaitAsync(timeout.Token);
    }

    /// <summary>
    /// 验证正常关闭会结束空闲轮询，撤销则不依赖客户端回复关闭握手。
    /// </summary>
    /// <param name="revoke">是否由服务端撤销订阅发起关闭。</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HandleAsync_ClosesIdleConnectionWithoutLeakingPolling(bool revoke)
    {
        await using var server = await StreamServer.StartAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", $"Bearer {server.Credential.Token}");
        var uri = new UriBuilder(new Uri(server.Address, "v1/stream?after=0")) { Scheme = "ws" };
        await socket.ConnectAsync(uri.Uri, timeout.Token);

        if (revoke)
        {
            server.Station.RevokeCredential(server.Credential.Credential.Id);
            WebSocketReceiveResult close = await socket.ReceiveAsync(
                new ArraySegment<byte>(new byte[128]),
                timeout.Token
            );
            Assert.Equal(WebSocketMessageType.Close, close.MessageType);
            Assert.Equal(WebSocketCloseStatus.PolicyViolation, close.CloseStatus);
        }
        else
        {
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", timeout.Token);
            Assert.Equal(WebSocketState.Closed, socket.State);
        }
        await server.Completed.Task.WaitAsync(timeout.Token);
    }

    /// <summary>
    /// 为每个测试拥有独立数据库和随机监听端口。
    /// </summary>
    private sealed class StreamServer : IAsyncDisposable
    {
        /// <summary>
        /// 获取仅由当前测试创建和清理的数据库夹具。
        /// </summary>
        private readonly StoreFixture _fixture = new();

        /// <summary>
        /// 获取承载生产推送端点的临时服务。
        /// </summary>
        private readonly WebApplication _app;

        /// <summary>
        /// 获取生产消息存储。
        /// </summary>
        public MessageStore Messages => _fixture.Store;

        /// <summary>
        /// 获取实时授权存储。
        /// </summary>
        public StationStore Station { get; }

        /// <summary>
        /// 获取当前测试签发的订阅。
        /// </summary>
        public IssuedCredential Credential { get; }

        /// <summary>
        /// 获取随机端口上的本机地址。
        /// </summary>
        public Uri Address => new(_app.Urls.Single());

        /// <summary>
        /// 获取生产端点完全退出的信号，而非仅客户端断开的信号。
        /// </summary>
        public TaskCompletionSource Completed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// 注册真实端点，仅隔离宿主配置，不替换传输和消息存储。
        /// </summary>
        private StreamServer()
        {
            Station = new StationStore(_fixture.DatabasePath, _fixture.Clock);
            Credential = Station.IssueCredential(
                "test",
                CredentialKinds.Subscription,
                new CredentialScope { AllChannels = true, AllTags = true }
            );
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            _app = builder.Build();
            _app.UseWebSockets();
            _app.Map("/v1/stream", async context =>
            {
                try
                {
                    await MessageStreamEndpoint.HandleAsync(context, Messages, Station);
                }
                finally
                {
                    Completed.TrySetResult();
                }
            });
        }

        /// <summary>
        /// 启动后才返回可连接的测试消息站。
        /// </summary>
        /// <returns>已就绪的服务夹具。</returns>
        public static async Task<StreamServer> StartAsync()
        {
            var server = new StreamServer();
            await server._app.StartAsync();
            return server;
        }

        /// <summary>
        /// 先停止请求再删除当前夹具的数据库。
        /// </summary>
        /// <returns>宿主退出后完成的异步操作。</returns>
        public async ValueTask DisposeAsync()
        {
            await _app.DisposeAsync();
            _fixture.Dispose();
        }
    }
}
