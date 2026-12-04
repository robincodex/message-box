---
name: message-box-dev
description: 消息盒子（ASP.NET Core 消息站 + MewUI 0.22.1 Native AOT Windows 桌面客户端）的开发流程、验证方法与已知陷阱。在本仓库新增功能、修复界面问题、修改存储/协议或提交前使用。
---

# 消息盒子开发指南

基础结构、命令与编码约定见 [AGENTS.md](AGENTS.md)，使用说明见 [README.md](README.md)。
本文件补充“怎么做”：迭代流程、验证手段，以及开发过程中踩过的坑。

## 迭代流程

1. 读相关代码与 `docs/`，需求不清时先向用户确认（始终用中文沟通）。
2. 按层修改：`MessageBox.Core`（契约、存储、校验）→ `MessageBox.Server`（API、管理页）
   → `MessageBox.Rendering` / `MessageBox.Desktop`（界面）。
3. Core 行为变更在 `tests/MessageBox.Core.Tests` 增加针对性测试（不追求覆盖率）。
4. 验证：`csharpier format .` → 构建 0 警告 → `dotnet test MessageBox.slnx -c Release` → 实际运行验证交互。
5. 同步文档：协议改 `docs/protocol.md`，消息格式改 `docs/message-format.md`，用户可见功能改 `README.md`。
6. 每个可独立验证的阶段单独提交：简短中文说明，只暂存相关文件，不加 AI 署名或 Co-authored-by。

## 开发环境

| 项 | 值 |
| --- | --- |
| 管理页 | <http://localhost:5278/admin>，请求头 `X-Admin-Token: messagebox-dev-admin` |
| 发布 | `POST /v1/messages`，`Authorization: Bearer messagebox-dev-publisher` |
| 服务端数据库 | `src\MessageBox.Server\artifacts\messagebox-dev.db`（相对 ContentRoot） |
| 客户端数据库 | `%LOCALAPPDATA%\MessageBox\client.db` |
| 开发订阅链接 | `task db` 后写入 `artifacts\dev-subscription.txt` |

常用流程：`task db`（需先停服务端）→ `task server` → 桌面端添加订阅 → `task send`。

发布消息时 `contentType` 只能是 `markdown` 或 `card`，且 `tags` 必须显式传（可为 `[]`）。
签发凭据时必须显式传 `channelIds: []`、`tagIds: []`。

## 验证技巧

### 不要打断用户正在运行的进程

用户的 `task server` 会锁住 `src\MessageBox.Server\bin\Debug`，导致全量构建出现 MSB3026/MSB3061 警告。
不要停用户的进程，改为构建到临时目录并在独立端口验证：

```powershell
dotnet build src\MessageBox.Server -c Debug -o $env:TEMP\mbx-verify
# 在 async shell 中启动（结束后用 stop_powershell 停止，并删除临时目录）
$env:ASPNETCORE_ENVIRONMENT='Development'; $env:ASPNETCORE_URLS='http://localhost:5299'
$env:MESSAGEBOX_DB_PATH="$env:TEMP\mbx-verify\verify.db"
Set-Location src\MessageBox.Server; dotnet $env:TEMP\mbx-verify\MessageBox.Server.dll
```

桌面端只改桌面代码时，可单独构建 `src\MessageBox.Desktop`。

### 管理网页

- 用浏览器工具打开页面并截图检查暗色主题效果。
- 浏览器自动化处理 `confirm` 对话框时可能中断随后的 `fetch`（`net::ERR_ABORTED`），
  要用 API 或刷新页面确认真实结果，不要据此判定功能失败。
- 后端结果可直接用 Python `sqlite3` 查询验证数据库，例如确认软删除标记。

### 桌面客户端

- 启动：`Start-Process dotnet -ArgumentList 'run','--project','src\MessageBox.Desktop','--no-build'`。
- Computer Use 能截到 Direct2D 窗口，但窗口最大化时截不到；截图会强制整窗重绘，
  **无法复现局部重绘类问题**，这类问题需要用户人工确认。
- 系统缩放 125%：截图和坐标都是物理像素；坐标点击前先截图。弹出菜单是独立窗口，截不到也收不到按键。
- 必要时可临时加入环境变量 `MB_SELFTEST` 控制的自检代码（`Task.Run` + `Post` 到 UI 线程，结果写文件），用完务必删除。
- AOT 发布验证（只允许出现已知的 Dapper 警告）：

```powershell
$env:PATH += ';C:\Program Files (x86)\Microsoft Visual Studio\Installer'
dotnet publish src\MessageBox.Desktop\MessageBox.Desktop.csproj -c Release -r win-x64 -o $env:TEMP\mb_aot -p:TrimmerSingleWarn=false
```

## MewUI 0.22.1 要点与陷阱

查 API：包内没有 XML 文档，用 file-based 脚本（`#:package System.Reflection.MetadataLoadContext@10.0.0`）
反射 `~\.nuget\packages\aprillz.mewui.core\0.22.1\lib\net10.0\Aprillz.MewUI.dll`，
或 `dnx -y ilspycmd -t <类型全名> <dll>` 反编译。不要凭印象调用 API。

- **AOT 与 Dapper**：MewUI 绑定生成器与 Dapper.AOT 拦截器冲突（CS1729）。所有 Dapper 查询放在 Core；
  引用 Dapper.AOT 的 MewUI 项目加 `ExcludeAssets="analyzers"`；映射 DTO 必须是程序集级 `internal`，
  嵌套私有类型会退回反射并在 AOT 下抛 `PlatformNotSupportedException`。
- **重绘**：保留模式只重绘脏区。根容器用 `ThemedSurface`；元素显隐变化后若出现“显示不完整、悬停才恢复”，
  调用 `InvalidateVisual()` 并 `Post` 到下一轮再调用一次（见 `MainWindow.SetSubscriptionSelected`）。
- **主题**：颜色用 `.WithTheme((theme, el) => ...)` 取 Palette，不写死；`DockPanel` 等不能设背景，需外包 `Border`。
- **字体**：字号用 `ThemedFontSize(...)`；运行时改字体/字号由 `ThemeFonts.Apply`（`UnsafeAccessor`）完成。
- **面板**：`Panel.Children` 只读，动态内容用 `panel.Clear()` / `panel.Add()`。`OnBuild` 可能重复执行，
  字段控件在其中重建，不要重复注册事件。
- **类型**：`UIElement` 没有 Margin/对齐扩展，需声明为 `FrameworkElement`；`.Bind(..., (bool v) => v)` 的 lambda 参数要写类型。
- **列表**：可变高度列表删除已实现行或在底部换成更短列表会越界崩溃，只做末尾追加的增量更新。
  ListBox 没有滚动事件也不能直接设偏移，用 `MessageListBox`（派生类访问 `_scrollViewer.ScrollBy`）
  加 `DispatcherTimer` 轮询；判断“在底部”要求最后一项底边可见，仅部分可见不算。
- **标题栏**：用 `ExtendClientAreaTitleBarHeight`，不用 `Borderless`。标题栏中命中 Panel 的位置才可拖动，
  留白用 Panel 的 `Padding`，文字设 `IsHitTestVisible(false)`；最小化/最大化/关闭按钮需自绘（见 `WindowChrome`）。
- **菜单**：`MenuItem` 无勾选状态，用文本前缀 `"✓  "` 表示；`SplitButton` 下拉固定在下方，空间不足自动翻转。
- **托盘与通知**：MewUI 无托盘 API，用 `Shell_NotifyIcon` + 隐藏消息窗口（`TrayIcon`），通知用 NIF_INFO 气泡。
- **全球化**：启用 InvariantGlobalization，界面语言用 P/Invoke 判断，文本用 `L.T(zh, en)`。
- **图片与动画**：内置解码只有 PNG/JPEG/BMP/ICO，输出未预乘 BGRA。APNG 由 Core 的 `ApngParser`/`ApngCompositor`
  拆帧合成，`ApngImageSource`（内含 `WriteableBitmap`，弱引用订阅者）配合共享计时器 `ApngPlayer` 播放；
  `Image` 会订阅 `INotifyImageChanged`，Markdown 内联图片不会，需由每个视图独立的解析器订阅 `InvalidateVisual`。
  Computer Use 截不到预览器窗口时，用 file-based 脚本 `#:project` 引用 Rendering 并反射调用 `Advance` 验证。
- **WrapPanel 临界宽度**：可变高度列表测量时宽度未取整、排列时按像素取整，`WrapPanel` 在临界宽度下会多换一行而与下方元素重叠；
  卡片图片组改用 `UniformTilePanel`（测量时确定列数，排列沿用）。
- **图片缓存**：`RemoteImageLoader(IImageCache?)` 先查 `ClientStore` 的持久缓存（`client_image_blobs` 以内容 SHA1 去重，
  `client_image_urls` 记地址映射与过期时间，`client_message_images` 记消息引用）。时长由 `ImageCachePolicy` 按
  `Cache-Control`/`Expires` 计算，缺省 1 天、最长 7 天。`DeleteExpired` 删除消息时只清理无其他引用的图片。
  `RemoteImageLoader.ClearCacheAsync` 清空内存缓存与 `IImageCache.Clear`（保留消息站 logo，随后尽力 `VACUUM`）。
  Dapper 会把 `byte[]` 参数当列表展开（row value misused），BLOB 写入需用原生 `SqliteCommand`。

## 服务端与管理页要点

- `AdminPage.cs` 是 C# 原始字符串（无 `$`，JS 模板字符串 `${}` 可直接用），不带 BOM、CRLF。
  服务端数据一律经 `textContent` 渲染，禁止 `innerHTML` 拼接。
- 频道与标签是**标记删除**（`deleted_at_unix_ms`）：所有目录查询要排除已删除项；删除时物理移除
  `channel_tags`、`credential_channels`/`credential_tags` 关系；同一标识重新保存即恢复，但不恢复旧授权。
  旧库通过构造函数中的 `EnsureSoftDeleteColumn` 自动补列——新增列时沿用此迁移模式。
- 已知限制：“全部频道”订阅仍会同步已删除频道的历史消息。

## 工具与编码陷阱

- `Stop-Process` 必须写字面 `-Id 1234`，变量传参会被拦截；临时服务优先用 async shell + `stop_powershell`。
- 不要停止用户自己启动的服务端或客户端进程。
- PowerShell here-string 是 LF，在 CRLF 文件中做多行替换会失败，改用 edit 工具。
- `MainWindow.cs` 带 BOM，整体写回用 `[IO.File]::WriteAllText(p, t, [Text.UTF8Encoding]::new($true))`。
- 不要把 PowerShell 函数命名为 `R`（与 `Invoke-History` 别名冲突）。
- Taskfile 中的 Windows 路径必须加双引号，否则反斜杠会被吞掉。
