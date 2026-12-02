namespace MessageBox.Core.Protocol;

/// <summary>
/// 表示消息站的可管理设置。
/// </summary>
public sealed class StationSettings
{
    /// <summary>
    /// 获取或设置消息站的展示名称。
    /// </summary>
    public string Name { get; init; } = "";

    /// <summary>
    /// 获取或设置站端消息保留天数。
    /// </summary>
    public int RetentionDays { get; init; }

    /// <summary>
    /// 获取或设置已上传 logo 的 SHA1；为 null 表示使用默认图标。
    /// </summary>
    public string? LogoSha1 { get; init; }
}

/// <summary>
/// 表示一个频道及其稳定标识。
/// </summary>
public sealed class ChannelDefinition
{
    /// <summary>
    /// 获取频道标识。
    /// </summary>
    public string Id { get; init; } = "";

    /// <summary>
    /// 获取或设置频道显示名称。
    /// </summary>
    public string Name { get; init; } = "";

    /// <summary>
    /// 获取频道创建时间。
    /// </summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// 获取频道最后更新时间。
    /// </summary>
    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>
/// 表示可分配给频道或凭据的标签。
/// </summary>
public sealed class TagDefinition
{
    /// <summary>
    /// 获取标签标识。
    /// </summary>
    public string Id { get; init; } = "";

    /// <summary>
    /// 获取或设置标签显示名称。
    /// </summary>
    public string Name { get; init; } = "";

    /// <summary>
    /// 获取标签创建时间。
    /// </summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// 获取标签最后更新时间。
    /// </summary>
    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>
/// 指定订阅凭据或消息发送凭据。
/// </summary>
public static class CredentialKinds
{
    /// <summary>
    /// 获取只允许读取消息的订阅凭据类型。
    /// </summary>
    public const string Subscription = "subscription";

    /// <summary>
    /// 获取只允许发送消息的 API 凭据类型。
    /// </summary>
    public const string Publisher = "publisher";
}

/// <summary>
/// 表示已签发凭据的可见元数据和授权范围。
/// </summary>
public sealed class CredentialDefinition
{
    /// <summary>
    /// 获取稳定的凭据标识。
    /// </summary>
    public string Id { get; init; } = "";

    /// <summary>
    /// 获取凭据显示名称。
    /// </summary>
    public string Name { get; init; } = "";

    /// <summary>
    /// 获取凭据用途类型。
    /// </summary>
    public string Kind { get; init; } = "";

    /// <summary>
    /// 获取凭据是否已撤销。
    /// </summary>
    public bool IsRevoked { get; init; }

    /// <summary>
    /// 获取是否动态包含当前及未来所有频道。
    /// </summary>
    public bool AllChannels { get; init; }

    /// <summary>
    /// 获取是否动态包含当前及未来所有标签及未分类消息。
    /// </summary>
    public bool AllTags { get; init; }

    /// <summary>
    /// 获取显式授权的频道标识。
    /// </summary>
    public IReadOnlySet<string> ChannelIds { get; init; } = new HashSet<string>();

    /// <summary>
    /// 获取显式授权的标签标识。
    /// </summary>
    public IReadOnlySet<string> TagIds { get; init; } = new HashSet<string>();

    /// <summary>
    /// 获取凭据签发时间。
    /// </summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// 获取凭据撤销时间；未撤销时为 null。
    /// </summary>
    public DateTimeOffset? RevokedAt { get; init; }
}

/// <summary>
/// 表示凭据签发时仅返回一次的明文令牌。
/// </summary>
public sealed class IssuedCredential
{
    /// <summary>
    /// 获取已签发凭据的管理信息。
    /// </summary>
    public CredentialDefinition Credential { get; init; } = new();

    /// <summary>
    /// 获取只能在签发响应中查看的明文令牌。
    /// </summary>
    public string Token { get; init; } = "";
}

/// <summary>
/// 表示根据 Bearer 令牌解析出的有效凭据及其权限范围。
/// </summary>
public sealed class AuthenticatedCredential
{
    /// <summary>
    /// 获取稳定的凭据标识。
    /// </summary>
    public string Id { get; init; } = "";

    /// <summary>
    /// 获取凭据用途类型。
    /// </summary>
    public string Kind { get; init; } = "";

    /// <summary>
    /// 获取频道和标签授权范围。
    /// </summary>
    public CredentialScope Scope { get; init; } = new();
}
