using RobinCode.MessageBox.Client;
using RobinCode.MessageBox.Client.Cards;

namespace MessageBox.Core.Samples;

/// <summary>
/// 表示一条示例消息，供预览器模板和开发数据使用。
/// </summary>
/// <param name="Name">示例名称。</param>
/// <param name="Content">已校验的消息内容，不带标签。</param>
public sealed record MessageSample(string Name, MessageContent Content);

/// <summary>
/// 提供覆盖全部内容格式与常用卡片模块的示例消息；内容由消息构建器生成。
/// </summary>
public static class MessageSamples
{
    /// <summary>
    /// 示例中使用的远程图片地址（Wikimedia Commons 精选图片：莱茵瀑布全景）。
    /// </summary>
    public const string SampleImage =
        "https://upload.wikimedia.org/wikipedia/commons/thumb/9/90/Rheinfall_Panorama_revised.jpg/960px-Rheinfall_Panorama_revised.jpg";

    /// <summary>
    /// 示例中使用的 APNG 动画地址。
    /// </summary>
    public const string SampleAnimation =
        "https://upload.wikimedia.org/wikipedia/commons/1/14/Animated_PNG_example_bouncing_beach_ball.png";

    /// <summary>
    /// 生成全部示例；倒计时等时间相关内容以指定时间为基准。
    /// </summary>
    /// <param name="now">基准时间。</param>
    /// <returns>示例列表。</returns>
    public static IReadOnlyList<MessageSample> Create(DateTimeOffset now) =>
        [
            new("Markdown 基础", MarkdownBasics()),
            new(
                "Markdown 图片",
                new MarkdownMessageBuilder()
                    .Heading("今日封面", 3)
                    .Paragraph("远程图片会在客户端中受限加载（仅 http/https，最大 10 MiB）。")
                    .Image(SampleImage, "封面")
                    .Paragraph("<b>原始 HTML 不会被执行</b>")
                    .Build()
            ),
            new(
                "动画图片（APNG）",
                new MarkdownMessageBuilder()
                    .Heading("APNG 动画", 3)
                    .Paragraph("APNG 会自动播放；窗口最小化或图片不在界面上时暂停。")
                    .Image(SampleAnimation, "弹跳的球")
                    .Build()
            ),
            new("卡片：构建通知", BuildCard()),
            new("卡片：图片", ImageCard()),
            new("卡片：文件与倒计时", MaintenanceCard(now)),
            new("卡片：告警（多卡片）", AlertCards()),
        ];

    /// <summary>
    /// 生成覆盖标题、段落、引用、任务列表、表格、代码和链接的 Markdown 示例。
    /// </summary>
    /// <returns>消息内容。</returns>
    private static MessageContent MarkdownBasics() =>
        new MarkdownMessageBuilder()
            .Heading("部署完成 ✅")
            .Paragraph(
                $"{MarkdownSyntax.Bold("服务")}：{MarkdownSyntax.Code("message-box")}",
                $"{MarkdownSyntax.Bold("环境")}：生产",
                $"{MarkdownSyntax.Bold("耗时")}：{MarkdownSyntax.Italic("3 分 12 秒")}"
            )
            .Quote("本次发布包含 2 个修复与 1 个新功能。")
            .TaskList(("数据库迁移", true), ("健康检查", true), ("通知相关人员", false))
            .Table(
                ["指标", "发布前", "发布后"],
                [
                    ["P95 延迟", "180ms", "120ms"],
                    ["错误率", "0.4%", "0.1%"],
                ],
                [MarkdownAlignment.Default, MarkdownAlignment.Right, MarkdownAlignment.Right]
            )
            .CodeBlock("dotnet publish -c Release", "bash")
            .Paragraph($"查看详情：{MarkdownSyntax.Link("发布记录", "https://github.com/")}")
            .Build();

    /// <summary>
    /// 生成包含附件按钮、多栏文本和备注的构建通知卡片。
    /// </summary>
    /// <returns>消息内容。</returns>
    private static MessageContent BuildCard() =>
        new CardMessageBuilder()
            .AddCard(card =>
                card.Theme(CardTheme.Success)
                    .Header("构建成功 #1024")
                    .Section(
                        CardElements.Markdown("分支 **main** 的构建已通过全部 **78** 项测试。"),
                        CardElements.LinkButton("查看日志", "https://github.com/")
                    )
                    .Fields(3, "**提交**\na1b2c3d", "**作者**\nrobin", "**耗时**\n2m 41s")
                    .Divider()
                    .Context(CardElements.Plain("CI · 自动构建"))
            )
            .Build(indented: true);

    /// <summary>
    /// 生成包含圆形附件、图片组、容器和 APNG 的图片卡片。
    /// </summary>
    /// <returns>消息内容。</returns>
    private static MessageContent ImageCard() =>
        new CardMessageBuilder()
            .AddCard(card =>
                card.Theme(CardTheme.Info)
                    .Header("图片模块")
                    .Section(
                        CardElements.Markdown("左侧为圆形小图附件，下方为图片组与容器。"),
                        CardElements.Image(SampleImage, size: CardImageSize.Small, circle: true),
                        SectionMode.Left
                    )
                    .ImageGroup(
                        CardElements.Image(SampleImage, "图一"),
                        CardElements.Image(SampleImage, "图二"),
                        CardElements.Image(SampleImage, "图三")
                    )
                    .Container(CardElements.Image(SampleImage, "大图"))
                    .Container(CardElements.Image(SampleAnimation, "APNG 动画"))
            )
            .Build(indented: true);

    /// <summary>
    /// 生成包含两种倒计时和文件模块的维护通知卡片。
    /// </summary>
    /// <param name="now">基准时间。</param>
    /// <returns>消息内容。</returns>
    private static MessageContent MaintenanceCard(DateTimeOffset now) =>
        new CardMessageBuilder()
            .AddCard(card =>
                card.Theme(CardTheme.Warning)
                    .Header("维护窗口")
                    .PlainText("计划维护将在倒计时结束后开始，请提前保存工作。")
                    .Countdown(now.AddHours(26))
                    .Divider()
                    .PlainText("活动倒计时（second 模式）：")
                    .Countdown(now.AddMinutes(30), CountdownMode.Second, now)
                    .File("https://example.com/files/maintenance-plan.pdf", "维护方案.pdf", 284672)
            )
            .Build(indented: true);

    /// <summary>
    /// 生成多卡片告警；第二张卡片中的 invite 模块用于演示客户端对未知模块的占位显示，
    /// 构建器不会生成未知模块，因此这里直接使用卡片 JSON。
    /// </summary>
    /// <returns>消息内容。</returns>
    private static MessageContent AlertCards() =>
        MessageContent.Card(
            $$"""
            [
              {
                "type": "card",
                "theme": "danger",
                "size": "md",
                "modules": [
                  { "type": "header", "text": "🔥 CPU 使用率过高" },
                  { "type": "section", "text": { "type": "kmarkdown", "content": "主机 `web-01` 的 CPU 使用率已持续 5 分钟超过 **95%**。" } },
                  {
                    "type": "action-group",
                    "elements": [
                      { "type": "button", "theme": "danger", "text": "打开监控", "click": "link", "value": "https://github.com/" },
                      { "type": "button", "theme": "secondary", "text": "确认告警", "click": "return-val", "value": "ack" }
                    ]
                  }
                ]
              },
              {
                "type": "card",
                "theme": "secondary",
                "size": "md",
                "color": "#8E44AD",
                "modules": [
                  { "type": "context", "elements": [ "自动生成", { "type": "image", "src": "{{SampleImage}}" }, "监控系统" ] },
                  { "type": "invite", "code": "unsupported-demo" }
                ]
              }
            ]
            """
        );
}
