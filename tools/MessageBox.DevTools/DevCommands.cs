using MessageBox.Core.Client;
using MessageBox.Core.Protocol;
using MessageBox.Core.Samples;
using MessageBox.Core.Storage;
using RobinCode.MessageBox.Client;

namespace MessageBox.DevTools;

/// <summary>
/// 提供开发期重建测试数据库与持续发送示例消息的命令。
/// </summary>
internal static class DevCommands
{
    /// <summary>
    /// 开发消息站地址，可用 MESSAGEBOX_URL 覆盖。
    /// </summary>
    private static readonly string StationUrl = Environment.GetEnvironmentVariable("MESSAGEBOX_URL")
        ?? "http://localhost:5278";

    /// <summary>
    /// 与 appsettings.Development.json 一致的开发发送令牌，可用 MESSAGEBOX_API_TOKEN 覆盖。
    /// </summary>
    private static readonly string PublisherToken = Environment.GetEnvironmentVariable(
        "MESSAGEBOX_API_TOKEN"
    ) ?? "messagebox-dev-publisher";

    /// <summary>
    /// 开发服务端使用的数据库路径（相对仓库根目录）。
    /// </summary>
    private const string DefaultDatabasePath = @"src\MessageBox.Server\artifacts\messagebox-dev.db";

    /// <summary>
    /// 生成的订阅链接写入的文件（相对仓库根目录，已被 git 忽略）。
    /// </summary>
    private const string SubscriptionLinkFile = @"artifacts\dev-subscription.txt";

    /// <summary>
    /// 测试频道：标识、名称与允许的标签。
    /// </summary>
    private static readonly (string Id, string Name, string[] Tags)[] Channels =
    [
        ("general", "综合", ["info"]),
        ("builds", "构建", ["build", "deploy"]),
        ("alerts", "告警", ["alert", "info"]),
    ];

    /// <summary>
    /// 测试标签：标识与名称。
    /// </summary>
    private static readonly (string Id, string Name)[] Tags =
    [
        ("build", "构建"),
        ("deploy", "部署"),
        ("alert", "告警"),
        ("info", "通知"),
    ];

    /// <summary>
    /// 示例消息按序号循环投递的频道与标签；空标签表示未分类消息。
    /// </summary>
    private static readonly (string Channel, string[] Tags)[] Targets =
    [
        ("general", ["info"]),
        ("general", []),
        ("builds", ["build"]),
        ("general", ["info"]),
        ("builds", ["build", "deploy"]),
        ("alerts", ["alert"]),
    ];

    /// <summary>
    /// 每轮发送之间的间隔。
    /// </summary>
    private static readonly TimeSpan SendInterval = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 发送命令的总轮数。
    /// </summary>
    private const int SendRounds = 10;

    /// <summary>
    /// 写入的历史消息轮数，每轮包含全部示例。
    /// </summary>
    private const int HistoryRounds = 3;

    /// <summary>
    /// 输出命令用法。
    /// </summary>
    /// <returns>进程退出码。</returns>
    public static int PrintUsage()
    {
        Console.WriteLine("用法：");
        Console.WriteLine(
            "  db [数据库路径]  删除并重建开发数据库，写入频道、标签、订阅凭据与历史消息"
        );
        Console.WriteLine("  send            每 5 秒发送一轮全部示例消息，共 10 轮");
        return 1;
    }

    /// <summary>
    /// 删除并重建开发数据库，写入测试目录、全权限订阅凭据和历史消息。
    /// </summary>
    /// <param name="databasePath">数据库路径；为空时使用开发服务端默认路径。</param>
    /// <returns>进程退出码。</returns>
    public static int ResetDatabase(string? databasePath)
    {
        if (IsStationRunning())
        {
            Console.Error.WriteLine(
                $"检测到消息站正在运行（{StationUrl}），请先停止后再重建数据库。"
            );
            return 2;
        }

        string path = Path.GetFullPath(databasePath ?? DefaultDatabasePath);
        foreach (string file in new[] { path, path + "-wal", path + "-shm" })
        {
            File.Delete(file);
        }

        var stations = new StationStore(path);
        stations.UpdateSettings("开发消息站", 30);
        stations.EnsureBootstrapPublisher(PublisherToken);
        foreach ((string id, string name) in Tags)
        {
            stations.SaveTag(id, name);
        }

        foreach ((string id, string name, string[] tags) in Channels)
        {
            stations.SaveChannel(id, name);
            stations.SetChannelTags(id, tags);
        }

        IssuedCredential subscription = stations.IssueCredential(
            "开发订阅（全部频道）",
            CredentialKinds.Subscription,
            new CredentialScope { AllChannels = true, AllTags = true }
        );

        int written = WriteHistory(path);
        string link =
            $"{StationUrl.TrimEnd('/')}/subscribe#token={Uri.EscapeDataString(subscription.Token)}";
        string linkFile = Path.GetFullPath(SubscriptionLinkFile);
        Directory.CreateDirectory(Path.GetDirectoryName(linkFile)!);
        File.WriteAllText(linkFile, link + Environment.NewLine);

        Console.WriteLine($"已重建数据库：{path}");
        Console.WriteLine(
            $"频道 {Channels.Length} 个、标签 {Tags.Length} 个、历史消息 {written} 条"
        );
        Console.WriteLine($"订阅链接（已写入 {linkFile}）：");
        Console.WriteLine(link);
        Console.WriteLine(
            "注意：旧数据库中的订阅已失效，请在桌面客户端中用上面的链接重新添加订阅。"
        );
        return 0;
    }

    /// <summary>
    /// 以开发发送令牌每隔 5 秒发送一轮全部示例消息，共 10 轮。
    /// </summary>
    /// <returns>进程退出码；任一消息发送失败时为 1。</returns>
    public static async Task<int> SendSamplesAsync()
    {
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        using var client = new MessageBoxClient(
            new MessageBoxClientOptions
            {
                StationAddress = new Uri(StationUrl),
                ApiToken = PublisherToken,
            }
        );
        int failures = 0;
        string? firstMessageId = null;
        MessageEnvelope? lastMessage = null;
        try
        {
            for (int round = 1; round <= SendRounds; round++)
            {
                IReadOnlyList<MessageSample> samples = MessageSamples.Create(DateTimeOffset.Now);
                for (int index = 0; index < samples.Count; index++)
                {
                    MessageSample sample = samples[index];
                    PublishMessageRequest request = CreateRequest(sample, index);
                    try
                    {
                        PublishMessageResult result = await client.PublishAsync(
                            request.ChannelId,
                            MessageContent.Create(
                                request.ContentType,
                                request.Content,
                                request.Tags
                            ),
                            cancellationToken: cancellation.Token
                        );
                        firstMessageId ??= result.Message.Id;
                        lastMessage = result.Message;
                        Console.WriteLine(
                            $"[{round}/{SendRounds}] #{request.ChannelId} {sample.Name} → {result.Message.Id}"
                        );
                    }
                    catch (Exception exception)
                        when (exception
                                is MessageBoxApiException
                                    or HttpRequestException
                                    or TimeoutException
                        )
                    {
                        failures++;
                        Console.Error.WriteLine(
                            $"[{round}/{SendRounds}] {sample.Name} 发送失败：{exception.Message}"
                        );
                    }
                }

                if (round < SendRounds)
                {
                    await Task.Delay(SendInterval, cancellation.Token);
                }
            }

            if (!cancellation.IsCancellationRequested && lastMessage is not null)
            {
                try
                {
                    MessageEnvelope updated = await client.UpdateAsync(
                        lastMessage.Id,
                        MessageContent.Markdown(
                            "task send 更新演示：此消息已成功更新。",
                            [.. lastMessage.Tags]
                        ),
                        lastMessage.Revision,
                        cancellation.Token
                    );
                    Console.WriteLine($"更新演示：{updated.Id} → 修订 {updated.Revision}");
                }
                catch (Exception exception)
                    when (exception
                            is MessageBoxApiException
                                or HttpRequestException
                                or TimeoutException
                    )
                {
                    failures++;
                    Console.Error.WriteLine($"更新演示失败：{exception.Message}");
                }
            }

            if (!cancellation.IsCancellationRequested && firstMessageId is not null)
            {
                try
                {
                    await client.DeleteAsync(firstMessageId, cancellation.Token);
                    Console.WriteLine($"删除演示：{firstMessageId}");
                }
                catch (Exception exception)
                    when (exception
                            is MessageBoxApiException
                                or HttpRequestException
                                or TimeoutException
                    )
                {
                    failures++;
                    Console.Error.WriteLine($"删除演示失败：{exception.Message}");
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Console.WriteLine("已取消。");
        }

        return failures == 0 ? 0 : 1;
    }

    /// <summary>
    /// 把示例消息转换为指定投递目标的发送请求。
    /// </summary>
    /// <param name="sample">示例消息。</param>
    /// <param name="index">示例序号，用于循环选择频道与标签。</param>
    /// <returns>发送请求。</returns>
    private static PublishMessageRequest CreateRequest(MessageSample sample, int index)
    {
        (string channel, string[] tags) = Targets[index % Targets.Length];
        return new PublishMessageRequest
        {
            ChannelId = channel,
            ContentType = sample.Content.ContentType,
            Content = sample.Content.Content,
            Tags = tags,
        };
    }

    /// <summary>
    /// 以过去几天的时间戳写入若干轮示例消息作为历史数据。
    /// </summary>
    /// <param name="databasePath">数据库路径。</param>
    /// <returns>写入的消息数。</returns>
    private static int WriteHistory(string databasePath)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new SettableTimeProvider(now);
        var messages = new MessageStore(databasePath, clock);
        int written = 0;
        for (int round = 0; round < HistoryRounds; round++)
        {
            IReadOnlyList<MessageSample> samples = MessageSamples.Create(now);
            for (int index = 0; index < samples.Count; index++)
            {
                clock.UtcNow = now.AddDays(round - HistoryRounds).AddMinutes(index * 7);
                messages.Publish(CreateRequest(samples[index], index), "bootstrap-publisher");
                written++;
            }
        }

        return written;
    }

    /// <summary>
    /// 检查开发消息站是否正在运行，避免在服务占用数据库时删除文件。
    /// </summary>
    /// <returns>健康检查成功时为 true。</returns>
    private static bool IsStationRunning()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
        try
        {
            return http.GetAsync($"{StationUrl.TrimEnd('/')}/health")
                .GetAwaiter()
                .GetResult()
                .IsSuccessStatusCode;
        }
        catch (Exception exception)
            when (exception is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// 可手动设置当前时间的时间提供程序，用于写入带历史时间戳的消息。
    /// </summary>
    /// <param name="start">初始时间。</param>
    private sealed class SettableTimeProvider(DateTimeOffset start) : TimeProvider
    {
        /// <summary>
        /// 获取或设置当前 UTC 时间。
        /// </summary>
        public DateTimeOffset UtcNow { get; set; } = start;

        /// <summary>
        /// 返回手动设置的当前时间。
        /// </summary>
        /// <returns>当前 UTC 时间。</returns>
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
