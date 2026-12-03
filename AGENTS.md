# AGENTS.md

消息盒子：ASP.NET Core 消息站 + MewUI Windows 桌面客户端，.NET 10，SQLite（Dapper.AOT）。

## 结构

| 路径 | 说明 |
| --- | --- |
| `src/RobinCode.MessageBox.Client` | 独立 NuGet 发送端库（net8.0;net10.0）：`MessageBoxClient`、Markdown/卡片构建器、卡片模型与解析、内容校验、协议契约 |
| `src/RobinCode.MessageBox.Client.Extensions.DependencyInjection` | `AddMessageBoxClient` 依赖注入扩展包 |
| `src/MessageBox.Core` | 引用客户端库；消息站与客户端存储、`StationClient`、通知规则、示例消息；服务端和客户端共用 |
| `src/MessageBox.Server` | 消息站：HTTP API、WebSocket 推送、内置管理网页（`AdminPage.cs`） |
| `src/MessageBox.Rendering` | Markdown 与卡片的 MewUI 渲染，桌面端和预览器共用 |
| `src/MessageBox.Desktop` | Windows 桌面客户端（Native AOT）：订阅、同步、托盘、系统通知、设置 |
| `src/MessageBox.Previewer` | 消息格式预览器 |
| `tools/MessageBox.DevTools` | `task db` / `task send` 的开发数据工具 |
| `tests/MessageBox.Core.Tests` | Core 测试 |
| `tests/RobinCode.MessageBox.Client.Tests` | 客户端库测试 |
| `docs/` | 协议、消息格式、部署、客户端库文档 |

## 命令

```powershell
task verify            # 格式检查 + 构建 + 测试
task server            # 开发消息站 http://localhost:5278/admin
task desktop           # 桌面客户端
task db; task send     # 重建开发数据 / 定时发送示例消息
task pack              # 打包客户端库到 artifacts\nuget
dotnet test MessageBox.slnx -c Release
csharpier format .
```

桌面端 AOT 发布需要 VS C++ 桌面开发工具；若找不到 `vswhere`，先把
`C:\Program Files (x86)\Microsoft Visual Studio\Installer` 加入 PATH：

```powershell
dotnet publish src\MessageBox.Desktop\MessageBox.Desktop.csproj -c Release -r win-x64 -o artifacts\desktop
```

Dapper 的裁剪警告是已知的（实际使用 Dapper.AOT 拦截器）；新增代码不应引入新的 AOT/裁剪警告。

## 约定

- 所有 C# 成员（包括私有成员）都写中文 XML 文档注释；面向用户的文本使用中文。
- 用 CSharpier 格式化，提交前 `csharpier check .` 必须通过。
- 构建保持 0 警告。
- 桌面端界面文本使用 `L.T("中文", "English")`；语言在启动时确定，切换后重启生效。
  程序启用了 InvariantGlobalization，不要依赖 `CultureInfo.CurrentUICulture`。
- 桌面端字号用 `ThemedFontSize(...)`（MessageBox.Rendering），不要写死数值或用一次性的 `FontSize(ThemeFontSize)`，
  否则运行时修改字号不会生效；运行时替换字体由 `ThemeFonts.Apply` 完成。
- Debug 构建关闭主界面直接退出，不驻留托盘。
- 桌面端只支持 Windows；Win32 调用使用 `LibraryImport`，保持 AOT 兼容，JSON 使用源生成上下文。
- MewUI 使用 fluent C# 标记，不使用 XAML；`OnBuild` 中的代码可能被重复执行。
- 服务端行为变更要同步更新 `docs/protocol.md`；消息格式变更同步更新 `docs/message-format.md`。
- 客户端库是公开 NuGet 包：命名空间 `RobinCode.MessageBox.Client*`，不能引用 Core 等内部项目
  （该命名空间内 `MessageBox` 会解析为 `RobinCode.MessageBox`）；公开 API 变更同步更新包内 README 与 `docs/client-library.md`。
- 发版：修改 Server、Desktop、Previewer 的 csproj 中的 `<Version>` 并推送到 master，
  `.github/workflows` 会创建 `server-v*`、`desktop-v*`、`previewer-v*` Release 并上传 Windows 产物；
  Server 同时推送 Docker 镜像到 GHCR。版本已有 Release 时跳过。
  客户端库两个包共用 `src/ClientPackages.props` 中的 `<Version>`，变更后由 `release-nuget.yml`
  通过 NuGet 受信任发布推送到 nuget.org 并创建 `client-v*` Release。
- Taskfile 中的 Windows 路径加双引号。

## 安全

- 消息正文按不可信内容处理：Markdown 不执行原始 HTML，只加载 http/https 图片，链接交给系统浏览器。
- 令牌不写日志、不进提交；消息站只保存令牌哈希，桌面端用 DPAPI 加密保存订阅令牌。
- `appsettings.Development.json` 中的令牌只是公开的开发占位值。

## 提交

- 按功能阶段分别提交，提交说明使用简短中文，只暂存相关文件。
- 不提交 `artifacts/`、数据库文件和本地发布产物。
