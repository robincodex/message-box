using RobinCode.MessageBox.Client;

namespace MessageBox.Core.Protocol;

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
