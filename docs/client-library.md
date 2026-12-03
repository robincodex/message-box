# 消息发送客户端库

`RobinCode.MessageBox.Client` 是独立发布到 NuGet 的 .NET 发送端库（.NET 8 / .NET 10，兼容 Native AOT），
封装[消息站协议](protocol.md)中的发布、更新、删除接口，并提供 Markdown 与卡片构建器。

| 包 | 说明 |
| --- | --- |
| `RobinCode.MessageBox.Client` | `MessageBoxClient`、`MessageContent`、构建器、校验与协议契约 |
| `RobinCode.MessageBox.Client.Extensions.DependencyInjection` | `services.AddMessageBoxClient(...)`，基于 `IHttpClientFactory` |

```powershell
dotnet add package RobinCode.MessageBox.Client
```

安装、发送、更新、重试和异常说明见包内文档：
[客户端](../src/RobinCode.MessageBox.Client/README.md)、[依赖注入](../src/RobinCode.MessageBox.Client.Extensions.DependencyInjection/README.md)。
本文补充构建器的方法速查。

## 消息内容

`MessageContent` 是发送的内容单元，包含格式、正文和标签，创建时按[消息格式](message-format.md)校验，
不合法时抛出 `MessageValidationException`（`Code` 与消息站错误码一致）。

| 方法 | 说明 |
| --- | --- |
| `MessageContent.Markdown(markdown, tags...)` | 已有 Markdown 文本 |
| `MessageContent.Card(json, tags...)` | 已有卡片 JSON |
| `MessageContent.Card(CardMessage, tags...)` | 卡片模型 |
| `MessageContent.Create(contentType, content, tags)` | 格式由参数决定，如 `"markdown"` / `"card"` |

## Markdown 构建器

`MarkdownMessageBuilder` 按块追加内容，块之间用空行分隔；`Build()` 生成 `MessageContent`，`ToString()` 得到文本。

| 方法 | 输出 |
| --- | --- |
| `Heading(text, level = 2)` | 标题，级别 1–6 |
| `Paragraph(lines...)` | 段落，多行之间硬换行 |
| `BulletList(items...)` / `NumberedList(items...)` | 无序 / 有序列表 |
| `TaskList((text, done)...)` | 任务列表 |
| `Quote(text)` | 引用，多行逐行加 `>` |
| `CodeBlock(code, language)` | 代码块，围栏长度自动避开正文中的反引号 |
| `Table(headers, rows, alignments)` | 表格，单元格中的 `\|` 会被转义 |
| `Image(url, alternative)` | 图片，客户端只加载 http/https |
| `Divider()` | 分割线 |
| `Raw(markdown)` | 原样追加 |
| `WithTags(tags...)` | 设置标签 |

构建器方法的参数是 Markdown 源文本，不会自动转义。来自外部的文本用 `MarkdownSyntax.Escape` 处理；
`MarkdownSyntax` 还提供 `Bold`、`Italic`、`Strikethrough`、`Code`、`Link`、`Image` 等行内语法。

## 卡片构建器

`CardMessageBuilder.AddCard(...)` 每调用一次添加一张卡片（最多 5 张），`Build(indented)` 生成
`MessageContent`，`ToJson()` 只生成 JSON，`ToCardMessage()` 返回模型。

| `CardBuilder` 方法 | 模块 |
| --- | --- |
| `Theme(CardTheme)` / `Size(CardSize)` / `Color("#RRGGBB")` | 卡片主题色、尺寸、自定义侧边色 |
| `Header(text)` | 标题 |
| `Markdown(text)` / `PlainText(text)` | 文字 |
| `Section(text, accessory, SectionMode)` | 文字加右侧（或左侧）图片或按钮 |
| `Fields(columns, fields...)` | 1–3 栏 Markdown 文字 |
| `Divider()` | 分割线 |
| `ImageGroup(images...)` / `Container(images...)` | 网格图片组 / 纵向图片容器 |
| `Context(elements...)` | 小号备注 |
| `Buttons(buttons...)` | 按钮组 |
| `File(url, title, size)` | 文件下载 |
| `Countdown(endTime, CountdownMode, startTime)` | 倒计时，`Second` 模式需要开始时间 |
| `Module(CardModule)` | 直接添加模块模型 |

元素用 `CardElements` 创建：`Plain`、`Markdown`、`Image(src, alt, size, circle)`、
`LinkButton(text, url, theme)`、`ValueButton(text, value, theme)`。

## 开发

- 源码位于 `src/RobinCode.MessageBox.Client*`，测试位于 `tests/RobinCode.MessageBox.Client.Tests`；
  消息站、桌面端和预览器通过 `MessageBox.Core` 引用同一份卡片模型、校验和协议契约。
- 两个包共用 `src/ClientPackages.props` 中的版本号和打包元数据。`task pack` 输出到 `artifacts\nuget`。
- 发版：修改 `src/ClientPackages.props` 的 `<Version>` 并推送到 master，`release-nuget.yml` 会运行测试、
  打包、通过 NuGet 受信任发布推送到 nuget.org，并创建 `client-v*` Release。
  首次发布前需在 nuget.org 为本仓库的该工作流配置受信任发布策略，并在仓库 secret `NUGET_USER` 中填写 nuget.org 用户名。
