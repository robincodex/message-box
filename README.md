# 消息盒子

自托管的消息推送系统：业务系统通过 HTTP 把 Markdown 或卡片消息发到**消息站**，
Windows **桌面客户端**订阅后实时接收并弹出系统通知。基于 .NET 10 和 SQLite。

![消息盒子](image.png)

## 部署消息站

用 Docker 部署（amd64/arm64）：

```bash
docker run -d --name messagebox -p 127.0.0.1:5000:8080 \
  -v messagebox-data:/data \
  -e MESSAGEBOX_ADMIN_TOKEN=<管理员令牌> -e MESSAGEBOX_API_TOKEN=<发送令牌> \
  ghcr.io/robincodex/message-box-server:latest
```

也可以从 [Releases](https://github.com/robincodex/message-box/releases) 下载 Windows 单文件版 `MessageBox.Server-*-win-x64.zip`，
设置同样的环境变量后运行。生产环境需放在 HTTPS 反向代理之后，并转发 WebSocket。

部署后打开 `https://消息站地址/admin`，用管理员令牌登录，设置消息站名称和 logo，
创建频道与标签，再签发凭据：「发送」凭据给业务系统，「订阅」凭据生成订阅链接给客户端。

发送一条消息：

```bash
curl https://消息站地址/v1/messages \
  -H "Authorization: Bearer <发送令牌>" -H "Content-Type: application/json" \
  -d '{"channelId":"general","contentType":"markdown","content":"# 构建完成","tags":[]}'
```

- 部署、配置项与反向代理：[docs/deployment.md](docs/deployment.md)
- 接口：[docs/protocol.md](docs/protocol.md)
- Markdown 规则与卡片 JSON：[docs/message-format.md](docs/message-format.md)

### .NET 客户端库

.NET 程序可以用 NuGet 包 [`RobinCode.MessageBox.Client`](docs/client-library.md) 发送消息，
它内置重试，并提供 Markdown 和卡片构建器；需要依赖注入时再安装 `RobinCode.MessageBox.Client.Extensions.DependencyInjection`。

```csharp
using var client = new MessageBoxClient(new MessageBoxClientOptions
{
    StationAddress = new Uri("https://消息站地址"),
    ApiToken = "<发送令牌>",
});
await client.PublishAsync("general", new MarkdownMessageBuilder().Heading("构建完成").Build());
```

## 桌面客户端

从 [Releases](https://github.com/robincodex/message-box/releases) 下载 `MessageBox.Desktop-*-win-x64.zip`，
解压后运行 `MessageBox.Desktop.exe`，点击「添加订阅」并粘贴订阅链接即可。

- 类 Discord 布局：左侧订阅和频道，右侧消息列表按内容调整行高，可按频道和标签筛选。停在底部时自动跟随新消息，向上翻阅时不会被拉回底部。
- 打开具体频道时，底部标签菜单只显示该频道支持的标签；订阅允许无标签消息时也会显示「未分类」。
- 实时推送，断线自动重连并补发；多个订阅收到同一消息时自动去重。
- 选中具体频道后，点击右上角「通知」可独立开启系统通知并选择标签；点击实时通知可定位到对应消息。
- 主窗口失焦、最小化或隐藏到托盘时才弹出消息通知；在前台时只更新消息列表。
- 新频道默认关闭通知。升级时，原订阅的通知开关和标签会复制到当时已有的频道，不影响之后新增的频道。
- 关闭窗口最小化到托盘，支持开机启动、主题、语言、字体字号等设置。

本地数据位于 `%LOCALAPPDATA%\MessageBox\client.db`，订阅令牌用 DPAPI 加密，消息默认保留 90 天。

## 预览器

`MessageBox.Previewer-*-win-x64.zip` 是消息格式预览器：编辑 Markdown 或卡片 JSON 时实时预览渲染效果，
并可直接发送到消息站，用于调试消息模板。

预览器和桌面端渲染一致，支持 APNG 动画：Markdown 的 `![](https://…/anim.png)` 或卡片的 `image` 模块引用 APNG 地址即可自动播放，
可在「载入示例模板」中选择「动画图片（APNG）」查看效果。动画最多 1024 帧、解码后不超过 64 MiB，超出时按静态 PNG 显示；GIF 暂不支持。

## 开发

需要 .NET 10 SDK、[Task](https://taskfile.dev/) 和 CSharpier；桌面端 AOT 发布还需要 Visual Studio C++ 桌面开发工具。

```powershell
task db         # 重建开发数据库（需先停止消息站），打印订阅链接
task server     # 启动开发消息站 http://localhost:5278/admin
task desktop    # 启动桌面客户端，用打印的链接添加订阅
task send       # 每 5 秒发送一轮示例消息
task previewer  # 启动预览器
task pack       # 打包客户端库到 artifacts\nuget
task verify     # 格式检查 + 构建 + 测试，提交前执行
```

开发环境的管理员令牌为 `messagebox-dev-admin`，发送令牌为 `messagebox-dev-publisher`，
仅在 `Development` 环境加载，不要用于公网部署。

**发版**：修改 Server、Desktop、Previewer 的 csproj 中的 `<Version>` 并推送到 master，
GitHub Actions 会创建对应的 `server-v*`、`desktop-v*`、`previewer-v*` Release 并上传 Windows 产物，
消息站同时推送 Docker 镜像到 GHCR；该版本已发布过则跳过。
修改 `src/ClientPackages.props` 的 `<Version>` 则发布客户端库到 nuget.org 并创建 `client-v*` Release。
