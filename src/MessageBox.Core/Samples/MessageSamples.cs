using MessageBox.Core.Protocol;

namespace MessageBox.Core.Samples;

/// <summary>
/// 表示一条示例消息，供预览器模板和开发数据使用。
/// </summary>
/// <param name="Name">示例名称。</param>
/// <param name="ContentType">内容格式。</param>
/// <param name="Content">正文。</param>
public sealed record MessageSample(string Name, string ContentType, string Content);

/// <summary>
/// 提供覆盖全部内容格式与常用卡片模块的示例消息。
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
    public static IReadOnlyList<MessageSample> Create(DateTimeOffset now)
    {
        long end = now.AddHours(26).ToUnixTimeMilliseconds();
        long start = now.ToUnixTimeMilliseconds();
        long eventEnd = now.AddMinutes(30).ToUnixTimeMilliseconds();
        return
        [
            new(
                "Markdown 基础",
                MessageContentTypes.Markdown,
                """
                ## 部署完成 ✅

                **服务**：`message-box`  
                **环境**：生产  
                **耗时**：*3 分 12 秒*

                > 本次发布包含 2 个修复与 1 个新功能。

                - [x] 数据库迁移
                - [x] 健康检查
                - [ ] 通知相关人员

                | 指标 | 发布前 | 发布后 |
                | --- | ---: | ---: |
                | P95 延迟 | 180ms | 120ms |
                | 错误率 | 0.4% | 0.1% |

                ```bash
                dotnet publish -c Release
                ```

                查看详情：[发布记录](https://github.com/)
                """
            ),
            new(
                "Markdown 图片",
                MessageContentTypes.Markdown,
                $"""
                ### 今日封面

                远程图片会在客户端中受限加载（仅 http/https，最大 10 MiB）。

                ![封面]({SampleImage})

                <b>原始 HTML 不会被执行</b>
                """
            ),
            new(
                "动画图片（APNG）",
                MessageContentTypes.Markdown,
                $"""
                ### APNG 动画

                APNG 会自动播放；窗口最小化或图片不在界面上时暂停。

                ![弹跳的球]({SampleAnimation})
                """
            ),
            new(
                "卡片：构建通知",
                MessageContentTypes.Card,
                """
                [
                  {
                    "type": "card",
                    "theme": "success",
                    "size": "lg",
                    "modules": [
                      { "type": "header", "text": { "type": "plain-text", "content": "构建成功 #1024" } },
                      {
                        "type": "section",
                        "text": { "type": "kmarkdown", "content": "分支 **main** 的构建已通过全部 **78** 项测试。" },
                        "mode": "right",
                        "accessory": { "type": "button", "theme": "primary", "text": { "type": "plain-text", "content": "查看日志" }, "click": "link", "value": "https://github.com/" }
                      },
                      {
                        "type": "section",
                        "text": {
                          "type": "paragraph",
                          "cols": 3,
                          "fields": [
                            { "type": "kmarkdown", "content": "**提交**\na1b2c3d" },
                            { "type": "kmarkdown", "content": "**作者**\nrobin" },
                            { "type": "kmarkdown", "content": "**耗时**\n2m 41s" }
                          ]
                        }
                      },
                      { "type": "divider" },
                      { "type": "context", "elements": [ { "type": "plain-text", "content": "CI · 自动构建" } ] }
                    ]
                  }
                ]
                """
            ),
            new(
                "卡片：图片",
                MessageContentTypes.Card,
                $$"""
                [
                  {
                    "type": "card",
                    "theme": "info",
                    "modules": [
                      { "type": "header", "text": "图片模块" },
                      {
                        "type": "section",
                        "text": { "type": "kmarkdown", "content": "左侧为圆形小图附件，下方为图片组与容器。" },
                        "mode": "left",
                        "accessory": { "type": "image", "src": "{{SampleImage}}", "size": "sm", "circle": true }
                      },
                      {
                        "type": "image-group",
                        "elements": [
                          { "type": "image", "src": "{{SampleImage}}", "alt": "图一" },
                          { "type": "image", "src": "{{SampleImage}}", "alt": "图二" },
                          { "type": "image", "src": "{{SampleImage}}", "alt": "图三" }
                        ]
                      },
                      { "type": "container", "elements": [ { "type": "image", "src": "{{SampleImage}}", "alt": "大图" } ] },
                      { "type": "container", "elements": [ { "type": "image", "src": "{{SampleAnimation}}", "alt": "APNG 动画" } ] }
                    ]
                  }
                ]
                """
            ),
            new(
                "卡片：文件与倒计时",
                MessageContentTypes.Card,
                $$"""
                [
                  {
                    "type": "card",
                    "theme": "warning",
                    "modules": [
                      { "type": "header", "text": "维护窗口" },
                      { "type": "section", "text": "计划维护将在倒计时结束后开始，请提前保存工作。" },
                      { "type": "countdown", "mode": "day", "endTime": {{end}} },
                      { "type": "divider" },
                      { "type": "section", "text": "活动倒计时（second 模式）：" },
                      { "type": "countdown", "mode": "second", "startTime": {{start}}, "endTime": {{eventEnd}} },
                      { "type": "file", "src": "https://example.com/files/maintenance-plan.pdf", "title": "维护方案.pdf", "size": 284672 }
                    ]
                  }
                ]
                """
            ),
            new(
                "卡片：告警（多卡片）",
                MessageContentTypes.Card,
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
            ),
        ];
    }
}
