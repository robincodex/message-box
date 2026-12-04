using System.Text.Json.Serialization;
using RobinCode.MessageBox.Client;

namespace MessageBox.Core.Protocol;

/// <summary>
/// 描述确认订阅之前可预览的消息站和授权目录。
/// </summary>
public sealed record SubscriptionInfo
{
    /// <summary>
    /// 获取独立于地址和站点名称的消息站标识。
    /// </summary>
    public string StationId { get; init; } = "";

    /// <summary>
    /// 获取当前订阅凭据标识。
    /// </summary>
    public string Id { get; init; } = "";

    /// <summary>
    /// 获取消息站名称，作为本地订阅的默认名称。
    /// </summary>
    public string Name { get; init; } = "";

    /// <summary>
    /// 获取当前生效 logo 的 SHA1，客户端发现变化时从 <c>v1/station/logo</c> 重新下载。
    /// </summary>
    public string LogoSha1 { get; init; } = "";

    /// <summary>
    /// 获取订阅可查看的频道及标签分配。
    /// </summary>
    public IReadOnlyList<SubscriptionChannel> Channels { get; init; } = [];

    /// <summary>
    /// 获取订阅可选择的标签。
    /// </summary>
    public IReadOnlyList<TagDefinition> Tags { get; init; } = [];

    /// <summary>
    /// 获取当前范围是否包含无标签消息。
    /// </summary>
    public bool IncludesUncategorized { get; init; }

    /// <summary>
    /// 枚举该频道已分配且订阅可见的普通标签。
    /// </summary>
    /// <param name="channel">订阅目录中的频道。</param>
    /// <returns>频道可选标签，不包含单独授权的“未分类”。</returns>
    public IEnumerable<TagDefinition> GetChannelTags(SubscriptionChannel channel) =>
        Tags.Where(tag => channel.Tags.Contains(tag.Id, StringComparer.Ordinal));
}

/// <summary>
/// 描述订阅可见的频道目录。
/// </summary>
public sealed record SubscriptionChannel
{
    /// <summary>
    /// 获取频道稳定标识。
    /// </summary>
    public string Id { get; init; } = "";

    /// <summary>
    /// 获取频道展示名称。
    /// </summary>
    public string Name { get; init; } = "";

    /// <summary>
    /// 获取该频道分配且订阅可见的标签标识。
    /// </summary>
    public IReadOnlyList<string> Tags { get; init; } = [];
}

/// <summary>
/// 生成桌面网络和本地缓存使用的 JSON 元数据，避免 AOT 反射序列化。
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SubscriptionInfo))]
[JsonSerializable(typeof(MessageEnvelope))]
[JsonSerializable(typeof(MessageSyncBatch))]
[JsonSerializable(typeof(PublishMessageRequest))]
[JsonSerializable(typeof(UpdateMessageRequest))]
[JsonSerializable(typeof(PublishMessageResult))]
[JsonSerializable(typeof(Client.ClientSettings))]
[JsonSerializable(typeof(string[]))]
public partial class ClientJsonContext : JsonSerializerContext { }
