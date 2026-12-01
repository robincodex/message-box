namespace MessageBox.Server;

/// <summary>
/// 表示管理端提交的站点展示名称和保留期限。
/// </summary>
public sealed class UpdateSettingsRequest
{
    /// <summary>
    /// 获取或初始化消息站展示名称。
    /// </summary>
    public string Name { get; init; } = "";

    /// <summary>
    /// 获取或初始化消息站保留天数。
    /// </summary>
    public int RetentionDays { get; init; }
}

/// <summary>
/// 表示管理端提交的频道或标签名称。
/// </summary>
public sealed class SaveDirectoryEntryRequest
{
    /// <summary>
    /// 获取或初始化目录项显示名称。
    /// </summary>
    public string Name { get; init; } = "";
}

/// <summary>
/// 表示管理端提交的频道标签分配。
/// </summary>
public sealed class SetChannelTagsRequest
{
    /// <summary>
    /// 获取或初始化频道允许使用的标签标识。
    /// </summary>
    public IReadOnlyList<string> TagIds { get; init; } = [];
}

/// <summary>
/// 表示管理端签发或修改凭据时提交的授权范围。
/// </summary>
public sealed class SaveCredentialRequest
{
    /// <summary>
    /// 获取或初始化凭据显示名称。
    /// </summary>
    public string Name { get; init; } = "";

    /// <summary>
    /// 获取或初始化凭据用途类型。
    /// </summary>
    public string Kind { get; init; } = "";

    /// <summary>
    /// 获取或初始化是否动态包含全部当前及未来频道。
    /// </summary>
    public bool AllChannels { get; init; }

    /// <summary>
    /// 获取或初始化显式授权的频道标识。
    /// </summary>
    public IReadOnlyList<string> ChannelIds { get; init; } = [];

    /// <summary>
    /// 获取或初始化是否动态包含全部当前及未来标签。
    /// </summary>
    public bool AllTags { get; init; }

    /// <summary>
    /// 获取或初始化显式授权的标签标识；`uncategorized` 授予无标签消息权限。
    /// </summary>
    public IReadOnlyList<string> TagIds { get; init; } = [];
}
