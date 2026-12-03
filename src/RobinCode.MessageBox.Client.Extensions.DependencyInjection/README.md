# RobinCode.MessageBox.Client.Extensions.DependencyInjection

把 [RobinCode.MessageBox.Client](https://www.nuget.org/packages/RobinCode.MessageBox.Client)
注册到 `Microsoft.Extensions.DependencyInjection`，连接由 `IHttpClientFactory` 管理。

```csharp
using RobinCode.MessageBox.Client;

builder.Services.AddMessageBoxClient(options =>
{
    options.StationAddress = new Uri(builder.Configuration["MessageBox:Address"]!);
    options.ApiToken = builder.Configuration["MessageBox:ApiToken"]!;
});
```

之后直接注入 `MessageBoxClient`：

```csharp
public sealed class DeployNotifier(MessageBoxClient messageBox)
{
    public Task NotifyAsync(string service) =>
        messageBox.PublishAsync("builds", MessageContent.Markdown($"{service} 部署完成", "ops"));
}
```

`AddMessageBoxClient` 返回 `IHttpClientBuilder`，可继续添加消息处理器或替换主处理器。
客户端自带重试，不需要再叠加重试处理器。消息构建与异常说明见客户端包的文档。
