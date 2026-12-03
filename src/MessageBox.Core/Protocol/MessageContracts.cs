namespace MessageBox.Core.Protocol;

/// <summary>
/// 定义首版协议支持的消息内容格式。
/// </summary>
public static class MessageContentTypes
{
    /// <summary>
    /// 获取 Markdown 内容格式标识。
    /// </summary>
    public const string Markdown = "markdown";

    /// <summary>
    /// 获取卡片内容格式标识，正文为卡片 JSON 数组。
    /// </summary>
    public const string Card = "card";
}

/// <summary>
/// 描述提交给消息站的消息。
/// </summary>
public sealed class PublishMessageRequest
{
    /// <summary>
    /// 获取或初始化目标频道标识。
    /// </summary>
    public string ChannelId { get; init; } = "";

    /// <summary>
    /// 获取或初始化内容格式标识。
    /// </summary>
    public string ContentType { get; init; } = MessageContentTypes.Markdown;

    /// <summary>
    /// 获取或初始化消息正文；大小按 UTF-8 字节数计算。
    /// </summary>
    public string Content { get; init; } = "";

    /// <summary>
    /// 获取或初始化消息标签标识列表。
    /// </summary>
    public IReadOnlyList<string> Tags { get; init; } = [];
}

/// <summary>
/// 表示已持久化的消息及其稳定序列游标。
/// </summary>
public sealed class MessageEnvelope
{
    /// <summary>
    /// 获取稳定的消息标识。
    /// </summary>
    public string Id { get; init; } = "";

    /// <summary>
    /// 获取消息站内单调递增的序列号。
    /// </summary>
    public long Sequence { get; init; }

    /// <summary>
    /// 获取目标频道标识。
    /// </summary>
    public string ChannelId { get; init; } = "";

    /// <summary>
    /// 获取内容格式标识。
    /// </summary>
    public string ContentType { get; init; } = MessageContentTypes.Markdown;

    /// <summary>
    /// 获取消息正文。
    /// </summary>
    public string Content { get; init; } = "";

    /// <summary>
    /// 获取消息标签标识列表。
    /// </summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>
    /// 获取消息的 UTC 创建时间。
    /// </summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// 获取当前消息修订号；首次发送为 1。
    /// </summary>
    public long Revision { get; init; } = 1;

    /// <summary>
    /// 获取最近编辑时间；未编辑时为空。
    /// </summary>
    public DateTimeOffset? UpdatedAt { get; init; }

    /// <summary>
    /// 获取消息是否为删除墓碑。
    /// </summary>
    public bool Deleted { get; init; }
}

/// <summary>
/// 描述对既有消息执行的内容更新。
/// </summary>
public sealed record UpdateMessageRequest
{
    /// <summary>
    /// 获取或初始化内容格式标识。
    /// </summary>
    public string ContentType { get; init; } = MessageContentTypes.Markdown;

    /// <summary>
    /// 获取或初始化消息正文。
    /// </summary>
    public string Content { get; init; } = "";

    /// <summary>
    /// 获取或初始化消息标签标识列表。
    /// </summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>
    /// 获取或初始化可选的预期修订号。
    /// </summary>
    public long? ExpectedRevision { get; init; }
}

/// <summary>
/// 表示一批有数量上限的同步结果。
/// </summary>
public sealed class MessageSyncBatch
{
    /// <summary>
    /// 按序列号升序获取本批消息。
    /// </summary>
    public IReadOnlyList<MessageEnvelope> Messages { get; init; } = [];

    /// <summary>
    /// 获取成功应用本批后应持久化的游标。
    /// </summary>
    public long NextCursor { get; init; }

    /// <summary>
    /// 获取是否仍有后续消息可立即补发。
    /// </summary>
    public bool HasMore { get; init; }
}

/// <summary>
/// 包含分配给 API 凭据的频道和标签权限。
/// </summary>
public sealed class CredentialScope
{
    /// <summary>
    /// 获取该凭据是否包含当前及未来的所有频道。
    /// </summary>
    public bool AllChannels { get; init; }

    /// <summary>
    /// 获取该凭据是否包含当前及未来的所有标签（包括未分类消息）。
    /// </summary>
    public bool AllTags { get; init; }

    /// <summary>
    /// 获取明确授权的频道标识。
    /// </summary>
    public IReadOnlySet<string> ChannelIds { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// 获取明确授权的标签标识；`uncategorized` 用于授权无标签消息。
    /// </summary>
    public IReadOnlySet<string> TagIds { get; init; } = new HashSet<string>(StringComparer.Ordinal);
}

/// <summary>
/// 包含某个频道当前分配的标签。
/// </summary>
public sealed class ChannelPublishPolicy
{
    /// <summary>
    /// 获取当前允许用于该频道的标签标识。
    /// </summary>
    public IReadOnlySet<string> AllowedTagIds { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);
}

/// <summary>
/// 表示幂等发送操作返回的已存储消息。
/// </summary>
public sealed class PublishMessageResult
{
    /// <summary>
    /// 获取已存储的消息。
    /// </summary>
    public MessageEnvelope Message { get; init; } = new();

    /// <summary>
    /// 获取本次请求是否复用了先前请求创建的消息。
    /// </summary>
    public bool IsDuplicate { get; init; }
}
