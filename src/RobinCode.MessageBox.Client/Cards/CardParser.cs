using System.Text.Json;

namespace RobinCode.MessageBox.Client.Cards;

/// <summary>
/// 解析并校验 KOOK 风格的卡片消息 JSON，不依赖反射以兼容 Native AOT。
/// </summary>
public static class CardParser
{
    /// <summary>
    /// 单条消息允许的最大卡片数。
    /// </summary>
    public const int MaximumCards = 5;

    /// <summary>
    /// 单条消息所有卡片合计允许的最大模块数。
    /// </summary>
    public const int MaximumModules = 50;

    /// <summary>
    /// 图片组和容器模块允许的最大图片数。
    /// </summary>
    private const int MaximumImages = 9;

    /// <summary>
    /// 备注模块允许的最大元素数。
    /// </summary>
    private const int MaximumContextElements = 10;

    /// <summary>
    /// 按钮组模块允许的最大按钮数。
    /// </summary>
    private const int MaximumButtons = 4;

    /// <summary>
    /// 多栏文本允许的最大字段数。
    /// </summary>
    private const int MaximumParagraphFields = 50;

    /// <summary>
    /// 卡片和按钮可用的主题色名称。
    /// </summary>
    private static readonly HashSet<string> Themes =
    [
        "primary",
        "success",
        "danger",
        "warning",
        "info",
        "secondary",
        "none",
    ];

    /// <summary>
    /// 卡片可用的尺寸名称。
    /// </summary>
    private static readonly HashSet<string> CardSizes = ["xs", "sm", "md", "lg"];

    /// <summary>
    /// 解析卡片消息正文。
    /// </summary>
    /// <param name="json">卡片 JSON 数组。</param>
    /// <returns>解析后的卡片消息。</returns>
    /// <exception cref="CardFormatException">JSON 格式错误或违反卡片约束时抛出。</exception>
    public static CardMessage Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(
                json,
                new JsonDocumentOptions
                {
                    MaxDepth = 16,
                    CommentHandling = JsonCommentHandling.Disallow,
                }
            );
        }
        catch (JsonException exception)
        {
            throw new CardFormatException($"卡片不是合法的 JSON：{exception.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array)
            {
                throw new CardFormatException("卡片消息必须是 JSON 数组。");
            }

            int cardCount = root.GetArrayLength();
            if (cardCount is 0 or > MaximumCards)
            {
                throw new CardFormatException($"卡片数量必须在 1 到 {MaximumCards} 之间。");
            }

            var cards = new List<Card>(cardCount);
            int moduleCount = 0;
            int index = 0;
            foreach (var cardElement in root.EnumerateArray())
            {
                var card = ParseCard(cardElement, $"[{index}]", ref moduleCount);
                cards.Add(card);
                index++;
            }

            return new CardMessage(cards);
        }
    }

    /// <summary>
    /// 尝试解析卡片消息正文。
    /// </summary>
    /// <param name="json">卡片 JSON 数组。</param>
    /// <param name="message">解析成功时的卡片消息。</param>
    /// <param name="error">解析失败时的错误描述。</param>
    /// <returns>解析成功时返回 true。</returns>
    public static bool TryParse(string json, out CardMessage? message, out string? error)
    {
        try
        {
            message = Parse(json);
            error = null;
            return true;
        }
        catch (CardFormatException exception)
        {
            message = null;
            error = exception.Message;
            return false;
        }
    }

    /// <summary>
    /// 判断地址是否为可安全打开或加载的绝对 http/https 地址。
    /// </summary>
    /// <param name="value">待检查的地址。</param>
    /// <returns>地址合法时返回 true。</returns>
    public static bool IsWebUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>
    /// 解析单张卡片并累计模块数。
    /// </summary>
    /// <param name="element">卡片 JSON 对象。</param>
    /// <param name="path">用于错误信息的位置。</param>
    /// <param name="moduleCount">已解析的模块总数。</param>
    /// <returns>卡片模型。</returns>
    private static Card ParseCard(JsonElement element, string path, ref int moduleCount)
    {
        RequireObject(element, path);
        string type = RequiredString(element, "type", path);
        if (type != "card")
        {
            throw new CardFormatException($"{path}.type 必须为 card。");
        }

        string theme = OptionalString(element, "theme", path) ?? "primary";
        if (!Themes.Contains(theme))
        {
            throw new CardFormatException($"{path}.theme 不受支持：{theme}。");
        }

        string size = OptionalString(element, "size", path) ?? "lg";
        if (!CardSizes.Contains(size))
        {
            throw new CardFormatException($"{path}.size 不受支持：{size}。");
        }

        string? color = OptionalString(element, "color", path);
        if (color is not null && !IsHexColor(color))
        {
            throw new CardFormatException($"{path}.color 必须为 #RRGGBB 格式。");
        }

        var modulesElement = RequiredArray(element, "modules", $"{path}");
        var modules = new List<CardModule>(modulesElement.GetArrayLength());
        int index = 0;
        foreach (var moduleElement in modulesElement.EnumerateArray())
        {
            moduleCount++;
            if (moduleCount > MaximumModules)
            {
                throw new CardFormatException($"所有卡片的模块总数不能超过 {MaximumModules}。");
            }

            modules.Add(ParseModule(moduleElement, $"{path}.modules[{index}]"));
            index++;
        }

        return new Card(theme, color, size, modules);
    }

    /// <summary>
    /// 根据 type 字段解析模块。
    /// </summary>
    /// <param name="element">模块 JSON 对象。</param>
    /// <param name="path">用于错误信息的位置。</param>
    /// <returns>模块模型；未知类型返回 <see cref="UnsupportedModule"/>。</returns>
    private static CardModule ParseModule(JsonElement element, string path)
    {
        RequireObject(element, path);
        string type = RequiredString(element, "type", path);
        return type switch
        {
            "header" => new HeaderModule(
                ParsePlainContent(Required(element, "text", path), $"{path}.text")
            ),
            "section" => ParseSection(element, path),
            "divider" => new DividerModule(),
            "image-group" => new ImageGroupModule(ParseImages(element, path)),
            "container" => new ContainerModule(ParseImages(element, path)),
            "context" => ParseContext(element, path),
            "action-group" => ParseActionGroup(element, path),
            "file" => ParseFile(element, path),
            "countdown" => ParseCountdown(element, path),
            _ => new UnsupportedModule(type),
        };
    }

    /// <summary>
    /// 解析文字模块。
    /// </summary>
    /// <param name="element">模块 JSON 对象。</param>
    /// <param name="path">用于错误信息的位置。</param>
    /// <returns>文字模块。</returns>
    private static SectionModule ParseSection(JsonElement element, string path)
    {
        var text = ParseText(Required(element, "text", path), $"{path}.text", allowParagraph: true);
        string mode = OptionalString(element, "mode", path) ?? "right";
        if (mode is not ("left" or "right"))
        {
            throw new CardFormatException($"{path}.mode 必须为 left 或 right。");
        }

        CardElement? accessory = null;
        if (
            element.TryGetProperty("accessory", out var accessoryElement)
            && accessoryElement.ValueKind != JsonValueKind.Null
        )
        {
            string accessoryPath = $"{path}.accessory";
            RequireObject(accessoryElement, accessoryPath);
            string accessoryType = RequiredString(accessoryElement, "type", accessoryPath);
            accessory = accessoryType switch
            {
                "image" => ParseImage(accessoryElement, accessoryPath),
                "button" => ParseButton(accessoryElement, accessoryPath),
                _ => throw new CardFormatException(
                    $"{accessoryPath}.type 必须为 image 或 button。"
                ),
            };
        }

        return new SectionModule(text, mode, accessory);
    }

    /// <summary>
    /// 解析备注模块。
    /// </summary>
    /// <param name="element">模块 JSON 对象。</param>
    /// <param name="path">用于错误信息的位置。</param>
    /// <returns>备注模块。</returns>
    private static ContextModule ParseContext(JsonElement element, string path)
    {
        var array = RequiredArray(element, "elements", path);
        int count = array.GetArrayLength();
        if (count is 0 or > MaximumContextElements)
        {
            throw new CardFormatException(
                $"{path}.elements 数量必须在 1 到 {MaximumContextElements} 之间。"
            );
        }

        var elements = new List<CardElement>(count);
        int index = 0;
        foreach (var item in array.EnumerateArray())
        {
            string itemPath = $"{path}.elements[{index}]";
            if (
                item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty("type", out var itemType)
                && itemType.ValueKind == JsonValueKind.String
                && itemType.GetString() == "image"
            )
            {
                elements.Add(ParseImage(item, itemPath));
            }
            else
            {
                elements.Add(ParseText(item, itemPath, allowParagraph: false));
            }

            index++;
        }

        return new ContextModule(elements);
    }

    /// <summary>
    /// 解析按钮组模块。
    /// </summary>
    /// <param name="element">模块 JSON 对象。</param>
    /// <param name="path">用于错误信息的位置。</param>
    /// <returns>按钮组模块。</returns>
    private static ActionGroupModule ParseActionGroup(JsonElement element, string path)
    {
        var array = RequiredArray(element, "elements", path);
        int count = array.GetArrayLength();
        if (count is 0 or > MaximumButtons)
        {
            throw new CardFormatException(
                $"{path}.elements 按钮数量必须在 1 到 {MaximumButtons} 之间。"
            );
        }

        var buttons = new List<CardButton>(count);
        int index = 0;
        foreach (var item in array.EnumerateArray())
        {
            string itemPath = $"{path}.elements[{index}]";
            RequireObject(item, itemPath);
            if (RequiredString(item, "type", itemPath) != "button")
            {
                throw new CardFormatException($"{itemPath}.type 必须为 button。");
            }

            buttons.Add(ParseButton(item, itemPath));
            index++;
        }

        return new ActionGroupModule(buttons);
    }

    /// <summary>
    /// 解析文件模块。
    /// </summary>
    /// <param name="element">模块 JSON 对象。</param>
    /// <param name="path">用于错误信息的位置。</param>
    /// <returns>文件模块。</returns>
    private static FileModule ParseFile(JsonElement element, string path)
    {
        string source = RequiredUrl(element, "src", path);
        string title = OptionalString(element, "title", path)
            ?? Path.GetFileName(new Uri(source).AbsolutePath);
        long? size = null;
        if (
            element.TryGetProperty("size", out var sizeElement)
            && sizeElement.ValueKind != JsonValueKind.Null
        )
        {
            if (!sizeElement.TryGetInt64(out long value) || value < 0)
            {
                throw new CardFormatException($"{path}.size 必须为非负整数。");
            }

            size = value;
        }

        return new FileModule(source, title, size);
    }

    /// <summary>
    /// 解析倒计时模块，时间以 Unix 毫秒表示。
    /// </summary>
    /// <param name="element">模块 JSON 对象。</param>
    /// <param name="path">用于错误信息的位置。</param>
    /// <returns>倒计时模块。</returns>
    private static CountdownModule ParseCountdown(JsonElement element, string path)
    {
        string mode = OptionalString(element, "mode", path) ?? "day";
        if (mode is not ("day" or "hour" or "second"))
        {
            throw new CardFormatException($"{path}.mode 必须为 day、hour 或 second。");
        }

        var endTime = RequiredTimestamp(element, "endTime", path);
        DateTimeOffset? startTime = null;
        if (mode == "second")
        {
            startTime = RequiredTimestamp(element, "startTime", path);
            if (startTime > endTime)
            {
                throw new CardFormatException($"{path}.startTime 不能晚于 endTime。");
            }
        }

        return new CountdownModule(mode, startTime, endTime);
    }

    /// <summary>
    /// 解析图片组或容器中的图片列表。
    /// </summary>
    /// <param name="element">模块 JSON 对象。</param>
    /// <param name="path">用于错误信息的位置。</param>
    /// <returns>图片列表。</returns>
    private static List<CardImage> ParseImages(JsonElement element, string path)
    {
        var array = RequiredArray(element, "elements", path);
        int count = array.GetArrayLength();
        if (count is 0 or > MaximumImages)
        {
            throw new CardFormatException(
                $"{path}.elements 图片数量必须在 1 到 {MaximumImages} 之间。"
            );
        }

        var images = new List<CardImage>(count);
        int index = 0;
        foreach (var item in array.EnumerateArray())
        {
            string itemPath = $"{path}.elements[{index}]";
            RequireObject(item, itemPath);
            if (RequiredString(item, "type", itemPath) != "image")
            {
                throw new CardFormatException($"{itemPath}.type 必须为 image。");
            }

            images.Add(ParseImage(item, itemPath));
            index++;
        }

        return images;
    }

    /// <summary>
    /// 解析图片元素。
    /// </summary>
    /// <param name="element">图片 JSON 对象。</param>
    /// <param name="path">用于错误信息的位置。</param>
    /// <returns>图片元素。</returns>
    private static CardImage ParseImage(JsonElement element, string path)
    {
        string source = RequiredUrl(element, "src", path);
        string alternative = OptionalString(element, "alt", path) ?? string.Empty;
        string size = OptionalString(element, "size", path) ?? "lg";
        if (size is not ("sm" or "lg"))
        {
            throw new CardFormatException($"{path}.size 必须为 sm 或 lg。");
        }

        bool circle = false;
        if (element.TryGetProperty("circle", out var circleElement))
        {
            circle = circleElement.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False or JsonValueKind.Null => false,
                _ => throw new CardFormatException($"{path}.circle 必须为布尔值。"),
            };
        }

        return new CardImage(source, alternative, size, circle);
    }

    /// <summary>
    /// 解析按钮元素；link 按钮的值必须是 http/https 地址。
    /// </summary>
    /// <param name="element">按钮 JSON 对象。</param>
    /// <param name="path">用于错误信息的位置。</param>
    /// <returns>按钮元素。</returns>
    private static CardButton ParseButton(JsonElement element, string path)
    {
        string theme = OptionalString(element, "theme", path) ?? "primary";
        if (!Themes.Contains(theme))
        {
            throw new CardFormatException($"{path}.theme 不受支持：{theme}。");
        }

        var text = ParseText(
            Required(element, "text", path),
            $"{path}.text",
            allowParagraph: false
        );
        string click = OptionalString(element, "click", path) ?? string.Empty;
        if (click is not ("" or "link" or "return-val"))
        {
            throw new CardFormatException($"{path}.click 必须为 link 或 return-val。");
        }

        string value = OptionalString(element, "value", path) ?? string.Empty;
        if (click == "link" && !IsWebUrl(value))
        {
            throw new CardFormatException($"{path}.value 必须为 http 或 https 地址。");
        }

        return new CardButton(theme, text, click, value);
    }

    /// <summary>
    /// 解析文本元素；字符串视为纯文本。
    /// </summary>
    /// <param name="element">文本 JSON 值。</param>
    /// <param name="path">用于错误信息的位置。</param>
    /// <param name="allowParagraph">是否允许多栏文本。</param>
    /// <returns>文本元素。</returns>
    private static CardText ParseText(JsonElement element, string path, bool allowParagraph)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            return new PlainText(element.GetString()!);
        }

        RequireObject(element, path);
        string type = RequiredString(element, "type", path);
        switch (type)
        {
            case "plain-text":
                return new PlainText(RequiredString(element, "content", path));
            case "kmarkdown" or "markdown":
                return new MarkdownText(RequiredString(element, "content", path));
            case "paragraph" when allowParagraph:
                return ParseParagraph(element, path);
            default:
                throw new CardFormatException($"{path}.type 不支持文本类型 {type}。");
        }
    }

    /// <summary>
    /// 解析多栏文本。
    /// </summary>
    /// <param name="element">多栏文本 JSON 对象。</param>
    /// <param name="path">用于错误信息的位置。</param>
    /// <returns>多栏文本。</returns>
    private static ParagraphText ParseParagraph(JsonElement element, string path)
    {
        int columns = 1;
        if (element.TryGetProperty("cols", out var colsElement))
        {
            if (!colsElement.TryGetInt32(out columns) || columns is < 1 or > 3)
            {
                throw new CardFormatException($"{path}.cols 必须为 1 到 3。");
            }
        }

        var array = RequiredArray(element, "fields", path);
        int count = array.GetArrayLength();
        if (count is 0 or > MaximumParagraphFields)
        {
            throw new CardFormatException(
                $"{path}.fields 数量必须在 1 到 {MaximumParagraphFields} 之间。"
            );
        }

        var fields = new List<CardText>(count);
        int index = 0;
        foreach (var item in array.EnumerateArray())
        {
            fields.Add(ParseText(item, $"{path}.fields[{index}]", allowParagraph: false));
            index++;
        }

        return new ParagraphText(columns, fields);
    }

    /// <summary>
    /// 解析只允许纯文本的内容，例如标题。
    /// </summary>
    /// <param name="element">文本 JSON 值。</param>
    /// <param name="path">用于错误信息的位置。</param>
    /// <returns>文本内容。</returns>
    private static string ParsePlainContent(JsonElement element, string path)
    {
        var text = ParseText(element, path, allowParagraph: false);
        return text switch
        {
            PlainText plain => plain.Content,
            _ => throw new CardFormatException($"{path} 只支持纯文本。"),
        };
    }

    /// <summary>
    /// 确认 JSON 值是对象。
    /// </summary>
    /// <param name="element">待检查的值。</param>
    /// <param name="path">用于错误信息的位置。</param>
    private static void RequireObject(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new CardFormatException($"{path} 必须为 JSON 对象。");
        }
    }

    /// <summary>
    /// 读取必填属性。
    /// </summary>
    /// <param name="element">所在对象。</param>
    /// <param name="name">属性名。</param>
    /// <param name="path">用于错误信息的位置。</param>
    /// <returns>属性值。</returns>
    private static JsonElement Required(JsonElement element, string name, string path)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            throw new CardFormatException($"{path}.{name} 为必填项。");
        }

        return value;
    }

    /// <summary>
    /// 读取必填的数组属性。
    /// </summary>
    /// <param name="element">所在对象。</param>
    /// <param name="name">属性名。</param>
    /// <param name="path">用于错误信息的位置。</param>
    /// <returns>数组值。</returns>
    private static JsonElement RequiredArray(JsonElement element, string name, string path)
    {
        var value = Required(element, name, path);
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new CardFormatException($"{path}.{name} 必须为数组。");
        }

        return value;
    }

    /// <summary>
    /// 读取必填的字符串属性。
    /// </summary>
    /// <param name="element">所在对象。</param>
    /// <param name="name">属性名。</param>
    /// <param name="path">用于错误信息的位置。</param>
    /// <returns>字符串值。</returns>
    private static string RequiredString(JsonElement element, string name, string path) =>
        OptionalString(element, name, path)
        ?? throw new CardFormatException($"{path}.{name} 为必填项。");

    /// <summary>
    /// 读取可选的字符串属性。
    /// </summary>
    /// <param name="element">所在对象。</param>
    /// <param name="name">属性名。</param>
    /// <param name="path">用于错误信息的位置。</param>
    /// <returns>字符串值；不存在或为 null 时返回 null。</returns>
    private static string? OptionalString(JsonElement element, string name, string path)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new CardFormatException($"{path}.{name} 必须为字符串。");
        }

        return value.GetString();
    }

    /// <summary>
    /// 读取必填的 http/https 地址属性。
    /// </summary>
    /// <param name="element">所在对象。</param>
    /// <param name="name">属性名。</param>
    /// <param name="path">用于错误信息的位置。</param>
    /// <returns>地址。</returns>
    private static string RequiredUrl(JsonElement element, string name, string path)
    {
        string value = RequiredString(element, name, path);
        if (!IsWebUrl(value))
        {
            throw new CardFormatException($"{path}.{name} 必须为 http 或 https 地址。");
        }

        return value;
    }

    /// <summary>
    /// 读取以 Unix 毫秒表示的必填时间属性。
    /// </summary>
    /// <param name="element">所在对象。</param>
    /// <param name="name">属性名。</param>
    /// <param name="path">用于错误信息的位置。</param>
    /// <returns>时间。</returns>
    private static DateTimeOffset RequiredTimestamp(JsonElement element, string name, string path)
    {
        var value = Required(element, name, path);
        if (
            !value.TryGetInt64(out long milliseconds)
            || milliseconds < 0
            || milliseconds > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()
        )
        {
            throw new CardFormatException($"{path}.{name} 必须为 Unix 毫秒时间戳。");
        }

        return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
    }

    /// <summary>
    /// 判断颜色是否为 #RRGGBB 格式。
    /// </summary>
    /// <param name="value">颜色字符串。</param>
    /// <returns>格式正确时返回 true。</returns>
    private static bool IsHexColor(string value) =>
        value.Length == 7
        && value[0] == '#'
        && value.AsSpan(1).ContainsAnyExcept("0123456789abcdefABCDEF") is false;
}

/// <summary>
/// 卡片 JSON 格式错误或违反约束时抛出的异常。
/// </summary>
/// <param name="message">包含出错位置的错误描述。</param>
public sealed class CardFormatException(string message) : Exception(message);
