using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using MessageBox.Core.Client;
using MessageBox.Core.Protocol;
using MessageBox.Core.Validation;
using Microsoft.Data.Sqlite;
using RobinCode.MessageBox.Client;

namespace MessageBox.Core.Storage;

/// <summary>
/// 原子保存桌面订阅、消息归属和游标，允许批次重放及同站多订阅去重；同时作为远程图片的持久缓存。
/// </summary>
public sealed class ClientStore : IImageCache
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
        CREATE TABLE IF NOT EXISTS client_image_blobs (
            sha1 TEXT PRIMARY KEY, data BLOB NOT NULL, expires_at INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS client_image_urls (
            url TEXT PRIMARY KEY, sha1 TEXT NOT NULL, expires_at INTEGER NOT NULL,
            FOREIGN KEY (sha1) REFERENCES client_image_blobs(sha1) ON DELETE CASCADE
        );
        CREATE TABLE IF NOT EXISTS client_message_images (
            station_id TEXT NOT NULL, message_id TEXT NOT NULL, sha1 TEXT NOT NULL,
            PRIMARY KEY (station_id, message_id, sha1),
            FOREIGN KEY (station_id, message_id) REFERENCES client_messages(station_id, id) ON DELETE CASCADE,
            FOREIGN KEY (sha1) REFERENCES client_image_blobs(sha1) ON DELETE CASCADE
        );
        CREATE INDEX IF NOT EXISTS ix_client_image_urls_sha1 ON client_image_urls(sha1);
        CREATE INDEX IF NOT EXISTS ix_client_message_images_sha1 ON client_message_images(sha1);
        CREATE TABLE IF NOT EXISTS client_station_logos (
            station_id TEXT PRIMARY KEY, sha1 TEXT NOT NULL, data BLOB NOT NULL
        );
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
        MigrateChannelNotifications(connection);
    }

    /// <summary>
    /// 首次创建频道通知表时，将旧订阅的设置复制到当时已知的频道；后续新频道不继承。
    /// </summary>
    /// <param name="connection">已打开的客户端数据库连接。</param>
    private static void MigrateChannelNotifications(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction(deferred: false);
        if (
            connection.QuerySingle<long>(
                "SELECT count(*) FROM sqlite_schema WHERE type = 'table' AND name = 'client_channel_notifications';",
                transaction: transaction
            ) != 0
        )
            return;

        connection.Execute(
            """
            CREATE TABLE client_channel_notifications (
                subscription_id TEXT NOT NULL, channel_id TEXT NOT NULL,
                enabled INTEGER NOT NULL, tags TEXT NOT NULL,
                PRIMARY KEY (subscription_id, channel_id),
                FOREIGN KEY (subscription_id) REFERENCES client_subscriptions(id) ON DELETE CASCADE
            );
            """,
            transaction: transaction
        );
        if (
            connection.QuerySingle<long>(
                "SELECT count(*) FROM pragma_table_info('client_subscriptions') WHERE name IN ('notify_enabled', 'notify_tags');",
                transaction: transaction
            ) == 2
        )
            connection.Execute(
                """
                INSERT INTO client_channel_notifications (subscription_id, channel_id, enabled, tags)
                SELECT s.id, json_extract(channel.value, '$.id'), s.notify_enabled, s.notify_tags
                FROM client_subscriptions AS s, json_each(s.info_json, '$.channels') AS channel
                WHERE s.notify_enabled <> 0 OR s.notify_tags <> '[]';
                """,
                transaction: transaction
            );
        transaction.Commit();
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
    /// 读取指定订阅已保存的频道通知设置；没有记录的频道默认关闭。
    /// </summary>
    /// <param name="subscriptionId">本地订阅标识。</param>
    /// <returns>按频道标识索引的通知设置。</returns>
    public IReadOnlyDictionary<string, ChannelNotificationSettings> GetChannelNotifications(
        string subscriptionId
    )
    {
        using var connection = Open();
        return connection
            .Query<ChannelNotificationRow>(
                """
                SELECT channel_id AS ChannelId, enabled AS Enabled, tags AS TagsJson
                FROM client_channel_notifications WHERE subscription_id = @SubscriptionId;
                """,
                new { SubscriptionId = subscriptionId }
            )
            .ToDictionary(
                row => row.ChannelId,
                row => new ChannelNotificationSettings(
                    row.Enabled,
                    new HashSet<string>(
                        JsonSerializer.Deserialize(
                            row.TagsJson,
                            ClientJsonContext.Default.StringArray
                        ) ?? throw new JsonException("本地通知标签为空。"),
                        StringComparer.Ordinal
                    )
                ),
                StringComparer.Ordinal
            );
    }

    /// <summary>
    /// 修改指定频道的系统通知设置，立即对后续消息生效。
    /// </summary>
    /// <param name="subscriptionId">本地订阅标识。</param>
    /// <param name="channelId">目标频道标识。</param>
    /// <param name="enabled">是否开启系统通知。</param>
    /// <param name="tags">通知标签，只能是该频道的授权标签或已授权的未分类。</param>
    public void UpdateChannelNotification(
        string subscriptionId,
        string channelId,
        bool enabled,
        IEnumerable<string> tags
    )
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        string infoJson = connection.QuerySingleOrDefault<string>(
            "SELECT info_json FROM client_subscriptions WHERE id = @SubscriptionId;",
            new { SubscriptionId = subscriptionId },
            transaction
        ) ?? throw new InvalidOperationException("订阅不存在。");
        SubscriptionInfo info = LocalSubscription.ParseInfo(infoJson);
        SubscriptionChannel channel = info.Channels.FirstOrDefault(item => item.Id == channelId)
            ?? throw new ArgumentException("频道不在订阅范围内。", nameof(channelId));
        var allowed = info.GetChannelTags(channel)
            .Select(tag => tag.Id)
            .ToHashSet(StringComparer.Ordinal);
        if (info.IncludesUncategorized)
            allowed.Add(MessageLimits.UncategorizedTagId);
        string[] values = tags.Distinct(StringComparer.Ordinal).ToArray();
        foreach (string tag in values)
        {
            if (!allowed.Contains(tag))
                throw new ArgumentException($"通知标签不在频道授权范围内：{tag}", nameof(tags));
        }
        string tagsJson = JsonSerializer.Serialize(values, ClientJsonContext.Default.StringArray);
        connection.Execute(
            """
            INSERT INTO client_channel_notifications (subscription_id, channel_id, enabled, tags)
            VALUES (@SubscriptionId, @ChannelId, @Enabled, @Tags)
            ON CONFLICT (subscription_id, channel_id) DO UPDATE SET enabled = excluded.enabled, tags = excluded.tags;
            """,
            new
            {
                SubscriptionId = subscriptionId,
                ChannelId = channelId,
                Enabled = enabled,
                Tags = tagsJson,
            },
            transaction
        );
        transaction.Commit();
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
                    cursor AS Cursor, initialized AS IsInitialized, revoked AS IsRevoked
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
    /// <returns>新建的本地标识。</returns>
    public string AddSubscription(
        SubscriptionLink link,
        SubscriptionInfo info,
        string name,
        string protectedToken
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
            INSERT INTO client_subscriptions (id, station_id, credential_id, name, base_address, protected_token, info_json)
            VALUES (@Id, @StationId, @CredentialId, @Name, @BaseAddress, @ProtectedToken, @InfoJson);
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
                || message.Revision < 1
                || message.Deleted && (message.Content.Length != 0 || message.Tags.Count != 0)
            )
            {
                throw new InvalidDataException("消息批次包含无效标识或乱序消息。");
            }
            previous = message.Sequence;
        }

        long receiptCutoff = _clock
            .GetUtcNow()
            .AddDays(-GetSettings().RetentionDays)
            .ToUnixTimeMilliseconds();
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        string stationId = connection.QuerySingle<string>(
            "SELECT station_id FROM client_subscriptions WHERE id = @Id;",
            new { Id = subscriptionId },
            transaction
        );
        foreach (MessageEnvelope message in batch.Messages)
        {
            ClientMessageRow? existing = connection.QuerySingleOrDefault<ClientMessageRow>(
                """
                SELECT station_id AS StationId, payload AS Payload, received_at AS ReceivedAt
                FROM client_messages WHERE station_id = @StationId AND id = @MessageId;
                """,
                new { StationId = stationId, MessageId = message.Id },
                transaction
            );
            MessageEnvelope? cached = existing is null
                ? null
                : JsonSerializer.Deserialize(
                    existing.Payload,
                    ClientJsonContext.Default.MessageEnvelope
                ) ?? throw new JsonException("本地消息为空。");
            if (message.Deleted)
            {
                if (cached is not null && message.Revision > cached.Revision)
                {
                    DeleteMessageImageReferences(connection, transaction, stationId, message.Id);
                    connection.Execute(
                        "DELETE FROM client_messages WHERE station_id = @StationId AND id = @MessageId;",
                        new { StationId = stationId, MessageId = message.Id },
                        transaction
                    );
                }
                continue;
            }

            if (cached is not null && message.Revision <= cached.Revision)
            {
                connection.Execute(
                    """
                    INSERT OR IGNORE INTO client_message_subscriptions
                        (subscription_id, station_id, message_id)
                    VALUES (@SubscriptionId, @StationId, @MessageId);
                    """,
                    new
                    {
                        SubscriptionId = subscriptionId,
                        StationId = stationId,
                        MessageId = message.Id,
                    },
                    transaction
                );
                continue;
            }

            if (cached is null && message.CreatedAt.ToUnixTimeMilliseconds() < receiptCutoff)
                continue;

            if (cached is not null)
            {
                DeleteMessageImageReferences(connection, transaction, stationId, message.Id);
            }
            string payload = JsonSerializer.Serialize(
                message,
                ClientJsonContext.Default.MessageEnvelope
            );
            connection.Execute(
                """
                INSERT INTO client_messages (station_id, id, channel_id, sequence, created_at, received_at, payload)
                VALUES (@StationId, @Id, @ChannelId, @Sequence, @CreatedAt, @ReceivedAt, @Payload)
                ON CONFLICT (station_id, id) DO UPDATE SET
                    channel_id = excluded.channel_id, sequence = excluded.sequence,
                    created_at = excluded.created_at, payload = excluded.payload;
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
                    ReceivedAt = existing?.ReceivedAt
                        ?? _clock.GetUtcNow().ToUnixTimeMilliseconds(),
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
    /// 删除订阅及其本地消息；仍被同站其他订阅引用的消息保留，仅被本订阅引用的消息与图片随之清理，
    /// 该站不再有订阅时同时删除站点 logo。
    /// </summary>
    /// <param name="id">本地订阅标识。</param>
    /// <returns>订阅存在并已删除时返回 true。</returns>
    public bool DeleteSubscription(string id)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        string? stationId = connection.QuerySingleOrDefault<string>(
            "SELECT station_id FROM client_subscriptions WHERE id = @Id;",
            new { Id = id },
            transaction
        );
        if (stationId is null)
            return false;
        var parameters = new { Id = id, StationId = stationId };
        connection.Execute(
            "DELETE FROM client_message_subscriptions WHERE subscription_id = @Id;",
            parameters,
            transaction
        );
        // 先删图片再删消息：此时仍能区分“失去归属的消息”与“保留的消息”的引用。
        connection.Execute(
            """
            DELETE FROM client_image_blobs WHERE sha1 IN (
                SELECT i.sha1 FROM client_message_images i JOIN client_messages m
                    ON m.station_id = i.station_id AND m.id = i.message_id
                WHERE m.station_id = @StationId AND NOT EXISTS (
                    SELECT 1 FROM client_message_subscriptions s
                    WHERE s.station_id = m.station_id AND s.message_id = m.id))
              AND NOT EXISTS (
                SELECT 1 FROM client_message_images o JOIN client_messages k
                    ON k.station_id = o.station_id AND k.id = o.message_id
                WHERE o.sha1 = client_image_blobs.sha1 AND EXISTS (
                    SELECT 1 FROM client_message_subscriptions s
                    WHERE s.station_id = k.station_id AND s.message_id = k.id));
            """,
            parameters,
            transaction
        );
        connection.Execute(
            """
            DELETE FROM client_messages WHERE station_id = @StationId AND NOT EXISTS (
                SELECT 1 FROM client_message_subscriptions s
                WHERE s.station_id = client_messages.station_id AND s.message_id = client_messages.id);
            """,
            parameters,
            transaction
        );
        connection.Execute(
            "DELETE FROM client_subscriptions WHERE id = @Id;",
            parameters,
            transaction
        );
        connection.Execute(
            """
            DELETE FROM client_station_logos WHERE station_id = @StationId
              AND NOT EXISTS (SELECT 1 FROM client_subscriptions WHERE station_id = @StationId);
            """,
            parameters,
            transaction
        );
        transaction.Commit();
        return true;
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
    /// 清理本地接收时间超过保留期限的消息，不回退订阅游标；
    /// 同时删除这些消息引用、且不再被其它消息引用的缓存图片。
    /// </summary>
    /// <param name="retentionDays">大于零的本地保留天数，默认 90 天。</param>
    /// <returns>实际删除的消息数。</returns>
    public int DeleteExpired(int retentionDays = 90)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(retentionDays);
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var cutoff = new
        {
            Cutoff = _clock.GetUtcNow().AddDays(-retentionDays).ToUnixTimeMilliseconds(),
        };
        // 先删图片再删消息：此时仍能区分“即将删除的消息”与“保留的消息”的引用。
        connection.Execute(
            """
            DELETE FROM client_image_blobs WHERE sha1 IN (
                SELECT i.sha1 FROM client_message_images i JOIN client_messages m
                    ON m.station_id = i.station_id AND m.id = i.message_id
                WHERE m.received_at < @Cutoff)
              AND NOT EXISTS (
                SELECT 1 FROM client_message_images o JOIN client_messages k
                    ON k.station_id = o.station_id AND k.id = o.message_id
                WHERE o.sha1 = client_image_blobs.sha1 AND k.received_at >= @Cutoff);
            """,
            cutoff,
            transaction
        );
        int deleted = connection.Execute(
            "DELETE FROM client_messages WHERE received_at < @Cutoff;",
            cutoff,
            transaction
        );
        transaction.Commit();
        return deleted;
    }

    /// <inheritdoc/>
    public CachedImage? Find(string url)
    {
        using var connection = Open();
        ClientImageRow? row = connection.QuerySingleOrDefault<ClientImageRow>(
            """
            SELECT b.sha1 AS Sha1, b.data AS Data FROM client_image_urls u
            JOIN client_image_blobs b ON b.sha1 = u.sha1
            WHERE u.url = @Url AND u.expires_at > @Now;
            """,
            new { Url = url, Now = _clock.GetUtcNow().ToUnixTimeMilliseconds() }
        );
        return row is null ? null : new CachedImage(row.Sha1, row.Data);
    }

    /// <inheritdoc/>
    public string Save(string url, byte[] data, TimeSpan lifetime)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lifetime, TimeSpan.Zero);
        if (lifetime > ImageCachePolicy.MaximumLifetime)
        {
            lifetime = ImageCachePolicy.MaximumLifetime;
        }

        // SHA1 仅作内容去重键，不用于安全校验。
#pragma warning disable CA5350
        string sha1 = Convert.ToHexStringLower(SHA1.HashData(data));
#pragma warning restore CA5350
        long expiresAt = _clock.GetUtcNow().Add(lifetime).ToUnixTimeMilliseconds();
        using var connection = Open();
        // Dapper 会把 byte[] 当作列表展开，BLOB 参数需直接绑定。
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO client_image_blobs (sha1, data, expires_at) VALUES ($sha1, $data, $expires)
            ON CONFLICT (sha1) DO UPDATE SET expires_at = MAX(expires_at, excluded.expires_at);
            INSERT INTO client_image_urls (url, sha1, expires_at) VALUES ($url, $sha1, $expires)
            ON CONFLICT (url) DO UPDATE SET sha1 = excluded.sha1, expires_at = excluded.expires_at;
            """;
        command.Parameters.AddWithValue("$url", url);
        command.Parameters.AddWithValue("$sha1", sha1);
        command.Parameters.Add("$data", SqliteType.Blob).Value = data;
        command.Parameters.AddWithValue("$expires", expiresAt);
        using var transaction = connection.BeginTransaction(deferred: false);
        command.Transaction = transaction;
        command.ExecuteNonQuery();
        transaction.Commit();
        return sha1;
    }

    /// <inheritdoc/>
    public void AddReference(ImageOwner owner, string sha1)
    {
        using var connection = Open();
        connection.Execute(
            """
            INSERT OR IGNORE INTO client_message_images (station_id, message_id, sha1)
            SELECT @StationId, @MessageId, @Sha1
            WHERE EXISTS (SELECT 1 FROM client_messages WHERE station_id = @StationId AND id = @MessageId)
              AND EXISTS (SELECT 1 FROM client_image_blobs WHERE sha1 = @Sha1);
            """,
            new
            {
                owner.StationId,
                owner.MessageId,
                Sha1 = sha1,
            }
        );
    }

    /// <summary>
    /// 删除过期的地址映射与图片；被删除图片的消息引用随之级联删除，再次显示时重新下载。
    /// </summary>
    /// <returns>删除的图片数。</returns>
    public int DeleteExpiredImages()
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var now = new { Now = _clock.GetUtcNow().ToUnixTimeMilliseconds() };
        connection.Execute(
            "DELETE FROM client_image_urls WHERE expires_at <= @Now;",
            now,
            transaction
        );
        int deleted = connection.Execute(
            "DELETE FROM client_image_blobs WHERE expires_at <= @Now;",
            now,
            transaction
        );
        transaction.Commit();
        return deleted;
    }

    /// <inheritdoc/>
    /// <remarks>消息站 logo 单独保存，不受影响；清空后尝试压缩数据库以释放磁盘空间。</remarks>
    public int Clear()
    {
        using var connection = Open();
        int deleted;
        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            connection.Execute("DELETE FROM client_image_urls;", transaction: transaction);
            connection.Execute("DELETE FROM client_message_images;", transaction: transaction);
            deleted = connection.Execute(
                "DELETE FROM client_image_blobs;",
                transaction: transaction
            );
            transaction.Commit();
        }

        try
        {
            connection.Execute("VACUUM;");
        }
        // 数据库正被同步占用时跳过压缩，空闲页会在之后的写入中复用。
        catch (SqliteException) { }

        return deleted;
    }

    /// <summary>
    /// 删除指定消息的图片引用，并清理已不再被其他消息引用的图片内容。
    /// </summary>
    /// <param name="connection">当前批次连接。</param>
    /// <param name="transaction">保护批次原子性的事务。</param>
    /// <param name="stationId">消息站标识。</param>
    /// <param name="messageId">稳定消息标识。</param>
    private static void DeleteMessageImageReferences(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string stationId,
        string messageId
    )
    {
        string[] hashes = connection
            .Query<string>(
                """
                SELECT sha1 FROM client_message_images
                WHERE station_id = @StationId AND message_id = @MessageId;
                """,
                new { StationId = stationId, MessageId = messageId },
                transaction
            )
            .ToArray();
        connection.Execute(
            "DELETE FROM client_message_images WHERE station_id = @StationId AND message_id = @MessageId;",
            new { StationId = stationId, MessageId = messageId },
            transaction
        );
        foreach (string sha1 in hashes)
        {
            connection.Execute(
                """
                DELETE FROM client_image_blobs
                WHERE sha1 = @Sha1
                  AND NOT EXISTS (
                      SELECT 1 FROM client_message_images WHERE sha1 = @Sha1
                  );
                """,
                new { Sha1 = sha1 },
                transaction
            );
        }
    }

    /// <summary>
    /// 读取消息站 logo 缓存。
    /// </summary>
    /// <param name="stationId">消息站标识。</param>
    /// <returns>已缓存的 logo；尚未下载时返回 null。</returns>
    public CachedImage? GetStationLogo(string stationId)
    {
        using var connection = Open();
        ClientImageRow? row = connection.QuerySingleOrDefault<ClientImageRow>(
            "SELECT sha1 AS Sha1, data AS Data FROM client_station_logos WHERE station_id = @StationId;",
            new { StationId = stationId }
        );
        return row is null ? null : new CachedImage(row.Sha1, row.Data);
    }

    /// <summary>
    /// 校验并保存消息站 logo，替换该站之前的缓存。
    /// </summary>
    /// <param name="stationId">消息站标识。</param>
    /// <param name="data">下载的 logo 字节。</param>
    /// <returns>保存内容的 SHA1。</returns>
    /// <exception cref="Validation.MessageValidationException">内容不是受支持的 logo 时抛出。</exception>
    public string SaveStationLogo(string stationId, byte[] data)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stationId);
        StationLogo logo = StationLogo.Create(data);
        using var connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO client_station_logos (station_id, sha1, data) VALUES ($station, $sha1, $data)
            ON CONFLICT (station_id) DO UPDATE SET sha1 = excluded.sha1, data = excluded.data;
            """;
        command.Parameters.AddWithValue("$station", stationId);
        command.Parameters.AddWithValue("$sha1", logo.Sha1);
        command.Parameters.Add("$data", SqliteType.Blob).Value = logo.Data;
        command.ExecuteNonQuery();
        return logo.Sha1;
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
/// 为 Dapper AOT 提供频道通知设置的行映射。
/// </summary>
internal sealed class ChannelNotificationRow
{
    /// <summary>
    /// 获取或设置频道标识。
    /// </summary>
    public string ChannelId { get; set; } = "";

    /// <summary>
    /// 获取或设置通知开关。
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// 获取或设置通知标签的 JSON 数组。
    /// </summary>
    public string TagsJson { get; set; } = "[]";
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

    /// <summary>
    /// 获取或设置消息首次写入本地缓存的接收时间。
    /// </summary>
    public long ReceivedAt { get; set; }
}

/// <summary>
/// 为 Dapper AOT 提供可见的缓存图片行映射。
/// </summary>
internal sealed class ClientImageRow
{
    /// <summary>
    /// 获取或设置图片内容的 SHA1。
    /// </summary>
    public string Sha1 { get; set; } = "";

    /// <summary>
    /// 获取或设置图片原始字节。
    /// </summary>
    public byte[] Data { get; set; } = [];
}
