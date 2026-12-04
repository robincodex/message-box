# 消息格式

发送消息时 `contentType` 取 `markdown` 或 `card`，`content` 为字符串正文。
正文按 UTF-8 计算最大 128 KiB。卡片消息在消息站端校验，不合法时返回
`400 invalid_card`，错误信息包含出错位置，例如 `[0].modules[2].src`。

可以用 `task previewer` 打开消息格式预览器：左侧编辑，右侧使用与桌面客户端
相同的渲染器实时预览，也可以填写 API 密钥直接发送到消息站。

## Markdown

支持 CommonMark 与常用 GFM 扩展：标题、强调、引用、有序/无序/任务列表、
表格、代码块、行内代码和链接。

正文按不可信内容处理：

- 不执行原始 HTML，HTML 标签按文本显示。
- 链接点击后交给系统浏览器打开，只允许 `http`、`https`。
- 远程资源中只加载图片：仅 `http`、`https`，单张不超过 10 MiB、4000 万像素；
  加载失败时显示替代文本。
- 图片支持 PNG、JPEG、BMP、ICO；APNG 动画会自动播放（最多 1024 帧，全部帧解码后不超过 64 MiB，
  超出时按普通 PNG 静态显示），窗口最小化或图片不在界面上时暂停。GIF 暂不支持。
- 桌面客户端会把图片缓存到本地（按内容去重），缓存时长遵循 `Cache-Control: max-age` 或 `Expires`，
  未声明时 1 天，最长 7 天；`no-store`、`no-cache` 的图片不缓存。可在桌面端「设置 → 图片缓存」或预览器的
  「清除图片缓存」按钮手动清空，之后显示的图片会重新下载。
- Markdown 图片可用 `![说明](https://example.com/image.png){width=320 height=200}` 设置最大显示宽高，
  `width` 和 `height` 可单独指定，范围为 1–2048（逻辑像素）；图片保持原比例且不会放大，APNG 仍会播放。
  普通图片语法不变。

```markdown
## 部署完成 ✅

**服务**：`message-box`

![预览图](https://upload.wikimedia.org/wikipedia/commons/thumb/9/90/Rheinfall_Panorama_revised.jpg/960px-Rheinfall_Panorama_revised.jpg)

[发布记录](https://github.com/)
```

## 卡片

卡片正文是 JSON 数组，借鉴 KOOK 卡片消息结构，客户端只实现常用子集。

```json
[
  {
    "type": "card",
    "theme": "success",
    "size": "lg",
    "modules": [
      { "type": "header", "text": { "type": "plain-text", "content": "构建成功" } },
      {
        "type": "section",
        "text": { "type": "kmarkdown", "content": "**message-box** `main` 分支" },
        "mode": "right",
        "accessory": {
          "type": "button",
          "theme": "primary",
          "text": "查看",
          "click": "link",
          "value": "https://github.com/"
        }
      },
      { "type": "divider" },
      { "type": "context", "elements": ["耗时 3 分 12 秒"] }
    ]
  }
]
```

### 限制

| 项目 | 范围 |
| --- | --- |
| 每条消息的卡片数 | 1–5 |
| 所有卡片的模块总数 | 最多 50 |
| `image-group` / `container` 图片数 | 1–9 |
| `context` 元素数 | 1–10 |
| `action-group` 按钮数 | 1–4 |
| `paragraph` 栏数 / 字段数 | 1–3 / 1–50 |

所有地址（图片、文件、链接按钮）必须是 `http` 或 `https` 绝对地址。

### 卡片

| 字段 | 必填 | 说明 |
| --- | --- | --- |
| `type` | 是 | 固定为 `card` |
| `theme` | 否 | `primary`（默认）、`success`、`danger`、`warning`、`info`、`secondary`、`none`；决定左侧色条 |
| `color` | 否 | `#RRGGBB`，覆盖主题色 |
| `size` | 否 | `xs`、`sm`、`md`、`lg`（默认），对应最大宽度 300/420/520/640 |
| `modules` | 是 | 模块数组 |

### 文本元素

可以直接写字符串（视为纯文本），或写对象：

| `type` | 字段 | 说明 |
| --- | --- | --- |
| `plain-text` | `content` | 纯文本 |
| `kmarkdown` / `markdown` | `content` | 按上面的 Markdown 规则渲染 |
| `paragraph` | `cols`（1–3，默认 1）、`fields` | 多栏文本，字段为纯文本或 Markdown；只能用于 `section.text` |

### 模块

| `type` | 字段 | 说明 |
| --- | --- | --- |
| `header` | `text` | 标题，只支持纯文本 |
| `section` | `text`、`mode`、`accessory` | 文字段落；`accessory` 可为图片或按钮，`mode` 为 `left` 或 `right`（默认），表示附件位置 |
| `divider` | — | 分隔线 |
| `image-group` | `elements` | 图片组；单张按比例显示，多张为方格 |
| `container` | `elements` | 图片容器，显示方式同图片组 |
| `context` | `elements` | 备注，元素为文本或图片，以小号弱化文字显示（其中的 Markdown 按原文显示） |
| `action-group` | `elements` | 按钮组 |
| `file` | `src`、`title`、`size` | 文件，`size` 为字节数；点击「下载」用浏览器打开 |
| `countdown` | `mode`、`endTime`、`startTime` | 倒计时；`mode` 为 `day`（默认）、`hour`、`second`，时间为 Unix 毫秒，`second` 模式必须提供 `startTime` |

其他模块类型（如 `invite`、`audio`、`video`）可以通过校验，但客户端只显示
不支持的占位文字。

### 图片与按钮

图片：`{"type": "image", "src": "https://...", "alt": "说明", "size": "lg", "circle": false}`，
`size` 为 `sm` 或 `lg`（默认）。

按钮：`{"type": "button", "theme": "primary", "text": "打开", "click": "link", "value": "https://..."}`。
`click` 为 `link` 时 `value` 必须是网页地址，点击后由系统浏览器打开；
`return-val` 可以通过校验，但客户端没有回传通道，按钮显示为禁用。
