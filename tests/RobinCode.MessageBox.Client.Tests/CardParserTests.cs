using RobinCode.MessageBox.Client.Cards;

namespace RobinCode.MessageBox.Client.Tests;

/// <summary>
/// 验证卡片 JSON 的解析结果与约束。
/// </summary>
public sealed class CardParserTests
{
    /// <summary>
    /// 验证常用模块全部解析为对应模型，并应用默认主题、尺寸和附件位置。
    /// </summary>
    [Fact]
    public void Parse_MapsCommonModulesToModel()
    {
        const string json = """
            [{
              "type": "card",
              "color": "#1E90FF",
              "modules": [
                { "type": "header", "text": { "type": "plain-text", "content": "构建完成" } },
                { "type": "section", "text": { "type": "kmarkdown", "content": "**main** 通过" },
                  "accessory": { "type": "image", "src": "https://example.com/a.png", "size": "sm", "circle": true } },
                { "type": "section", "mode": "left",
                  "text": { "type": "paragraph", "cols": 2, "fields": ["耗时", { "type": "kmarkdown", "content": "`3m`" }] },
                  "accessory": { "type": "button", "theme": "danger", "text": "打开", "click": "link", "value": "https://example.com" } },
                { "type": "divider" },
                { "type": "image-group", "elements": [{ "type": "image", "src": "https://example.com/b.png", "alt": "图" }] },
                { "type": "container", "elements": [{ "type": "image", "src": "http://example.com/c.png" }] },
                { "type": "context", "elements": ["备注", { "type": "image", "src": "https://example.com/d.png" }] },
                { "type": "action-group", "elements": [{ "type": "button", "text": "确认", "value": "ok" }] },
                { "type": "file", "src": "https://example.com/files/report.pdf", "size": 2048 },
                { "type": "countdown", "mode": "second", "startTime": 1000, "endTime": 61000 },
                { "type": "invite", "code": "x" }
              ]
            }]
            """;

        var message = CardParser.Parse(json);

        var card = Assert.Single(message.Cards);
        Assert.Equal(("primary", "#1E90FF", "lg"), (card.Theme, card.Color, card.Size));
        Assert.Collection(
            card.Modules,
            m => Assert.Equal(new HeaderModule("构建完成"), m),
            m =>
            {
                var section = Assert.IsType<SectionModule>(m);
                Assert.Equal(new MarkdownText("**main** 通过"), section.Text);
                Assert.Equal("right", section.Mode);
                Assert.Equal(
                    new CardImage("https://example.com/a.png", "", "sm", true),
                    section.Accessory
                );
            },
            m =>
            {
                var section = Assert.IsType<SectionModule>(m);
                Assert.Equal("left", section.Mode);
                var paragraph = Assert.IsType<ParagraphText>(section.Text);
                Assert.Equal(2, paragraph.Columns);
                Assert.Equal<CardText>(
                    [new PlainText("耗时"), new MarkdownText("`3m`")],
                    paragraph.Fields
                );
                Assert.Equal(
                    new CardButton("danger", new PlainText("打开"), "link", "https://example.com"),
                    section.Accessory
                );
            },
            m => Assert.IsType<DividerModule>(m),
            m =>
                Assert.Equal(
                    [new CardImage("https://example.com/b.png", "图", "lg", false)],
                    Assert.IsType<ImageGroupModule>(m).Images
                ),
            m =>
                Assert.Equal(
                    [new CardImage("http://example.com/c.png", "", "lg", false)],
                    Assert.IsType<ContainerModule>(m).Images
                ),
            m =>
                Assert.Equal<CardElement>(
                    [
                        new PlainText("备注"),
                        new CardImage("https://example.com/d.png", "", "lg", false),
                    ],
                    Assert.IsType<ContextModule>(m).Elements
                ),
            m =>
                Assert.Equal(
                    [new CardButton("primary", new PlainText("确认"), "", "ok")],
                    Assert.IsType<ActionGroupModule>(m).Buttons
                ),
            m =>
                Assert.Equal(
                    new FileModule("https://example.com/files/report.pdf", "report.pdf", 2048),
                    m
                ),
            m =>
                Assert.Equal(
                    new CountdownModule(
                        "second",
                        DateTimeOffset.FromUnixTimeMilliseconds(1000),
                        DateTimeOffset.FromUnixTimeMilliseconds(61000)
                    ),
                    m
                ),
            m => Assert.Equal(new UnsupportedModule("invite"), m)
        );
    }

    /// <summary>
    /// 验证违反卡片约束的 JSON 被拒绝，错误信息指出具体位置。
    /// </summary>
    /// <param name="json">待解析的卡片 JSON。</param>
    /// <param name="expectedMessage">期望的完整错误信息。</param>
    [Theory]
    [InlineData("""{"type":"card","modules":[]}""", "卡片消息必须是 JSON 数组。")]
    [InlineData("[]", "卡片数量必须在 1 到 5 之间。")]
    [InlineData("""[{"type":"text","modules":[]}]""", "[0].type 必须为 card。")]
    [InlineData("""[{"type":"card","theme":"pink","modules":[]}]""", "[0].theme 不受支持：pink。")]
    [InlineData(
        """[{"type":"card","color":"#12345G","modules":[]}]""",
        "[0].color 必须为 #RRGGBB 格式。"
    )]
    [InlineData("""[{"type":"card"}]""", "[0].modules 为必填项。")]
    [InlineData(
        """[{"type":"card","modules":[{"type":"header","text":{"type":"kmarkdown","content":"x"}}]}]""",
        "[0].modules[0].text 只支持纯文本。"
    )]
    [InlineData(
        """[{"type":"card","modules":[{"type":"action-group","elements":[{"type":"button","text":"x","click":"link","value":"javascript:alert(1)"}]}]}]""",
        "[0].modules[0].elements[0].value 必须为 http 或 https 地址。"
    )]
    [InlineData(
        """[{"type":"card","modules":[{"type":"section","text":"x","accessory":{"type":"file","src":"https://a.b"}}]}]""",
        "[0].modules[0].accessory.type 必须为 image 或 button。"
    )]
    [InlineData(
        """[{"type":"card","modules":[{"type":"countdown","mode":"second","startTime":2,"endTime":1}]}]""",
        "[0].modules[0].startTime 不能晚于 endTime。"
    )]
    [InlineData("""[{"type":"card","modules":[""", null)]
    public void Parse_RejectsInvalidCards(string json, string? expectedMessage)
    {
        var exception = Assert.Throws<CardFormatException>(() => CardParser.Parse(json));

        if (expectedMessage is null)
        {
            Assert.StartsWith("卡片不是合法的 JSON：", exception.Message);
        }
        else
        {
            Assert.Equal(expectedMessage, exception.Message);
        }
    }

    /// <summary>
    /// 验证卡片数和模块总数的上限：恰好达到上限可通过，超出则拒绝。
    /// </summary>
    [Fact]
    public void Parse_EnforcesCardAndModuleLimits()
    {
        static string Cards(int cards, int modulesPerCard) =>
            "["
            + string.Join(
                ",",
                Enumerable.Repeat(
                    """{"type":"card","modules":["""
                        + string.Join(
                            ",",
                            Enumerable.Repeat("""{"type":"divider"}""", modulesPerCard)
                        )
                        + "]}",
                    cards
                )
            )
            + "]";

        Assert.Equal(50, CardParser.Parse(Cards(5, 10)).Cards.Sum(c => c.Modules.Count));
        Assert.Equal(
            "卡片数量必须在 1 到 5 之间。",
            Assert.Throws<CardFormatException>(() => CardParser.Parse(Cards(6, 1))).Message
        );
        Assert.Equal(
            "所有卡片的模块总数不能超过 50。",
            Assert.Throws<CardFormatException>(() => CardParser.Parse(Cards(5, 11))).Message
        );
    }
}
