# 消息盒子

ASP.NET Core 消息站与 MewUI Windows 桌面客户端，使用 .NET 10 和 SQLite。

## 开发

安装 .NET 10 SDK、[Task](https://taskfile.dev/) 和 CSharpier。
在仓库根目录执行：

```powershell
task server
task desktop
task verify
```

`task` 可列出所有命令，`task server:watch` 启用服务端热重载。

| 命令 | 说明 |
| --- | --- |
| `task db` | 删除并重建开发数据库，写入频道（general/builds/alerts）、标签、全范围订阅凭据和 18 条历史消息；订阅链接打印在终端并写入 `artifacts\dev-subscription.txt`。需先停止消息站；重建后旧订阅失效，需要在桌面端重新添加 |
| `task send` | 每 5 秒向消息站发送一轮全部示例消息（Markdown 与各类卡片），共 10 轮 |
| `task previewer` | 启动消息格式预览器：编辑 Markdown 或卡片 JSON、实时预览，并可直接发送 |

常用流程：`task db` → `task server` → 桌面端用打印的链接添加订阅 → `task send`。
也可以直接在 IDE 中启动消息站的 `http` 配置，无须手动设置环境变量。

开发管理页：<http://localhost:5278/admin>

| 配置 | 仅限本地开发的默认值 |
| --- | --- |
| 管理员令牌 | `messagebox-dev-admin` |
| 发布 API 令牌 | `messagebox-dev-publisher` |
| 数据库 | 消息站项目下的 `artifacts\messagebox-dev.db` |

上述值是公开的开发占位值，不是部署凭据，只在 `Development` 环境加载。
生产环境必须自行设置 `MessageBox:AdminToken` 与 `MessageBox:ApiToken`。
`MESSAGEBOX_ADMIN_TOKEN`、`MESSAGEBOX_API_TOKEN`、`MESSAGEBOX_DB_PATH`
可覆盖对应配置；相对数据库路径以消息站内容根目录为基准。
不要将使用开发默认令牌的消息站暴露到公网。

## 发布消息

消息格式（Markdown 安全规则与卡片 JSON）见 [docs/message-format.md](docs/message-format.md)。

```powershell
$body = @{
    channelId = 'general'
    contentType = 'markdown'
    content = '# 构建完成'
    tags = @()
} | ConvertTo-Json
Invoke-RestMethod http://localhost:5278/v1/messages -Method Post `
    -Headers @{ Authorization = 'Bearer messagebox-dev-publisher' } `
    -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($body))
```

## 订阅与桌面客户端

1. 在管理页维护频道、标签，并签发用途为「订阅」的凭据。
2. 复制签发后仅显示一次的订阅链接，在桌面客户端点击「添加订阅」。
3. 预览授权频道和标签，确认本地订阅名称后添加。

链接格式为 `https://消息站地址/subscribe#token=订阅令牌`，令牌放在 URI
片段中，不会随打开说明页的普通 HTTP 请求发送；它仍是访问凭据，请勿公开分享。
支持反向代理路径前缀；代理需要把此前缀下的 HTTP 和 WebSocket 请求一起转发。
管理网页目前部署在站点根路径。除本机调试外应使用 HTTPS。
发布凭据不能用于订阅。

当前 Windows 客户端使用 MewUI / Markdown 0.22.1，提供：

- 类 Discord 的两栏布局：左侧订阅和频道导航，右侧消息区；总览去重、底部「频道筛选」「标签筛选」下拉按钮（菜单以 ✓ 标记启用项，末尾为全选和反选）及可变高度虚拟消息列表；消息宽度随列表自适应、不出现水平滚动，未停在底部时右下角显示“回到最新消息”按钮。
- 无边框自定义标题栏：主窗口与对话框隐藏系统标题栏，由应用绘制标题和最小化、最大化/还原、关闭按钮，仍保留原生阴影、圆角、边缘缩放、拖动、双击最大化与贴靠。
- 消息按时间正序排列，最新消息在底部；停留在底部时新消息自动滚入，向上翻阅时新消息到达不打断阅读位置。
- Markdown 与卡片消息渲染，远程图片按限制加载，链接由系统浏览器打开。
- 首次同步授权范围内最近 100 条；之后按持久化游标补发，每批最多 100 条。
- 独立订阅连接、暂时断线自动重试；订阅撤销后停止同步但保留已下载消息。
- 系统通知：添加订阅时或之后通过标题栏「🔔 通知」开启，可按标签选择（默认关闭）。
  只通知实时到达的消息；首次同步不通知，断线补发合并为一条汇总通知，
  同一条消息被多个订阅收到时只通知一次。点击通知打开对应频道并定位到消息。
- 托盘：关闭窗口默认最小化到托盘（可在设置中改为直接退出），托盘菜单可显示主界面或退出；
  再次启动程序会激活已运行的实例。Debug 构建（如 `task desktop`）关闭主界面时总是直接退出，便于反复调试。
- 设置（左下角 ⚙）：主题（跟随系统/浅色/深色）、界面语言（跟随系统/中文/English）、
  字体与字号、关闭行为、本地缓存保留天数、开机启动及开机启动时是否显示主界面。
  字体列表来自本机已安装字体，可输入关键字快速筛选；选择字体或字号后立即预览，取消则恢复。
  语言在重启后生效，其余立即生效。

本地数据保存在 `%LOCALAPPDATA%\MessageBox\client.db`。
订阅令牌使用 Windows DPAPI 绑定当前用户加密；消息正文不加密。
本地缓存按接收时间默认保留 90 天，启动时及修改设置后清理；与消息站的保留期相互独立。
Markdown 不启用原始 HTML，只加载 http/https 远程图片（单张不超过 10 MiB），APNG 动画会自动播放。
远程图片（含 APNG）以内容 SHA1 为键缓存在本地 SQLite 中，时长按 HTTP 响应头（`Cache-Control`、`Expires`）确定，
缺省 1 天、最长 7 天；消息被清理时同步删除只被这些消息引用的图片。
开机启动写入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`，以 `--background` 参数启动。

接口细节见 [docs/protocol.md](docs/protocol.md)，部署见 [docs/deployment.md](docs/deployment.md)。

## 版本发布

修改 `MessageBox.Server`、`MessageBox.Desktop`、`MessageBox.Previewer` 的 csproj 中的 `<Version>`
并推送到 master，GitHub Actions 会自动发布：

| 工作流 | 产物 |
| --- | --- |
| `release-server.yml` | Release `server-v<版本>`：Windows 自包含单文件消息站 |
| `docker-server.yml` | 镜像 `ghcr.io/robincodex/message-box-server:<版本>` 与 `latest`（amd64/arm64） |
| `release-desktop.yml` | Release `desktop-v<版本>`：Native AOT 桌面客户端 |
| `release-previewer.yml` | Release `previewer-v<版本>`：Native AOT 预览器 |

对应版本的 Release 或镜像已存在时跳过；也可以在 Actions 页面手动运行。

## Windows Native AOT 发布

需要 Visual Studio C++ 桌面开发工具与 Windows SDK。在仓库根目录执行：

```powershell
dotnet publish src\MessageBox.Desktop\MessageBox.Desktop.csproj -c Release -r win-x64 -o artifacts\desktop
```

发布目录中的 `MessageBox.Desktop.exe` 可直接运行。首次同步、实时推送、
多订阅去重、离线补发、缓存重开与 DPAPI 已使用相同 Core 代码的原生验收程序验证；
桌面窗口启动、单实例激活、关闭到托盘和开启通知后的实时接收已验证进程行为，
通知气泡的显示与点击定位、设置窗口、订阅弹窗交互和虚拟列表滚动仍需人工验收。
