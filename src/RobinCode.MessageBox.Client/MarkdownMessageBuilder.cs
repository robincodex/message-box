using System.Text;

namespace RobinCode.MessageBox.Client;

/// <summary>
/// 表格列的对齐方式。
/// </summary>
public enum MarkdownAlignment
{
    /// <summary>
    /// 使用渲染器默认对齐。
    /// </summary>
    Default,

    /// <summary>
    /// 左对齐。
    /// </summary>
    Left,

    /// <summary>
    /// 居中。
    /// </summary>
    Center,

    /// <summary>
    /// 右对齐。
    /// </summary>
    Right,
}

/// <summary>
/// 按块拼接 Markdown 消息；块之间以空行分隔。
/// </summary>
/// <remarks>
/// 传入的文本按 Markdown 行内语法原样写入；来自外部的文本请先用
/// <see cref="MarkdownSyntax.Escape(string)"/> 转义。
/// </remarks>
public sealed class MarkdownMessageBuilder
{
    /// <summary>
    /// 已添加的 Markdown 块。
    /// </summary>
    private readonly List<string> _blocks = [];

    /// <summary>
    /// 消息标签。
    /// </summary>
    private string[] _tags = [];

    /// <summary>
    /// 添加标题。
    /// </summary>
    /// <param name="text">标题文本；换行会替换为空格。</param>
    /// <param name="level">标题级别，1 到 6。</param>
    /// <returns>当前构建器。</returns>
    public MarkdownMessageBuilder Heading(string text, int level = 2)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (level is < 1 or > 6)
        {
            throw new ArgumentOutOfRangeException(nameof(level), "标题级别必须为 1 到 6。");
        }

        return Add($"{new string('#', level)} {SingleLine(text)}");
    }

    /// <summary>
    /// 添加段落；多行之间以硬换行连接，在同一段落中逐行显示。
    /// </summary>
    /// <param name="lines">段落中的各行。</param>
    /// <returns>当前构建器。</returns>
    public MarkdownMessageBuilder Paragraph(params string[] lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Length == 0)
        {
            throw new ArgumentException("段落至少需要一行。", nameof(lines));
        }

        return Add(string.Join("  \n", lines.Select(SingleLine)));
    }

    /// <summary>
    /// 添加无序列表。
    /// </summary>
    /// <param name="items">列表项。</param>
    /// <returns>当前构建器。</returns>
    public MarkdownMessageBuilder BulletList(params string[] items) => AddList(items, _ => "- ");

    /// <summary>
    /// 添加从 1 开始编号的有序列表。
    /// </summary>
    /// <param name="items">列表项。</param>
    /// <returns>当前构建器。</returns>
    public MarkdownMessageBuilder NumberedList(params string[] items) =>
        AddList(items, index => $"{index + 1}. ");

    /// <summary>
    /// 添加任务列表。
    /// </summary>
    /// <param name="items">任务文本与是否已完成。</param>
    /// <returns>当前构建器。</returns>
    public MarkdownMessageBuilder TaskList(params (string Text, bool Done)[] items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return AddList(items.Select(item => item.Text).ToArray(), index =>
            items[index].Done ? "- [x] " : "- [ ] "
        );
    }

    /// <summary>
    /// 添加引用块。
    /// </summary>
    /// <param name="text">引用内容，可包含多行。</param>
    /// <returns>当前构建器。</returns>
    public MarkdownMessageBuilder Quote(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Add(
            string.Join("\n", SplitLines(text).Select(line => line.Length == 0 ? ">" : $"> {line}"))
        );
    }

    /// <summary>
    /// 添加代码块；围栏长度会自动超过代码中最长的连续反引号。
    /// </summary>
    /// <param name="code">代码，按原样显示。</param>
    /// <param name="language">可选的语言标识，例如 bash。</param>
    /// <returns>当前构建器。</returns>
    public MarkdownMessageBuilder CodeBlock(string code, string? language = null)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (language is not null && language.AsSpan().IndexOfAny("`\r\n ") >= 0)
        {
            throw new ArgumentException("语言标识不能包含反引号、空格或换行。", nameof(language));
        }

        string fence = new('`', Math.Max(3, LongestRun(code, '`') + 1));
        string body = string.Join("\n", SplitLines(code));
        return Add($"{fence}{language}\n{body}\n{fence}");
    }

    /// <summary>
    /// 添加表格；单元格中的竖线会被转义，换行替换为空格。
    /// </summary>
    /// <param name="headers">表头。</param>
    /// <param name="rows">数据行，每行单元格数量必须与表头一致。</param>
    /// <param name="alignments">可选的各列对齐方式；数量必须与表头一致。</param>
    /// <returns>当前构建器。</returns>
    public MarkdownMessageBuilder Table(
        IReadOnlyList<string> headers,
        IEnumerable<IReadOnlyList<string>> rows,
        IReadOnlyList<MarkdownAlignment>? alignments = null
    )
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(rows);
        if (headers.Count == 0)
        {
            throw new ArgumentException("表格至少需要一列。", nameof(headers));
        }

        if (alignments is not null && alignments.Count != headers.Count)
        {
            throw new ArgumentException("对齐方式数量必须与表头一致。", nameof(alignments));
        }

        var table = new StringBuilder();
        AppendRow(table, headers.Select(EscapeCell).ToArray());
        table.Append('\n');
        AppendRow(
            table,
            Enumerable
                .Range(0, headers.Count)
                .Select(index =>
                    (alignments?[index] ?? MarkdownAlignment.Default) switch
                    {
                        MarkdownAlignment.Left => ":---",
                        MarkdownAlignment.Center => ":---:",
                        MarkdownAlignment.Right => "---:",
                        _ => "---",
                    }
                )
                .ToArray()
        );
        foreach (IReadOnlyList<string> row in rows)
        {
            if (row is null || row.Count != headers.Count)
            {
                throw new ArgumentException("每行单元格数量必须与表头一致。", nameof(rows));
            }

            table.Append('\n');
            AppendRow(table, row.Select(EscapeCell).ToArray());
        }

        return Add(table.ToString());
    }

    /// <summary>
    /// 添加图片；客户端只加载 http/https 图片。
    /// </summary>
    /// <param name="url">图片地址。</param>
    /// <param name="alternative">图片无法加载时显示的文字。</param>
    /// <returns>当前构建器。</returns>
    public MarkdownMessageBuilder Image(string url, string alternative = "") =>
        Add(MarkdownSyntax.Image(alternative, url));

    /// <summary>
    /// 添加分割线。
    /// </summary>
    /// <returns>当前构建器。</returns>
    public MarkdownMessageBuilder Divider() => Add("---");

    /// <summary>
    /// 原样添加一段 Markdown。
    /// </summary>
    /// <param name="markdown">Markdown 源文本。</param>
    /// <returns>当前构建器。</returns>
    public MarkdownMessageBuilder Raw(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        return Add(markdown);
    }

    /// <summary>
    /// 设置消息标签，替换之前设置的标签。
    /// </summary>
    /// <param name="tags">标签标识；为空时表示未分类消息。</param>
    /// <returns>当前构建器。</returns>
    public MarkdownMessageBuilder WithTags(params string[] tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        _tags = tags;
        return this;
    }

    /// <summary>
    /// 返回拼接后的 Markdown 正文。
    /// </summary>
    /// <returns>Markdown 正文。</returns>
    public override string ToString() => string.Join("\n\n", _blocks);

    /// <summary>
    /// 校验并生成消息内容。
    /// </summary>
    /// <returns>已校验的消息内容。</returns>
    /// <exception cref="MessageValidationException">正文超过大小限制或标签不合法时抛出。</exception>
    public MessageContent Build() => MessageContent.Markdown(ToString(), _tags);

    /// <summary>
    /// 追加一个块。
    /// </summary>
    /// <param name="block">Markdown 块。</param>
    /// <returns>当前构建器。</returns>
    private MarkdownMessageBuilder Add(string block)
    {
        _blocks.Add(block);
        return this;
    }

    /// <summary>
    /// 添加列表，续行按标记宽度缩进以保持在同一列表项内。
    /// </summary>
    /// <param name="items">列表项。</param>
    /// <param name="marker">根据序号返回列表标记。</param>
    /// <returns>当前构建器。</returns>
    private MarkdownMessageBuilder AddList(string[] items, Func<int, string> marker)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Length == 0)
        {
            throw new ArgumentException("列表至少需要一项。", nameof(items));
        }

        var list = new StringBuilder();
        for (int index = 0; index < items.Length; index++)
        {
            ArgumentNullException.ThrowIfNull(items[index], nameof(items));
            string prefix = marker(index);
            string indent = new(
                ' ',
                prefix.StartsWith("- [", StringComparison.Ordinal) ? 2 : prefix.Length
            );
            if (index > 0)
            {
                list.Append('\n');
            }

            list.Append(prefix).Append(string.Join("\n" + indent, SplitLines(items[index])));
        }

        return Add(list.ToString());
    }

    /// <summary>
    /// 把一行单元格写成表格行。
    /// </summary>
    /// <param name="builder">输出。</param>
    /// <param name="cells">单元格。</param>
    private static void AppendRow(StringBuilder builder, IReadOnlyList<string> cells) =>
        builder.Append("| ").Append(string.Join(" | ", cells)).Append(" |");

    /// <summary>
    /// 转义单元格中的竖线并去除换行。
    /// </summary>
    /// <param name="cell">单元格文本。</param>
    /// <returns>可放入表格的文本。</returns>
    private static string EscapeCell(string cell)
    {
        ArgumentNullException.ThrowIfNull(cell);
        return SingleLine(cell).Replace("|", "\\|", StringComparison.Ordinal);
    }

    /// <summary>
    /// 把多行文本合并为一行。
    /// </summary>
    /// <param name="text">文本。</param>
    /// <returns>换行替换为空格后的文本。</returns>
    private static string SingleLine(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return string.Join(" ", SplitLines(text));
    }

    /// <summary>
    /// 按 \r\n、\n 或 \r 拆分文本。
    /// </summary>
    /// <param name="text">文本。</param>
    /// <returns>各行。</returns>
    private static string[] SplitLines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', '\r');

    /// <summary>
    /// 计算文本中某字符的最长连续长度。
    /// </summary>
    /// <param name="text">文本。</param>
    /// <param name="character">字符。</param>
    /// <returns>最长连续长度。</returns>
    internal static int LongestRun(string text, char character)
    {
        int longest = 0;
        int current = 0;
        foreach (char item in text)
        {
            current = item == character ? current + 1 : 0;
            longest = Math.Max(longest, current);
        }

        return longest;
    }
}

/// <summary>
/// 生成 Markdown 行内语法的辅助方法。
/// </summary>
public static class MarkdownSyntax
{
    /// <summary>
    /// 需要转义的 Markdown 标点字符。
    /// </summary>
    private const string SpecialCharacters = "\\`*_{}[]<>()#+-.!|~&";

    /// <summary>
    /// 转义文本中的 Markdown 标点，使其按字面显示。
    /// </summary>
    /// <param name="text">外部文本。</param>
    /// <returns>转义后的文本。</returns>
    public static string Escape(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var builder = new StringBuilder(text.Length + 8);
        foreach (char character in text)
        {
            if (SpecialCharacters.Contains(character, StringComparison.Ordinal))
            {
                builder.Append('\\');
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    /// <summary>
    /// 生成粗体。
    /// </summary>
    /// <param name="text">Markdown 行内文本。</param>
    /// <returns>粗体语法。</returns>
    public static string Bold(string text) => $"**{text}**";

    /// <summary>
    /// 生成斜体。
    /// </summary>
    /// <param name="text">Markdown 行内文本。</param>
    /// <returns>斜体语法。</returns>
    public static string Italic(string text) => $"*{text}*";

    /// <summary>
    /// 生成删除线。
    /// </summary>
    /// <param name="text">Markdown 行内文本。</param>
    /// <returns>删除线语法。</returns>
    public static string Strikethrough(string text) => $"~~{text}~~";

    /// <summary>
    /// 生成行内代码；反引号定界符长度会自动超过文本中最长的连续反引号。
    /// </summary>
    /// <param name="text">按原样显示的代码。</param>
    /// <returns>行内代码语法。</returns>
    public static string Code(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string fence = new('`', MarkdownMessageBuilder.LongestRun(text, '`') + 1);
        bool pad = text.StartsWith('`') || text.EndsWith('`');
        return pad ? $"{fence} {text} {fence}" : $"{fence}{text}{fence}";
    }

    /// <summary>
    /// 生成链接；地址中的空格和括号会被百分号编码。
    /// </summary>
    /// <param name="text">Markdown 行内链接文字。</param>
    /// <param name="url">链接地址。</param>
    /// <returns>链接语法。</returns>
    public static string Link(string text, string url) => $"[{text}]({EncodeUrl(url)})";

    /// <summary>
    /// 生成图片语法。
    /// </summary>
    /// <param name="alternative">图片说明。</param>
    /// <param name="url">图片地址。</param>
    /// <returns>图片语法。</returns>
    public static string Image(string alternative, string url) =>
        $"![{Escape(alternative)}]({EncodeUrl(url)})";

    /// <summary>
    /// 编码链接地址中会破坏 Markdown 语法的字符。
    /// </summary>
    /// <param name="url">地址。</param>
    /// <returns>编码后的地址。</returns>
    private static string EncodeUrl(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.Replace(" ", "%20", StringComparison.Ordinal)
            .Replace("(", "%28", StringComparison.Ordinal)
            .Replace(")", "%29", StringComparison.Ordinal)
            .Replace("<", "%3C", StringComparison.Ordinal)
            .Replace(">", "%3E", StringComparison.Ordinal);
    }
}
