using System.Text.Json;
using MessageBox.Core.Protocol;
using RobinCode.MessageBox.Client;

namespace MessageBox.Core.Client;

/// <summary>
/// 描述本地订阅及独立的同步进度，令牌由平台层加密后再保存。
/// </summary>
public sealed class LocalSubscription
{
    /// <summary>
    /// 获取本地订阅标识。
    /// </summary>
    public string Id { get; init; } = "";

    /// <summary>
    /// 获取消息站稳定标识。
    /// </summary>
    public string StationId { get; init; } = "";

    /// <summary>
    /// 获取远端订阅凭据标识。
    /// </summary>
    public string CredentialId { get; init; } = "";

    /// <summary>
    /// 获取用户为订阅设置的名称。
    /// </summary>
    public string Name { get; init; } = "";

    /// <summary>
    /// 获取不含令牌的 API 基地址。
    /// </summary>
    public string BaseAddress { get; init; } = "";

    /// <summary>
    /// 获取平台加密后的令牌，核心层不负责解密。
    /// </summary>
    public string ProtectedToken { get; init; } = "";

    /// <summary>
    /// 获取最近一次获取的授权目录快照。
    /// </summary>
    public string InfoJson { get; init; } = "";

    /// <summary>
    /// 获取最近一次事务提交的同步游标。
    /// </summary>
    public long Cursor { get; init; }

    /// <summary>
    /// 获取首次同步是否已经提交，避免重启后再次截断历史。
    /// </summary>
    public bool IsInitialized { get; init; }

    /// <summary>
    /// 获取服务端是否已经拒绝该订阅认证。
    /// </summary>
    public bool IsRevoked { get; init; }

    /// <summary>
    /// 解析本地保存的授权目录，损坏数据会显式抛错。
    /// </summary>
    public SubscriptionInfo Info => ParseInfo(InfoJson);

    /// <summary>
    /// 解析数据库中的授权目录快照。
    /// </summary>
    /// <param name="json">授权目录 JSON。</param>
    /// <returns>解析后的订阅目录。</returns>
    internal static SubscriptionInfo ParseInfo(string json) =>
        JsonSerializer.Deserialize(json, ClientJsonContext.Default.SubscriptionInfo)
        ?? throw new JsonException("本地订阅信息为空。");
}

/// <summary>
/// 表示总览中按消息站和消息标识去重的本地消息。
/// </summary>
/// <param name="StationId">消息来源站的稳定标识。</param>
/// <param name="Message">持久化的完整消息及标签。</param>
public sealed record CachedMessage(string StationId, MessageEnvelope Message);
