# RobinCode.MessageBox.Client

向[消息盒子](https://github.com/robincodex/message-box)消息站发送消息的 .NET 客户端：

- 发布、更新、删除消息，自动重试网络错误、超时以及 408/429/502/503/504 响应；
- 用 `MarkdownMessageBuilder` 和 `CardMessageBuilder` 构建消息，发送前按消息站规则在本地校验；
- 支持 .NET 8 与 .NET 10，兼容裁剪和 Native AOT。

需要依赖注入时，安装 `RobinCode.MessageBox.Client.Extensions.DependencyInjection`。

## 发送消息

发送凭据（API 密钥）在消息站管理页的“API 密钥”中签发，需要授权目标频道和标签。

```csharp
using RobinCode.MessageBox.Client;

using var client = new MessageBoxClient(new MessageBoxClientOptions
{
    StationAddress = new Uri("https://station.example"),
    ApiToken = "<发送凭据>",
});

MessageContent content = new MarkdownMessageBuilder()
    .Heading("部署完成")
    .Paragraph($"{MarkdownSyntax.Bold("服务")}：{MarkdownSyntax.Code("api")}")
    .TaskList(("数据库迁移", true), ("通知相关人员", false))
    .WithTags("ops")
    .Build();

PublishMessageResult result = await client.PublishAsync("builds", content);
Console.WriteLine($"{result.Message.Id}，修订 {result.Message.Revision}");
```

`MessageBoxClient` 是线程安全的，应在应用内复用。不带标签的消息属于“未分类”，发送凭据需要
`uncategorized` 标签权限。

### 卡片消息

```csharp
using RobinCode.MessageBox.Client.Cards;

MessageContent card = new CardMessageBuilder()
    .AddCard(card => card
        .Theme(CardTheme.Success)
        .Header("构建成功 #1024")
        .Section(
            CardElements.Markdown("分支 **main** 已通过全部测试。"),
            CardElements.LinkButton("查看日志", "https://ci.example/1024"))
        .Fields(3, "**提交**\na1b2c3d", "**作者**\nrobin", "**耗时**\n2m 41s")
        .Divider()
        .Context(CardElements.Plain("CI · 自动构建")))
    .WithTags("build")
    .Build();
```

已有的 Markdown 文本或卡片 JSON 可以用 `MessageContent.Markdown(...)`、`MessageContent.Card(...)`
直接创建。文本来自外部输入时，用 `MarkdownSyntax.Escape` 转义后再拼入 Markdown。

## 更新与删除

```csharp
MessageEnvelope updated = await client.UpdateAsync(
    result.Message.Id,
    MessageContent.Markdown("部署已回滚", "ops"),
    expectedRevision: result.Message.Revision);

await client.DeleteAsync(updated.Id);
```

更新会替换正文、格式和标签，频道不变。传入 `expectedRevision` 时，消息已被其他人修改会抛出
`MessageBoxRevisionConflictException`，其 `CurrentRevision` 为消息站上的当前修订号。

注意：更新请求可能已在消息站生效但响应因网络中断丢失，客户端重试时会因修订号已变化而收到冲突。
此时可重新读取消息，确认内容是否已是本次提交的版本。删除重复执行时视为成功。

## 重试与幂等

- `PublishAsync` 未指定幂等键时自动生成，同一次调用的所有重试复用该键，消息不会重复发布；
  需要跨进程重试时请自行传入稳定的幂等键（最长 128 个字符）。
- 默认最多重试 3 次，指数退避从 0.5 秒开始、单次不超过 30 秒；响应带 `Retry-After` 时按其等待，
  超过上限则直接抛出异常。可通过 `MessageBoxClientOptions.Retry` 调整，`MaxRetries = 0` 关闭重试。
- `Timeout` 是单次尝试的超时（默认 30 秒），超时且重试耗尽时抛出 `TimeoutException`。

## 异常

| 异常 | 场景 |
| --- | --- |
| `MessageValidationException` | 构建或创建内容时校验失败，`Code` 与消息站错误码一致 |
| `MessageBoxApiException` | 消息站拒绝请求，包含 `StatusCode`、`Code` 与说明 |
| `MessageBoxRevisionConflictException` | 更新时修订号冲突 |
| `HttpRequestException` / `TimeoutException` | 重试后仍无法连接或超时 |

协议细节见[消息站协议](https://github.com/robincodex/message-box/blob/master/docs/protocol.md)和
[消息格式](https://github.com/robincodex/message-box/blob/master/docs/message-format.md)。
