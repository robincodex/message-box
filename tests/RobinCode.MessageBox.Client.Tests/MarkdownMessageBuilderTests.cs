namespace RobinCode.MessageBox.Client.Tests;

/// <summary>
/// 验证 Markdown 构建器的块拼接、转义和围栏生成。
/// </summary>
public sealed class MarkdownMessageBuilderTests
{
    /// <summary>
    /// 验证各类块按协议支持的语法拼接，块之间以空行分隔，并处理换行与特殊字符。
    /// </summary>
    [Fact]
    public void ToString_ComposesBlocks()
    {
        string markdown = new MarkdownMessageBuilder()
            .Heading("发布\n完成", 1)
            .Paragraph("第一行", "第二行")
            .BulletList("x", "多\n行")
            .NumberedList("one", "two")
            .TaskList(("done", true), ("todo\nmore", false))
            .Quote("q1\n\nq2")
            .CodeBlock("a ``` b", "bash")
            .Table(
                ["名|称", "值"],
                [
                    ["a|b", "1\n2"],
                ],
                [MarkdownAlignment.Left, MarkdownAlignment.Right]
            )
            .Image("https://e.com/a b.png", "图[1]")
            .Divider()
            .ToString();

        Assert.Equal(
            """
            # 发布 完成

            第一行  
            第二行

            - x
            - 多
              行

            1. one
            2. two

            - [x] done
            - [ ] todo
              more

            > q1
            >
            > q2

            ````bash
            a ``` b
            ````

            | 名\|称 | 值 |
            | :--- | ---: |
            | a\|b | 1 2 |

            ![图\[1\]](https://e.com/a%20b.png)

            ---
            """.ReplaceLineEndings("\n"),
            markdown
        );
    }

    /// <summary>
    /// 验证生成的消息内容为 Markdown 格式，标签经过校验并排序。
    /// </summary>
    [Fact]
    public void Build_ValidatesAndSortsTags()
    {
        MessageContent content = new MarkdownMessageBuilder()
            .Paragraph("hi")
            .WithTags("ops", "build")
            .Build();

        Assert.Equal(
            (MessageContentTypes.Markdown, "hi", "build,ops"),
            (content.ContentType, content.Content, string.Join(',', content.Tags))
        );
    }

    /// <summary>
    /// 验证非法标签在构建时即被拒绝。
    /// </summary>
    [Fact]
    public void Build_RejectsInvalidTag()
    {
        var exception = Assert.Throws<MessageValidationException>(() =>
            new MarkdownMessageBuilder().Paragraph("hi").WithTags("Bad Tag").Build()
        );

        Assert.Equal("invalid_identifier", exception.Code);
    }

    /// <summary>
    /// 验证行内语法辅助方法转义标点、扩展代码定界符并编码链接地址。
    /// </summary>
    [Fact]
    public void MarkdownSyntax_EscapesAndEncodes()
    {
        Assert.Equal(
            (@"\*a\_b\* \[x\]\(y\)", "``a`b``", "`` `x ``", "[t](https://x/%28y%29%20z)"),
            (
                MarkdownSyntax.Escape("*a_b* [x](y)"),
                MarkdownSyntax.Code("a`b"),
                MarkdownSyntax.Code("`x"),
                MarkdownSyntax.Link("t", "https://x/(y) z")
            )
        );
    }
}
