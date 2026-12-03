using System.Text.Encodings.Web;
using System.Text.Json;

namespace RobinCode.MessageBox.Client.Cards;

/// <summary>
/// 把卡片模型序列化为协议规定的卡片 JSON 数组，不依赖反射，兼容 Native AOT。
/// </summary>
public static class CardSerializer
{
    /// <summary>
    /// 把卡片消息序列化为 JSON；可选字段取默认值时省略。
    /// </summary>
    /// <param name="message">卡片消息。</param>
    /// <param name="indented">是否缩进输出。</param>
    /// <returns>卡片 JSON 数组。</returns>
    /// <exception cref="ArgumentException">包含无法序列化的 <see cref="UnsupportedModule"/> 时抛出。</exception>
    public static string Serialize(CardMessage message, bool indented = false)
    {
        ArgumentNullException.ThrowIfNull(message);
        using var stream = new MemoryStream();
        using (
            var writer = new Utf8JsonWriter(
                stream,
                new JsonWriterOptions
                {
                    Indented = indented,
                    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }
            )
        )
        {
            writer.WriteStartArray();
            foreach (Card card in message.Cards)
            {
                WriteCard(writer, card);
            }

            writer.WriteEndArray();
        }

        string json = System.Text.Encoding.UTF8.GetString(
            stream.GetBuffer(),
            0,
            (int)stream.Length
        );
        // JSON 字符串中的换行都已转义，因此只替换缩进产生的平台换行符。
        return indented ? json.Replace("\r\n", "\n", StringComparison.Ordinal) : json;
    }

    /// <summary>
    /// 写入一张卡片。
    /// </summary>
    /// <param name="writer">JSON 输出。</param>
    /// <param name="card">卡片。</param>
    private static void WriteCard(Utf8JsonWriter writer, Card card)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "card");
        writer.WriteString("theme", card.Theme);
        writer.WriteString("size", card.Size);
        if (card.Color is not null)
        {
            writer.WriteString("color", card.Color);
        }

        writer.WriteStartArray("modules");
        foreach (CardModule module in card.Modules)
        {
            WriteModule(writer, module);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    /// <summary>
    /// 写入一个模块。
    /// </summary>
    /// <param name="writer">JSON 输出。</param>
    /// <param name="module">模块。</param>
    private static void WriteModule(Utf8JsonWriter writer, CardModule module)
    {
        if (module is UnsupportedModule)
        {
            throw new ArgumentException($"无法序列化不受支持的模块 {module.Type}。");
        }

        writer.WriteStartObject();
        writer.WriteString("type", module.Type);
        switch (module)
        {
            case HeaderModule header:
                writer.WritePropertyName("text");
                WriteText(writer, new PlainText(header.Text));
                break;
            case SectionModule section:
                writer.WritePropertyName("text");
                WriteText(writer, section.Text);
                if (section.Accessory is not null)
                {
                    writer.WriteString("mode", section.Mode);
                    writer.WritePropertyName("accessory");
                    WriteElement(writer, section.Accessory);
                }

                break;
            case ImageGroupModule group:
                WriteElements(writer, group.Images);
                break;
            case ContainerModule container:
                WriteElements(writer, container.Images);
                break;
            case ContextModule context:
                WriteElements(writer, context.Elements);
                break;
            case ActionGroupModule actions:
                WriteElements(writer, actions.Buttons);
                break;
            case FileModule file:
                writer.WriteString("src", file.Source);
                writer.WriteString("title", file.Title);
                if (file.Size is long size)
                {
                    writer.WriteNumber("size", size);
                }

                break;
            case CountdownModule countdown:
                writer.WriteString("mode", countdown.Mode);
                if (countdown.StartTime is DateTimeOffset start)
                {
                    writer.WriteNumber("startTime", start.ToUnixTimeMilliseconds());
                }

                writer.WriteNumber("endTime", countdown.EndTime.ToUnixTimeMilliseconds());
                break;
        }

        writer.WriteEndObject();
    }

    /// <summary>
    /// 写入 elements 数组。
    /// </summary>
    /// <typeparam name="T">元素类型。</typeparam>
    /// <param name="writer">JSON 输出。</param>
    /// <param name="elements">元素。</param>
    private static void WriteElements<T>(Utf8JsonWriter writer, IReadOnlyList<T> elements)
        where T : CardElement
    {
        writer.WriteStartArray("elements");
        foreach (T element in elements)
        {
            WriteElement(writer, element);
        }

        writer.WriteEndArray();
    }

    /// <summary>
    /// 写入文本、图片或按钮元素。
    /// </summary>
    /// <param name="writer">JSON 输出。</param>
    /// <param name="element">元素。</param>
    private static void WriteElement(Utf8JsonWriter writer, CardElement element)
    {
        switch (element)
        {
            case CardText text:
                WriteText(writer, text);
                break;
            case CardImage image:
                writer.WriteStartObject();
                writer.WriteString("type", "image");
                writer.WriteString("src", image.Source);
                if (!string.IsNullOrEmpty(image.Alternative))
                {
                    writer.WriteString("alt", image.Alternative);
                }

                if (image.Size != "lg")
                {
                    writer.WriteString("size", image.Size);
                }

                if (image.Circle)
                {
                    writer.WriteBoolean("circle", true);
                }

                writer.WriteEndObject();
                break;
            case CardButton button:
                writer.WriteStartObject();
                writer.WriteString("type", "button");
                writer.WriteString("theme", button.Theme);
                writer.WritePropertyName("text");
                WriteText(writer, button.Text);
                if (!string.IsNullOrEmpty(button.Click))
                {
                    writer.WriteString("click", button.Click);
                }

                if (!string.IsNullOrEmpty(button.Value))
                {
                    writer.WriteString("value", button.Value);
                }

                writer.WriteEndObject();
                break;
            default:
                throw new ArgumentException($"无法序列化元素 {element.GetType().Name}。");
        }
    }

    /// <summary>
    /// 写入文本元素。
    /// </summary>
    /// <param name="writer">JSON 输出。</param>
    /// <param name="text">文本。</param>
    private static void WriteText(Utf8JsonWriter writer, CardText text)
    {
        writer.WriteStartObject();
        switch (text)
        {
            case PlainText plain:
                writer.WriteString("type", "plain-text");
                writer.WriteString("content", plain.Content);
                break;
            case MarkdownText markdown:
                writer.WriteString("type", "kmarkdown");
                writer.WriteString("content", markdown.Content);
                break;
            case ParagraphText paragraph:
                writer.WriteString("type", "paragraph");
                writer.WriteNumber("cols", paragraph.Columns);
                writer.WriteStartArray("fields");
                foreach (CardText field in paragraph.Fields)
                {
                    WriteText(writer, field);
                }

                writer.WriteEndArray();
                break;
            default:
                throw new ArgumentException($"无法序列化文本 {text.GetType().Name}。");
        }

        writer.WriteEndObject();
    }
}
