using System.Text.Json;
using Dapper;
using MessageBox.Core.Client;
using MessageBox.Core.Protocol;
using MessageBox.Core.Validation;
using Microsoft.Data.Sqlite;

namespace MessageBox.Core.Storage;

/// <summary>
/// 原子保存桌面订阅、消息归属和游标，允许批次重放及同站多订阅去重。
/// </summary>
public sealed class ClientStore
{
    /// <summary>
    /// 获取本地缓存结构；客户端表名前缀用于避免与站端数据库混淆。
    /// </summary>
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS client_subscriptions (
            id TEXT PRIMARY KEY, station_id TEXT NOT NULL, credential_id TEXT NOT NULL,
            name TEXT NOT NULL, base_address TEXT NOT NULL, protected_token TEXT NOT NULL,
            info_json TEXT NOT NULL, cursor INTEGER NOT NULL DEFAULT 0,
            initialized INTEGER NOT NULL DEFAULT 0, revoked INTEGER NOT NULL DEFAULT 0,
            notify_enabled INTEGER NOT NULL DEFAULT 0, notify_tags TEXT NOT NULL DEFAULT '[]',
            UNIQUE (station_id, credential_id)
        );
        CREATE TABLE IF NOT EXISTS client_settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS client_messages (
            station_id TEXT NOT NULL, id TEXT NOT NULL, channel_id TEXT NOT NULL,
            sequence INTEGER NOT NULL, created_at INTEGER NOT NULL, received_at INTEGER NOT NULL,
            payload TEXT NOT NULL, PRIMARY KEY (station_id, id)
        );
        CREATE TABLE IF NOT EXISTS client_message_subscriptions (
            subscription_id TEXT NOT NULL, station_id TEXT NOT NULL, message_id TEXT NOT NULL,
            PRIMARY KEY (subscription_id, station_id, message_id),
            FOREIGN KEY (subscription_id) REFERENCES client_subscriptions(id),
            FOREIGN KEY (station_id, message_id) REFERENCES client_messages(station_id, id) ON DELETE CASCADE
        );
        CREATE INDEX IF NOT EXISTS ix_client_message_order ON client_messages(created_at, sequence);
        """;

    /// <summary>
    /// 获取关闭连接后不保留文件句柄的 SQLite 配置。
    /// </summary>
    private readonly string _connectionString;

    /// <summary>
    /// 获取判断本地保留期限的时钟。
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 创建或打开客户端缓存。
    /// </summary>
    /// <param name="databasePath">客户端专用数据库路径。</param>
    /// <param name="clock">可选测试时钟。</param>
    public ClientStore(string databasePath, TimeProvider? clock = null)
    {
        string path = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            ForeignKeys = true,
            Pooling = false,
            DefaultTimeout = 5,
        }.ToString();
        _clock = clock ?? TimeProvider.System;
        using var connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = Schema;
        command.ExecuteNonQuery();
        // 旧版本数据库缺少通知列时补齐，默认关闭通知。
        if (
            connection.QuerySingle<long>(
                "SELECT count(*) FROM pragma_table_info('client_subscriptions') WHERE name = 'notify_enabled';"
            ) == 0
        )
        {
            connection.Execute(
                """
                ALTER TABLE client_subscriptions ADD COLUMN notify_enabled INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE client_subscriptions ADD COLUMN notify_tags TEXT NOT NULL DEFAULT '[]';
                """
            );
        }
    }

    /// <summary>
    /// 读取客户端偏好，未保存过时返回默认值。
    /// </summary>
    /// <returns>经过校验的偏好。</returns>
    public ClientSettings GetSettings()
    {
        using var connection = Open();
        string? json = connection.QuerySingleOrDefault<string>(
            "SELECT value FROM client_settings WHERE key = 'app';"
        );
        if (json is null)
            return new ClientSettings();
        ClientSettings settings = JsonSerializer.Deserialize(
            json,
            ClientJsonContext.Default.ClientSettings
        ) ?? throw new JsonException("本地偏好为空。");
        settings.Validate();
        return settings;
    }

    /// <summary>
    /// 校验并保存客户端偏好。
    /// </summary>
    /// <param name="settings">新的偏好。</param>
    public void SaveSettings(ClientSettings settings)
    {
        settings.Validate();
        string json = JsonSerializer.Serialize(settings, ClientJsonContext.Default.ClientSettings);
        using var connection = Open();
        connection.Execute(
            """
            INSERT INTO client_settings (key, value) VALUES ('app', @Json)
            ON CONFLICT (key) DO UPDATE SET value = excluded.value;
            """,
            new { Json = json }
        );
    }

    /// <summary>
    /// 修改订阅的系统通知设置，立即对后续消息生效。
    /// </summary>
    /// <param name="id">本地订阅标识。</param>
    /// <param name="enabled">是否开启系统通知。</param>
    /// <param name="tags">通知标签，只能是订阅授权标签或未分类。</param>
    public void UpdateNotification(string id, bool enabled, IEnumerable<string> tags)
    {
        LocalSubscription subscription = GetSubscriptions().SingleOrDefault(item => item.Id == id)
            ?? throw new InvalidOperationException("订阅不存在。");
        string tagsJson = NotificationTagsJson(subscription.Info, tags);
        using var connection = Open();
        connection.Execute(
            "UPDATE client_subscriptions SET notify_enabled = @Enabled, notify_tags = @Tags WHERE id = @Id;",
            new
            {
                Id = id,
                Enabled = enabled,
                Tags = tagsJson,
            }
        );
    }

    /// <summary>
    /// 校验通知标签属于订阅范围，并序列化为去重后的 JSON 数组。
    /// </summary>
    /// <param name="info">订阅授权目录。</param>
    /// <param name="tags">待保存的通知标签。</param>
    /// <returns>JSON 数组。</returns>
    private static string NotificationTagsJson(SubscriptionInfo info, IEnumerable<string> tags)
    {
        string[] values = tags.Distinct(StringComparer.Ordinal).ToArray();
        foreach (string tag in values)
        {
            bool allowed =
                tag == MessageLimits.UncategorizedTagId
                    ? info.IncludesUncategorized
                    : info.Tags.Any(item => item.Id == tag);
            if (!allowed)
                throw new ArgumentException($"通知标签不在订阅范围内：{tag}", nameof(tags));
        }
        return JsonSerializer.Serialize(values, ClientJsonContext.Default.StringArray);
    }

    /// <summary>
    /// 读取所有订阅，包括失效但仍保留本地消息的订阅。
    /// </summary>
    /// <returns>按名称排序的订阅快照。</returns>
    public IReadOnlyList<LocalSubscription> GetSubscriptions()
    {
        using var connection = Open();
        return connection
            .Query<LocalSubscription>(
                """
                SELECT id AS Id, station_id AS StationId, credential_id AS CredentialId, name AS Name,
                    base_address AS BaseAddress, protected_token AS ProtectedToken, info_json AS InfoJson,
                    cursor AS Cursor, initialized AS IsInitialized, revoked AS IsRevoked,
                    notify_enabled AS NotifyEnabled, notify_tags AS NotifyTagsJson
                FROM client_subscriptions ORDER BY name, id;
                """
            )
            .AsList();
    }

    /// <summary>
    /// 确认订阅后保存授权目录和平台密文，不允许重复添加同一站点凭据。
    /// </summary>
    /// <param name="link">不含 URI 片段的连接配置。</param>
    /// <param name="info">经过服务端认证取得的预览。</param>
    /// <param name="name">用户确认的本地名称。</param>
    /// <param name="protectedToken">平台加密后的令牌。</param>
    /// <param name="notify">是否开启系统通知，默认关闭。</param>
    /// <param name="notifyTags">通知标签，只能是订阅授权标签或未分类。</param>
    /// <returns>新建的本地标识。</returns>
    public string AddSubscription(
        SubscriptionLink link,
        SubscriptionInfo info,
        string name,
        string protectedToken,
        bool notify = false,
        IEnumerable<string>? notifyTags = null
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(info.StationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(info.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedToken);
        if (name.Trim().Length > 120)
        {
            throw new ArgumentException("订阅名称不能超过 120 个字符。", nameof(name));
        }
        string notifyTagsJson = NotificationTagsJson(info, notifyTags ?? []);

        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (
            connection.QuerySingle<long>(
                "SELECT count(*) FROM client_subscriptions WHERE station_id = @StationId AND credential_id = @Id;",
                new { info.StationId, info.Id },
                transaction
            ) != 0
        )
        {
            throw new InvalidOperationException("已经添加过此订阅。");
        }

        string id = Guid.NewGuid().ToString("N");
        // 显式 string 保证 Dapper 生成器不依赖另一个生成器的输出。
        string infoJson = JsonSerializer.Serialize(
            info,
            ClientJsonContext.Default.SubscriptionInfo
        );
        connection.Execute(
            """
            INSERT INTO client_subscriptions (id, station_id, credential_id, name, base_address, protected_token, info_json, notify_enabled, notify_tags)
            VALUES (@Id, @StationId, @CredentialId, @Name, @BaseAddress, @ProtectedToken, @InfoJson, @Notify, @NotifyTags);
            """,
            new
            {
                Id = id,
                info.StationId,
                CredentialId = info.Id,
                Name = name.Trim(),
                BaseAddress = link.BaseUri.AbsoluteUri,
                ProtectedToken = protectedToken,
                InfoJson = infoJson,
                Notify = notify,
                NotifyTags = notifyTagsJson,
            },
            transaction
        );
        transaction.Commit();
        return id;
    }

    /// <summary>
    /// 在同一事务中保存完整批次、订阅归属与游标；任何一条无效则全部回滚。
    /// </summary>
    /// <param name="subscriptionId">本地订阅标识。</param>
    /// <param name="batch">来自首次同步、补发或实时推送的有序批次。</param>
    public void ApplyBatch(string subscriptionId, MessageSyncBatch batch)
    {
        if (batch.NextCursor < 0 || batch.Messages.Count > MessageLimits.MaximumBatchSize)
        {
            throw new InvalidDataException("消息批次的游标或数量不合法。");
        }

        long previous = 0;
        foreach (MessageEnvelope message in batch.Messages)
        {
            if (
                string.IsNullOrWhiteSpace(message.Id)
                || string.IsNullOrWhiteSpace(message.ChannelId)
                || message.Sequence <= previous
                || message.Sequence > batch.NextCursor
            )
            {
                throw new InvalidDataException("消息批次包含无效标识或乱序消息。");
            }
            previous = message.Sequence;
        }

        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        string stationId = connection.QuerySingle<string>(
            "SELECT station_id FROM client_subscriptions WHERE id = @Id;",
            new { Id = subscriptionId },
            transaction
        );
        foreach (MessageEnvelope message in batch.Messages)
        {
            string payload = JsonSerializer.Serialize(
                message,
                ClientJsonContext.Default.MessageEnvelope
            );
            connection.Execute(
                """
                INSERT OR IGNORE INTO client_messages (station_id, id, channel_id, sequence, created_at, received_at, payload)
                VALUES (@StationId, @Id, @ChannelId, @Sequence, @CreatedAt, @ReceivedAt, @Payload);
                INSERT OR IGNORE INTO client_message_subscriptions (subscription_id, station_id, message_id)
                VALUES (@SubscriptionId, @StationId, @Id);
                """,
                new
                {
                    StationId = stationId,
                    message.Id,
                    message.ChannelId,
                    message.Sequence,
                    CreatedAt = message.CreatedAt.ToUnixTimeMilliseconds(),
                    ReceivedAt = _clock.GetUtcNow().ToUnixTimeMilliseconds(),
                    Payload = payload,
                    SubscriptionId = subscriptionId,
                },
                transaction
            );
        }

        connection.Execute(
            "UPDATE client_subscriptions SET cursor = MAX(cursor, @Cursor), initialized = 1 WHERE id = @Id;",
            new { Cursor = batch.NextCursor, Id = subscriptionId },
            transaction
        );
        transaction.Commit();
    }

    /// <summary>
    /// 更新重连获取的目录，并确保目标仍是同一消息站和同一订阅。
    /// </summary>
    /// <param name="id">本地订阅标识。</param>
    /// <param name="info">本次服务端返回的授权目录。</param>
    public void UpdateInfo(string id, SubscriptionInfo info)
    {
        string infoJson = JsonSerializer.Serialize(
            info,
            ClientJsonContext.Default.SubscriptionInfo
        );
        using var connection = Open();
        int changed = connection.Execute(
            """
            UPDATE client_subscriptions SET info_json = @Json
            WHERE id = @Id AND station_id = @StationId AND credential_id = @CredentialId;
            """,
            new
            {
                Id = id,
                info.StationId,
                CredentialId = info.Id,
                Json = infoJson,
            }
        );
        if (changed != 1)
        {
            throw new InvalidDataException("消息站或订阅身份已改变，请检查连接地址。");
        }
    }

    /// <summary>
    /// 标记远端已拒绝认证，不删除已经下载的消息。
    /// </summary>
    /// <param name="id">本地订阅标识。</param>
    public void MarkRevoked(string id)
    {
        using var connection = Open();
        connection.Execute(
            "UPDATE client_subscriptions SET revoked = 1 WHERE id = @Id;",
            new { Id = id }
        );
    }

    /// <summary>
    /// 按订阅和频道查询本地消息；总览天然按站点和消息去重。
    /// </summary>
    /// <param name="subscriptionId">为空时查询全部订阅。</param>
    /// <param name="channelId">为空时查询全部频道。</param>
    /// <returns>按创建时间和序列倒序的完整消息。</returns>
    public IReadOnlyList<CachedMessage> GetMessages(
        string? subscriptionId = null,
        string? channelId = null
    )
    {
        using var connection = Open();
        return connection
            .Query<ClientMessageRow>(
                """
                SELECT m.station_id AS StationId, m.payload AS Payload FROM client_messages m
                WHERE (@ChannelId IS NULL OR m.channel_id = @ChannelId)
                  AND (@SubscriptionId IS NULL OR EXISTS (
                    SELECT 1 FROM client_message_subscriptions s WHERE s.subscription_id = @SubscriptionId
                      AND s.station_id = m.station_id AND s.message_id = m.id))
                ORDER BY m.created_at DESC, m.station_id, m.sequence DESC;
                """,
                new { SubscriptionId = subscriptionId, ChannelId = channelId }
            )
            .Select(row => new CachedMessage(
                row.StationId,
                JsonSerializer.Deserialize(row.Payload, ClientJsonContext.Default.MessageEnvelope)
                    ?? throw new JsonException("本地消息为空。")
            ))
            .ToArray();
    }

    /// <summary>
    /// 清理本地接收时间超过保留期限的消息，不回退订阅游标。
    /// </summary>
    /// <param name="retentionDays">大于零的本地保留天数，默认 90 天。</param>
    /// <returns>实际删除的消息数。</returns>
    public int DeleteExpired(int retentionDays = 90)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(retentionDays);
        using var connection = Open();
        return connection.Execute(
            "DELETE FROM client_messages WHERE received_at < @Cutoff;",
            new { Cutoff = _clock.GetUtcNow().AddDays(-retentionDays).ToUnixTimeMilliseconds() }
        );
    }

    /// <summary>
    /// 打开单次操作独占的 SQLite 连接，失败直接传播给调用者。
    /// </summary>
    /// <returns>已打开的连接。</returns>
    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }
}

/// <summary>
/// 为 Dapper AOT 提供可见的消息行映射。
/// </summary>
internal sealed class ClientMessageRow
{
    /// <summary>
    /// 获取或设置消息站标识。
    /// </summary>
    public string StationId { get; set; } = "";

    /// <summary>
    /// 获取或设置完整消息的 JSON。
    /// </summary>
    public string Payload { get; set; } = "";
}
