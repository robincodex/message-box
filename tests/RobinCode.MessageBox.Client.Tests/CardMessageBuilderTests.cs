using RobinCode.MessageBox.Client.Cards;

namespace RobinCode.MessageBox.Client.Tests;

/// <summary>
/// 验证卡片构建器与序列化器生成的 JSON 符合协议，并能被解析器原样还原。
/// </summary>
public sealed class CardMessageBuilderTests
{
    /// <summary>
    /// 验证全部模块的输出 JSON，以及省略默认值后仍可被解析并重新序列化为相同文本。
    /// </summary>
    [Fact]
    public void ToJson_WritesAllModulesAndRoundTrips()
    {
        DateTimeOffset start = DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000);
        string json = new CardMessageBuilder()
            .AddCard(card =>
                card.Theme(CardTheme.Danger)
                    .Size(CardSize.Medium)
                    .Color("#8E44AD")
                    .Header("告警")
                    .Markdown("**CPU** 过高")
                    .Section(
                        CardElements.Plain("左图"),
                        CardElements.Image(
                            "https://e.com/a.png",
                            size: CardImageSize.Small,
                            circle: true
                        ),
                        SectionMode.Left
                    )
                    .Fields(2, "**a**", "**b**")
                    .Divider()
                    .ImageGroup(CardElements.Image("https://e.com/1.png", "一"))
                    .Container(CardElements.Image("https://e.com/2.png"))
                    .Context(CardElements.Plain("备注"), CardElements.Image("https://e.com/i.png"))
                    .Buttons(
                        CardElements.LinkButton("打开", "https://e.com/", CardTheme.Danger),
                        CardElements.ValueButton("确认", "ack")
                    )
                    .File("https://e.com/files/plan.pdf")
                    .Countdown(start.AddMinutes(1), CountdownMode.Second, start)
            )
            .AddCard(card => card.PlainText("第二张"))
            .ToJson();

        Assert.Equal(
            """[{"type":"card","theme":"danger","size":"md","color":"#8E44AD","modules":[{"type":"header","text":{"type":"plain-text","content":"告警"}},{"type":"section","text":{"type":"kmarkdown","content":"**CPU** 过高"}},{"type":"section","text":{"type":"plain-text","content":"左图"},"mode":"left","accessory":{"type":"image","src":"https://e.com/a.png","size":"sm","circle":true}},{"type":"section","text":{"type":"paragraph","cols":2,"fields":[{"type":"kmarkdown","content":"**a**"},{"type":"kmarkdown","content":"**b**"}]}},{"type":"divider"},{"type":"image-group","elements":[{"type":"image","src":"https://e.com/1.png","alt":"一"}]},{"type":"container","elements":[{"type":"image","src":"https://e.com/2.png"}]},{"type":"context","elements":[{"type":"plain-text","content":"备注"},{"type":"image","src":"https://e.com/i.png"}]},{"type":"action-group","elements":[{"type":"button","theme":"danger","text":{"type":"plain-text","content":"打开"},"click":"link","value":"https://e.com/"},{"type":"button","theme":"primary","text":{"type":"plain-text","content":"确认"},"click":"return-val","value":"ack"}]},{"type":"file","src":"https://e.com/files/plan.pdf","title":"plan.pdf"},{"type":"countdown","mode":"second","startTime":1700000000000,"endTime":1700000060000}]},{"type":"card","theme":"primary","size":"lg","modules":[{"type":"section","text":{"type":"plain-text","content":"第二张"}}]}]""",
            json
        );
        Assert.Equal(json, CardSerializer.Serialize(CardParser.Parse(json)));
    }

    /// <summary>
    /// 验证构建时按协议校验卡片，并保留排序后的标签。
    /// </summary>
    [Fact]
    public void Build_ValidatesCardAndTags()
    {
        MessageContent content = new CardMessageBuilder()
            .AddCard(card => card.Divider())
            .WithTags("ops", "build")
            .Build();

        Assert.Equal(
            (MessageContentTypes.Card, "build,ops"),
            (content.ContentType, string.Join(',', content.Tags))
        );

        var exception = Assert.Throws<MessageValidationException>(() =>
            new CardMessageBuilder().AddCard(card => card.Fields(4, "a")).Build()
        );
        Assert.Equal("invalid_card", exception.Code);
    }

    /// <summary>
    /// 验证缩进输出使用 \n 换行，便于跨平台得到相同正文。
    /// </summary>
    [Fact]
    public void ToJson_IndentedUsesLineFeeds()
    {
        string json = new CardMessageBuilder().AddCard(card => card.Divider()).ToJson(true);

        Assert.Contains('\n', json);
        Assert.DoesNotContain('\r', json);
    }

    /// <summary>
    /// 验证构建器拒绝无法表示的模块和缺少开始时间的 second 倒计时。
    /// </summary>
    [Fact]
    public void CardBuilder_RejectsUnrepresentableInput()
    {
        var builder = new CardMessageBuilder();

        Assert.Throws<ArgumentException>(() =>
            builder.AddCard(card => card.Module(new UnsupportedModule("invite")))
        );
        Assert.Throws<ArgumentException>(() =>
            builder.AddCard(card => card.Countdown(DateTimeOffset.UnixEpoch, CountdownMode.Second))
        );
    }
}
