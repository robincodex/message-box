using System.Security.Cryptography;
using System.Text;
using Dapper;
using MessageBox.Core.Protocol;
using MessageBox.Core.Validation;
using Microsoft.Data.Sqlite;
using RobinCode.MessageBox.Client;

namespace MessageBox.Core.Storage;

/// <summary>
/// 持久化消息站目录、站点设置及可撤销的订阅和发送凭据。
/// </summary>
public sealed class StationStore
{
    /// <summary>
    /// 获取可重复应用的消息站管理结构。
    /// </summary>
    private const string SchemaSql = """
        CREATE TABLE IF NOT EXISTS station_identity (
            singleton_id INTEGER PRIMARY KEY CHECK (singleton_id = 1),
            id TEXT NOT NULL
        );
        INSERT OR IGNORE INTO station_identity (singleton_id, id)
        VALUES (1, lower(hex(randomblob(16))));
        CREATE TABLE IF NOT EXISTS station_settings (
            singleton_id INTEGER PRIMARY KEY CHECK (singleton_id = 1),
            name TEXT NOT NULL,
            retention_days INTEGER NOT NULL
        );
        INSERT OR IGNORE INTO station_settings (singleton_id, name, retention_days)
        VALUES (1, 'Message Station', 30);
        CREATE TABLE IF NOT EXISTS station_logo (
            singleton_id INTEGER PRIMARY KEY CHECK (singleton_id = 1),
            data BLOB NOT NULL,
            sha1 TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS channels (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            created_at_unix_ms INTEGER NOT NULL,
            updated_at_unix_ms INTEGER NOT NULL,
            deleted_at_unix_ms INTEGER
        );
        CREATE TABLE IF NOT EXISTS tags (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            created_at_unix_ms INTEGER NOT NULL,
            updated_at_unix_ms INTEGER NOT NULL,
            deleted_at_unix_ms INTEGER
        );
        CREATE TABLE IF NOT EXISTS channel_tags (
            channel_id TEXT NOT NULL,
            tag_id TEXT NOT NULL,
            PRIMARY KEY (channel_id, tag_id),
            FOREIGN KEY (channel_id) REFERENCES channels(id) ON DELETE CASCADE,
            FOREIGN KEY (tag_id) REFERENCES tags(id) ON DELETE CASCADE
        );
        CREATE TABLE IF NOT EXISTS credentials (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            kind TEXT NOT NULL CHECK (kind IN ('subscription', 'publisher')),
            token_hash TEXT NOT NULL UNIQUE,
            all_channels INTEGER NOT NULL,
            all_tags INTEGER NOT NULL,
            created_at_unix_ms INTEGER NOT NULL,
            revoked_at_unix_ms INTEGER
        );
        CREATE TABLE IF NOT EXISTS credential_channels (
            credential_id TEXT NOT NULL,
            channel_id TEXT NOT NULL,
            PRIMARY KEY (credential_id, channel_id),
            FOREIGN KEY (credential_id) REFERENCES credentials(id) ON DELETE CASCADE,
            FOREIGN KEY (channel_id) REFERENCES channels(id) ON DELETE CASCADE
        );
        CREATE TABLE IF NOT EXISTS credential_tags (
            credential_id TEXT NOT NULL,
            tag_id TEXT NOT NULL,
            PRIMARY KEY (credential_id, tag_id),
            FOREIGN KEY (credential_id) REFERENCES credentials(id) ON DELETE CASCADE
        );
        """;

    /// <summary>
    /// 获取读取频道当前有效标签分配的查询，已删除标签不会出现在结果中。
    /// </summary>
    private const string ActiveChannelTagsSql = """
        SELECT ct.tag_id FROM channel_tags ct
        JOIN tags t ON t.id = ct.tag_id AND t.deleted_at_unix_ms IS NULL
        WHERE ct.channel_id = @ChannelId ORDER BY ct.tag_id;
        """;

    /// <summary>
    /// 获取消息站管理操作使用的 SQLite 连接字符串。
    /// </summary>
    private readonly string _connectionString;

    /// <summary>
    /// 获取生成目录时间戳和令牌时间所用的时钟。
    /// </summary>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// 打开共享消息数据库并确保管理表结构存在。
    /// </summary>
    /// <param name="databasePath">消息站 SQLite 数据库路径。</param>
    /// <param name="timeProvider">可选的时间提供程序，供测试控制时间。</param>
    public StationStore(string databasePath, TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        string fullPath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            DefaultTimeout = 5,
            ForeignKeys = true,
            Pooling = false,
        }.ToString();
        _timeProvider = timeProvider ?? TimeProvider.System;

        using var connection = OpenConnection();
        connection.Execute(SchemaSql);
        EnsureSoftDeleteColumn(connection, "channels");
        EnsureSoftDeleteColumn(connection, "tags");
    }

    /// <summary>
    /// 为旧版数据库中的目录表补充软删除时间列。
    /// </summary>
    /// <param name="connection">已打开的数据库连接。</param>
    /// <param name="table">固定的目录表名。</param>
    private static void EnsureSoftDeleteColumn(SqliteConnection connection, string table)
    {
        bool exists = connection
            .Query<string>($"SELECT name FROM pragma_table_info('{table}');")
            .Contains("deleted_at_unix_ms", StringComparer.Ordinal);
        if (!exists)
        {
            connection.Execute($"ALTER TABLE {table} ADD COLUMN deleted_at_unix_ms INTEGER;");
        }
    }

    /// <summary>
    /// 获取当前消息站名称及消息保留期限。
    /// </summary>
    /// <returns>持久化的消息站设置。</returns>
    public StationSettings GetSettings()
    {
        using var connection = OpenConnection();
        return connection.QuerySingle<StationSettings>(
            """
            SELECT s.name AS Name, s.retention_days AS RetentionDays, l.sha1 AS LogoSha1
            FROM station_settings s LEFT JOIN station_logo l ON l.singleton_id = 1
            WHERE s.singleton_id = 1;
            """
        );
    }

    /// <summary>
    /// 读取管理员上传的 logo。
    /// </summary>
    /// <returns>已上传的 logo；未上传时返回 null，由调用方使用默认图标。</returns>
    public StationLogo? GetLogo()
    {
        using var connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT data FROM station_logo WHERE singleton_id = 1;";
        return command.ExecuteScalar() is byte[] data ? StationLogo.Create(data) : null;
    }

    /// <summary>
    /// 校验并替换消息站 logo。
    /// </summary>
    /// <param name="data">PNG 或 JPEG 原始字节。</param>
    /// <returns>保存后的 logo。</returns>
    /// <exception cref="MessageValidationException">内容为空、过大或格式不受支持时抛出。</exception>
    public StationLogo SetLogo(byte[] data)
    {
        StationLogo logo = StationLogo.Create(data);
        using var connection = OpenConnection();
        // Dapper 会把 byte[] 当作列表展开，BLOB 参数需直接绑定。
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO station_logo (singleton_id, data, sha1) VALUES (1, $data, $sha1)
            ON CONFLICT (singleton_id) DO UPDATE SET data = excluded.data, sha1 = excluded.sha1;
            """;
        command.Parameters.Add("$data", SqliteType.Blob).Value = logo.Data;
        command.Parameters.AddWithValue("$sha1", logo.Sha1);
        command.ExecuteNonQuery();
        return logo;
    }

    /// <summary>
    /// 删除已上传的 logo，使消息站恢复默认图标。
    /// </summary>
    /// <returns>原先存在上传的 logo 时返回 true。</returns>
    public bool ClearLogo()
    {
        using var connection = OpenConnection();
        return connection.Execute("DELETE FROM station_logo WHERE singleton_id = 1;") != 0;
    }

    /// <summary>
    /// 读取首次创建时生成且在重启、改名后保持不变的消息站标识。
    /// </summary>
    /// <returns>数据库持久化的消息站标识。</returns>
    public string GetStationId()
    {
        using var connection = OpenConnection();
        return connection.QuerySingle<string>(
            "SELECT id FROM station_identity WHERE singleton_id = 1;"
        );
    }

    /// <summary>
    /// 更新消息站展示名称及站端保留期限。
    /// </summary>
    /// <param name="name">非空的消息站名称。</param>
    /// <param name="retentionDays">大于零的消息保留天数。</param>
    /// <exception cref="MessageValidationException">名称或保留期限不合法时抛出。</exception>
    public void UpdateSettings(string name, int retentionDays)
    {
        ValidateDisplayName(name, "station_name");
        if (retentionDays is < 1 or > 36500)
        {
            throw new MessageValidationException(
                "invalid_retention_days",
                "消息保留天数必须介于 1 至 36500 天。"
            );
        }

        using var connection = OpenConnection();
        connection.Execute(
            "UPDATE station_settings SET name = @Name, retention_days = @RetentionDays WHERE singleton_id = 1;",
            new { Name = name.Trim(), RetentionDays = retentionDays }
        );
    }

    /// <summary>
    /// 确保旧版环境变量发送令牌仍可作为具有全部权限的兼容发送凭据使用。
    /// </summary>
    /// <param name="token">服务端配置的旧版发送令牌。</param>
    public void EnsureBootstrapPublisher(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        using var connection = OpenConnection();
        connection.Execute(
            """
            INSERT INTO credentials
                (id, name, kind, token_hash, all_channels, all_tags, created_at_unix_ms)
            VALUES
                ('bootstrap-publisher', 'Bootstrap API token', 'publisher', @TokenHash, 1, 1, @Now)
            ON CONFLICT(id) DO UPDATE SET token_hash = excluded.token_hash;
            """,
            new
            {
                TokenHash = HashToken(token),
                Now = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds(),
            }
        );
    }

    /// <summary>
    /// 导入尚不存在的初始频道和标签，不覆盖管理员已配置的目录信息。
    /// </summary>
    /// <param name="channels">初始频道及其分配标签。</param>
    public void EnsureInitialCatalog(
        IEnumerable<KeyValuePair<string, IReadOnlyCollection<string>>> channels
    )
    {
        ArgumentNullException.ThrowIfNull(channels);
        long now = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        foreach (KeyValuePair<string, IReadOnlyCollection<string>> channel in channels)
        {
            ValidateIdentifier(channel.Key, "channel_id");
            ArgumentNullException.ThrowIfNull(channel.Value);
            bool created =
                connection.Execute(
                    """
                    INSERT OR IGNORE INTO channels (id, name, created_at_unix_ms, updated_at_unix_ms)
                    VALUES (@Id, @Name, @Now, @Now);
                    """,
                    new
                    {
                        Id = channel.Key,
                        Name = channel.Key,
                        Now = now,
                    },
                    transaction
                ) > 0;
            string[] tagIds = NormalizeIds(channel.Value, "tag_id", allowUncategorized: false);
            foreach (string tagId in tagIds)
            {
                connection.Execute(
                    """
                    INSERT OR IGNORE INTO tags (id, name, created_at_unix_ms, updated_at_unix_ms)
                    VALUES (@Id, @Name, @Now, @Now);
                    """,
                    new
                    {
                        Id = tagId,
                        Name = tagId,
                        Now = now,
                    },
                    transaction
                );
            }

            if (created)
            {
                InsertInitialChannelTags(connection, transaction, channel.Key, tagIds);
            }
        }

        transaction.Commit();
    }

    /// <summary>
    /// 按稳定标识升序读取全部频道。
    /// </summary>
    /// <returns>消息站当前频道目录。</returns>
    public IReadOnlyList<ChannelDefinition> GetChannels()
    {
        using var connection = OpenConnection();
        return connection
            .Query<ChannelDbRow>(
                """
                SELECT id AS Id, name AS Name,
                       created_at_unix_ms AS CreatedAtUnixMs,
                       updated_at_unix_ms AS UpdatedAtUnixMs
                FROM channels WHERE deleted_at_unix_ms IS NULL ORDER BY id;
                """
            )
            .Select(row => new ChannelDefinition
            {
                Id = row.Id,
                Name = row.Name,
                CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedAtUnixMs),
                UpdatedAt = DateTimeOffset.FromUnixTimeMilliseconds(row.UpdatedAtUnixMs),
            })
            .ToArray();
    }

    /// <summary>
    /// 按稳定标识升序读取全部标签。
    /// </summary>
    /// <returns>消息站当前标签目录。</returns>
    public IReadOnlyList<TagDefinition> GetTags()
    {
        using var connection = OpenConnection();
        return connection
            .Query<TagDbRow>(
                """
                SELECT id AS Id, name AS Name,
                       created_at_unix_ms AS CreatedAtUnixMs,
                       updated_at_unix_ms AS UpdatedAtUnixMs
                FROM tags WHERE deleted_at_unix_ms IS NULL ORDER BY id;
                """
            )
            .Select(row => new TagDefinition
            {
                Id = row.Id,
                Name = row.Name,
                CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedAtUnixMs),
                UpdatedAt = DateTimeOffset.FromUnixTimeMilliseconds(row.UpdatedAtUnixMs),
            })
            .ToArray();
    }

    /// <summary>
    /// 按频道标识读取当前允许发送的标签集合。
    /// </summary>
    /// <param name="channelId">目标频道标识。</param>
    /// <returns>频道策略；频道不存在时返回 null。</returns>
    public ChannelPublishPolicy? GetChannelPolicy(string channelId)
    {
        using var connection = OpenConnection();
        bool exists =
            connection.ExecuteScalar<long>(
                "SELECT COUNT(*) FROM channels WHERE id = @ChannelId AND deleted_at_unix_ms IS NULL;",
                new { ChannelId = channelId }
            ) > 0;
        if (!exists)
        {
            return null;
        }

        string[] allowedTags = connection
            .Query<string>(ActiveChannelTagsSql, new { ChannelId = channelId })
            .ToArray();
        return new ChannelPublishPolicy
        {
            AllowedTagIds = allowedTags.ToHashSet(StringComparer.Ordinal),
        };
    }

    /// <summary>
    /// 创建频道、恢复已删除频道或更新既有频道名称，但不改变其标识。
    /// </summary>
    /// <param name="id">符合协议标识格式的频道标识。</param>
    /// <param name="name">频道显示名称。</param>
    /// <exception cref="MessageValidationException">频道标识或名称无效时抛出。</exception>
    public void SaveChannel(string id, string name)
    {
        ValidateIdentifier(id, "channel_id");
        ValidateDisplayName(name, "channel_name");
        long now = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        using var connection = OpenConnection();
        connection.Execute(
            """
            INSERT INTO channels (id, name, created_at_unix_ms, updated_at_unix_ms)
            VALUES (@Id, @Name, @Now, @Now)
            ON CONFLICT(id) DO UPDATE SET name = excluded.name, updated_at_unix_ms = excluded.updated_at_unix_ms,
                deleted_at_unix_ms = NULL;
            """,
            new
            {
                Id = id,
                Name = name.Trim(),
                Now = now,
            }
        );
    }

    /// <summary>
    /// 创建标签、恢复已删除标签或更新既有标签名称，但不改变其标识。
    /// </summary>
    /// <param name="id">符合协议标识格式且非保留值的标签标识。</param>
    /// <param name="name">标签显示名称。</param>
    /// <exception cref="MessageValidationException">标签标识或名称无效时抛出。</exception>
    public void SaveTag(string id, string name)
    {
        ValidateIdentifier(id, "tag_id");
        if (id == MessageLimits.UncategorizedTagId)
        {
            throw new MessageValidationException("reserved_tag_id", "未分类标签标识为系统保留值。");
        }

        ValidateDisplayName(name, "tag_name");
        long now = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        using var connection = OpenConnection();
        connection.Execute(
            """
            INSERT INTO tags (id, name, created_at_unix_ms, updated_at_unix_ms)
            VALUES (@Id, @Name, @Now, @Now)
            ON CONFLICT(id) DO UPDATE SET name = excluded.name, updated_at_unix_ms = excluded.updated_at_unix_ms,
                deleted_at_unix_ms = NULL;
            """,
            new
            {
                Id = id,
                Name = name.Trim(),
                Now = now,
            }
        );
    }

    /// <summary>
    /// 原子替换频道当前标签分配；已保存消息中的标签快照不受影响。
    /// </summary>
    /// <param name="channelId">目标频道标识。</param>
    /// <param name="tagIds">需要分配给该频道的标签标识集合。</param>
    /// <exception cref="MessageValidationException">频道不存在或标签标识未定义时抛出。</exception>
    public void SetChannelTags(string channelId, IEnumerable<string> tagIds)
    {
        ArgumentNullException.ThrowIfNull(tagIds);
        string[] normalizedTagIds = NormalizeIds(tagIds, "tag_id", allowUncategorized: false);
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (
            connection.ExecuteScalar<long>(
                "SELECT COUNT(*) FROM channels WHERE id = @ChannelId AND deleted_at_unix_ms IS NULL;",
                new { ChannelId = channelId },
                transaction
            ) == 0
        )
        {
            throw new MessageValidationException("channel_not_found", "频道不存在。");
        }

        foreach (string tagId in normalizedTagIds)
        {
            EnsureTagExists(connection, transaction, tagId);
        }

        connection.Execute(
            "DELETE FROM channel_tags WHERE channel_id = @ChannelId;",
            new { ChannelId = channelId },
            transaction
        );
        foreach (string tagId in normalizedTagIds)
        {
            connection.Execute(
                "INSERT INTO channel_tags (channel_id, tag_id) VALUES (@ChannelId, @TagId);",
                new { ChannelId = channelId, TagId = tagId },
                transaction
            );
        }

        transaction.Commit();
    }

    /// <summary>
    /// 将频道标记为已删除，并移除其标签分配和凭据中的显式授权；已保存消息不受影响。
    /// </summary>
    /// <param name="id">待删除频道标识。</param>
    /// <returns>存在未删除频道时返回 true，否则返回 false。</returns>
    public bool DeleteChannel(string id) =>
        SoftDelete(
            "UPDATE channels SET deleted_at_unix_ms = @Now, updated_at_unix_ms = @Now WHERE id = @Id AND deleted_at_unix_ms IS NULL;",
            id,
            "DELETE FROM channel_tags WHERE channel_id = @Id;",
            "DELETE FROM credential_channels WHERE channel_id = @Id;"
        );

    /// <summary>
    /// 将标签标记为已删除，并移除其频道分配和凭据中的显式授权；已保存消息的标签快照不受影响。
    /// </summary>
    /// <param name="id">待删除标签标识。</param>
    /// <returns>存在未删除标签时返回 true，否则返回 false。</returns>
    public bool DeleteTag(string id) =>
        SoftDelete(
            "UPDATE tags SET deleted_at_unix_ms = @Now, updated_at_unix_ms = @Now WHERE id = @Id AND deleted_at_unix_ms IS NULL;",
            id,
            "DELETE FROM channel_tags WHERE tag_id = @Id;",
            "DELETE FROM credential_tags WHERE tag_id = @Id;"
        );

    /// <summary>
    /// 在单个事务中标记目录项删除，并清理引用它的分配关系。
    /// </summary>
    /// <param name="markSql">标记删除时间的更新语句。</param>
    /// <param name="id">目录项标识。</param>
    /// <param name="cleanupSql">标记成功后执行的关系清理语句。</param>
    /// <returns>本次标记成功时返回 true。</returns>
    private bool SoftDelete(string markSql, string id, params string[] cleanupSql)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        bool marked =
            connection.Execute(
                markSql,
                new { Id = id, Now = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds() },
                transaction
            ) > 0;
        if (marked)
        {
            foreach (string sql in cleanupSql)
            {
                connection.Execute(sql, new { Id = id }, transaction);
            }
        }

        transaction.Commit();
        return marked;
    }

    /// <summary>
    /// 签发独立的订阅或发送凭据，并只在返回值中暴露一次明文令牌。
    /// </summary>
    /// <param name="name">凭据显示名称。</param>
    /// <param name="kind">订阅或发送凭据类型。</param>
    /// <param name="scope">凭据频道和标签授权范围。</param>
    /// <returns>管理元数据及一次性明文令牌。</returns>
    /// <exception cref="MessageValidationException">类型、范围或所选目录项无效时抛出。</exception>
    public IssuedCredential IssueCredential(string name, string kind, CredentialScope scope)
    {
        ValidateDisplayName(name, "credential_name");
        ArgumentNullException.ThrowIfNull(scope);
        if (kind is not (CredentialKinds.Subscription or CredentialKinds.Publisher))
        {
            throw new MessageValidationException("invalid_credential_kind", "凭据类型无效。");
        }

        string[] channelIds = scope.AllChannels
            ? []
            : NormalizeIds(scope.ChannelIds, "channel_id", allowUncategorized: false);
        string[] tagIds = scope.AllTags
            ? []
            : NormalizeIds(scope.TagIds, "tag_id", allowUncategorized: true);
        string token =
            "mbx_"
            + Convert
                .ToBase64String(RandomNumberGenerator.GetBytes(32))
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
        string id = Guid.NewGuid().ToString("N");
        long now = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        foreach (string channelId in channelIds)
        {
            EnsureChannelExists(connection, transaction, channelId);
        }

        foreach (string tagId in tagIds)
        {
            if (tagId != MessageLimits.UncategorizedTagId)
            {
                EnsureTagExists(connection, transaction, tagId);
            }
        }

        connection.Execute(
            """
            INSERT INTO credentials
                (id, name, kind, token_hash, all_channels, all_tags, created_at_unix_ms)
            VALUES
                (@Id, @Name, @Kind, @TokenHash, @AllChannels, @AllTags, @Now);
            """,
            new
            {
                Id = id,
                Name = name.Trim(),
                Kind = kind,
                TokenHash = HashToken(token),
                AllChannels = scope.AllChannels,
                AllTags = scope.AllTags,
                Now = now,
            },
            transaction
        );
        InsertCredentialScopes(connection, transaction, id, channelIds, tagIds);
        transaction.Commit();

        var credential = new CredentialDefinition
        {
            Id = id,
            Name = name.Trim(),
            Kind = kind,
            AllChannels = scope.AllChannels,
            AllTags = scope.AllTags,
            ChannelIds = channelIds.ToHashSet(StringComparer.Ordinal),
            TagIds = tagIds.ToHashSet(StringComparer.Ordinal),
            CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(now),
        };
        return new IssuedCredential { Credential = credential, Token = token };
    }

    /// <summary>
    /// 按凭据标识读取管理信息，不返回令牌或令牌摘要。
    /// </summary>
    /// <returns>当前凭据目录。</returns>
    public IReadOnlyList<CredentialDefinition> GetCredentials()
    {
        using var connection = OpenConnection();
        string[] ids = connection
            .Query<string>("SELECT id FROM credentials ORDER BY created_at_unix_ms, id;")
            .ToArray();
        return ids.Select(id => GetCredentialDefinition(connection, id)!).ToArray();
    }

    /// <summary>
    /// 修改尚未撤销凭据的名称及授权范围。
    /// </summary>
    /// <param name="id">待更新凭据标识。</param>
    /// <param name="name">新的显示名称。</param>
    /// <param name="scope">新的频道和标签权限。</param>
    /// <exception cref="MessageValidationException">凭据不存在、已撤销或权限范围无效时抛出。</exception>
    public void UpdateCredential(string id, string name, CredentialScope scope)
    {
        ValidateDisplayName(name, "credential_name");
        ArgumentNullException.ThrowIfNull(scope);
        string[] channelIds = scope.AllChannels
            ? []
            : NormalizeIds(scope.ChannelIds, "channel_id", allowUncategorized: false);
        string[] tagIds = scope.AllTags
            ? []
            : NormalizeIds(scope.TagIds, "tag_id", allowUncategorized: true);
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (
            connection.ExecuteScalar<long>(
                "SELECT COUNT(*) FROM credentials WHERE id = @Id AND revoked_at_unix_ms IS NULL;",
                new { Id = id },
                transaction
            ) == 0
        )
        {
            throw new MessageValidationException("credential_not_active", "凭据不存在或已撤销。");
        }

        foreach (string channelId in channelIds)
        {
            EnsureChannelExists(connection, transaction, channelId);
        }

        foreach (string tagId in tagIds)
        {
            if (tagId != MessageLimits.UncategorizedTagId)
            {
                EnsureTagExists(connection, transaction, tagId);
            }
        }

        connection.Execute(
            "UPDATE credentials SET name = @Name, all_channels = @AllChannels, all_tags = @AllTags WHERE id = @Id;",
            new
            {
                Id = id,
                Name = name.Trim(),
                AllChannels = scope.AllChannels,
                AllTags = scope.AllTags,
            },
            transaction
        );
        connection.Execute(
            "DELETE FROM credential_channels WHERE credential_id = @Id;",
            new { Id = id },
            transaction
        );
        connection.Execute(
            "DELETE FROM credential_tags WHERE credential_id = @Id;",
            new { Id = id },
            transaction
        );
        InsertCredentialScopes(connection, transaction, id, channelIds, tagIds);
        transaction.Commit();
    }

    /// <summary>
    /// 校验明文 Bearer 令牌，并返回未撤销凭据的授权范围。
    /// </summary>
    /// <param name="token">请求携带的明文令牌。</param>
    /// <returns>有效的凭据；令牌未知或已撤销时返回 null。</returns>
    public AuthenticatedCredential? Authenticate(string token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        using var connection = OpenConnection();
        CredentialDbRow? row = connection.QuerySingleOrDefault<CredentialDbRow>(
            """
            SELECT id AS Id, kind AS Kind, all_channels AS AllChannels, all_tags AS AllTags
            FROM credentials
            WHERE token_hash = @TokenHash AND revoked_at_unix_ms IS NULL;
            """,
            new { TokenHash = HashToken(token) }
        );
        if (row is null)
        {
            return null;
        }

        CredentialDefinition definition = GetCredentialDefinition(connection, row.Id)!;
        return new AuthenticatedCredential
        {
            Id = definition.Id,
            Kind = definition.Kind,
            Scope = new CredentialScope
            {
                AllChannels = definition.AllChannels,
                AllTags = definition.AllTags,
                ChannelIds = definition.ChannelIds,
                TagIds = definition.TagIds,
            },
        };
    }

    /// <summary>
    /// 立即撤销凭据；再次撤销同一凭据不会改变首次撤销时间。
    /// </summary>
    /// <param name="id">待撤销凭据标识。</param>
    /// <returns>凭据存在时返回 true，否则返回 false。</returns>
    public bool RevokeCredential(string id)
    {
        using var connection = OpenConnection();
        int changed = connection.Execute(
            """
            UPDATE credentials SET revoked_at_unix_ms = @Now
            WHERE id = @Id AND revoked_at_unix_ms IS NULL;
            """,
            new { Id = id, Now = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds() }
        );
        return changed > 0
            || connection.ExecuteScalar<long>(
                "SELECT COUNT(*) FROM credentials WHERE id = @Id;",
                new { Id = id }
            ) > 0;
    }

    /// <summary>
    /// 使用当前配置打开新的 SQLite 数据库连接。
    /// </summary>
    /// <returns>由当前操作负责释放的数据库连接。</returns>
    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    /// <summary>
    /// 从数据库读取凭据元数据及显式授权范围。
    /// </summary>
    /// <param name="connection">当前打开的数据库连接。</param>
    /// <param name="id">凭据标识。</param>
    /// <returns>凭据定义；不存在时返回 null。</returns>
    private static CredentialDefinition? GetCredentialDefinition(
        SqliteConnection connection,
        string id
    )
    {
        CredentialDbRow? row = connection.QuerySingleOrDefault<CredentialDbRow>(
            """
            SELECT id AS Id, name AS Name, kind AS Kind, all_channels AS AllChannels,
                   all_tags AS AllTags, created_at_unix_ms AS CreatedAtUnixMs,
                   revoked_at_unix_ms AS RevokedAtUnixMs
            FROM credentials WHERE id = @Id;
            """,
            new { Id = id }
        );
        if (row is null)
        {
            return null;
        }

        string[] channelIds = connection
            .Query<string>(
                "SELECT channel_id FROM credential_channels WHERE credential_id = @Id ORDER BY channel_id;",
                new { Id = id }
            )
            .ToArray();
        string[] tagIds = connection
            .Query<string>(
                "SELECT tag_id FROM credential_tags WHERE credential_id = @Id ORDER BY tag_id;",
                new { Id = id }
            )
            .ToArray();
        return new CredentialDefinition
        {
            Id = row.Id,
            Name = row.Name,
            Kind = row.Kind,
            IsRevoked = row.RevokedAtUnixMs.HasValue,
            AllChannels = row.AllChannels,
            AllTags = row.AllTags,
            ChannelIds = channelIds.ToHashSet(StringComparer.Ordinal),
            TagIds = tagIds.ToHashSet(StringComparer.Ordinal),
            CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedAtUnixMs),
            RevokedAt = row.RevokedAtUnixMs is long revokedAt
                ? DateTimeOffset.FromUnixTimeMilliseconds(revokedAt)
                : null,
        };
    }

    /// <summary>
    /// 在当前事务中写入凭据的显式频道和标签授权关系。
    /// </summary>
    /// <param name="connection">已打开的数据库连接。</param>
    /// <param name="transaction">包围授权变更的事务。</param>
    /// <param name="credentialId">凭据标识。</param>
    /// <param name="channelIds">显式授权频道。</param>
    /// <param name="tagIds">显式授权标签。</param>
    private static void InsertCredentialScopes(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string credentialId,
        IEnumerable<string> channelIds,
        IEnumerable<string> tagIds
    )
    {
        foreach (string channelId in channelIds)
        {
            connection.Execute(
                "INSERT INTO credential_channels (credential_id, channel_id) VALUES (@CredentialId, @ChannelId);",
                new { CredentialId = credentialId, ChannelId = channelId },
                transaction
            );
        }

        foreach (string tagId in tagIds)
        {
            connection.Execute(
                "INSERT INTO credential_tags (credential_id, tag_id) VALUES (@CredentialId, @TagId);",
                new { CredentialId = credentialId, TagId = tagId },
                transaction
            );
        }
    }

    /// <summary>
    /// 在首次导入频道时写入其初始标签关系。
    /// </summary>
    /// <param name="connection">已打开的数据库连接。</param>
    /// <param name="transaction">包围目录初始化的事务。</param>
    /// <param name="channelId">新建频道标识。</param>
    /// <param name="tagIds">初始频道标签。</param>
    private static void InsertInitialChannelTags(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string channelId,
        IEnumerable<string> tagIds
    )
    {
        foreach (string tagId in tagIds)
        {
            connection.Execute(
                """
                INSERT INTO channel_tags (channel_id, tag_id)
                SELECT @ChannelId, id FROM tags WHERE id = @TagId AND deleted_at_unix_ms IS NULL;
                """,
                new { ChannelId = channelId, TagId = tagId },
                transaction
            );
        }
    }

    /// <summary>
    /// 从现有频道目录读取未删除频道及其有效标签分配。
    /// </summary>
    /// <returns>频道标识映射到可写入该频道的标签集合。</returns>
    public IReadOnlyDictionary<string, IReadOnlyCollection<string>> GetChannelTags()
    {
        using var connection = OpenConnection();
        var result = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
        foreach (
            string channelId in connection.Query<string>(
                "SELECT id FROM channels WHERE deleted_at_unix_ms IS NULL ORDER BY id;"
            )
        )
        {
            result[channelId] = connection
                .Query<string>(ActiveChannelTagsSql, new { ChannelId = channelId })
                .ToArray();
        }

        return result;
    }

    /// <summary>
    /// 在事务中确认指定频道存在。
    /// </summary>
    /// <param name="connection">已打开的数据库连接。</param>
    /// <param name="transaction">当前写事务。</param>
    /// <param name="channelId">待确认频道标识。</param>
    private static void EnsureChannelExists(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string channelId
    )
    {
        if (
            connection.ExecuteScalar<long>(
                "SELECT COUNT(*) FROM channels WHERE id = @Id AND deleted_at_unix_ms IS NULL;",
                new { Id = channelId },
                transaction
            ) == 0
        )
        {
            throw new MessageValidationException("channel_not_found", $"频道“{channelId}”不存在。");
        }
    }

    /// <summary>
    /// 在事务中确认指定标签存在。
    /// </summary>
    /// <param name="connection">已打开的数据库连接。</param>
    /// <param name="transaction">当前写事务。</param>
    /// <param name="tagId">待确认标签标识。</param>
    private static void EnsureTagExists(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string tagId
    )
    {
        if (
            connection.ExecuteScalar<long>(
                "SELECT COUNT(*) FROM tags WHERE id = @Id AND deleted_at_unix_ms IS NULL;",
                new { Id = tagId },
                transaction
            ) == 0
        )
        {
            throw new MessageValidationException("tag_not_found", $"标签“{tagId}”不存在。");
        }
    }

    /// <summary>
    /// 校验并按序号排序一组目录标识。
    /// </summary>
    /// <param name="ids">待校验标识集合。</param>
    /// <param name="field">字段名。</param>
    /// <param name="allowUncategorized">是否允许未分类保留标识。</param>
    /// <returns>去重并排序后的标识。</returns>
    private static string[] NormalizeIds(
        IEnumerable<string> ids,
        string field,
        bool allowUncategorized
    )
    {
        ArgumentNullException.ThrowIfNull(ids);
        var normalized = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? id in ids)
        {
            if (id is null)
            {
                throw new MessageValidationException("invalid_identifier", $"{field}不能为 null。");
            }

            if (allowUncategorized && id == MessageLimits.UncategorizedTagId)
            {
                if (!normalized.Add(id))
                {
                    throw new MessageValidationException(
                        "duplicate_identifier",
                        $"{field}“{id}”重复。"
                    );
                }

                continue;
            }

            ValidateIdentifier(id, field);
            if (!normalized.Add(id))
            {
                throw new MessageValidationException(
                    "duplicate_identifier",
                    $"{field}“{id}”重复。"
                );
            }
        }

        return normalized.Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// 校验目录标识是否匹配消息协议的小写字符集合。
    /// </summary>
    /// <param name="id">待校验标识。</param>
    /// <param name="field">协议字段名。</param>
    private static void ValidateIdentifier(string id, string field)
    {
        if (string.IsNullOrEmpty(id))
        {
            throw new MessageValidationException("invalid_identifier", $"{field}不能为空。");
        }

        foreach (char character in id)
        {
            if (
                character
                is not (>= 'a' and <= 'z')
                    and not (>= '0' and <= '9')
                    and not '_'
                    and not '-'
            )
            {
                throw new MessageValidationException(
                    "invalid_identifier",
                    $"{field}必须匹配 [a-z0-9_-]+。"
                );
            }
        }
    }

    /// <summary>
    /// 校验名称非空且去除首尾空白后不超过 120 个字符。
    /// </summary>
    /// <param name="name">待校验名称。</param>
    /// <param name="field">协议字段名。</param>
    private static void ValidateDisplayName(string name, string field)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 120)
        {
            throw new MessageValidationException(
                "invalid_display_name",
                $"{field}必须为 1 至 120 个字符。"
            );
        }
    }

    /// <summary>
    /// 计算令牌的 SHA-256 十六进制摘要，避免明文令牌进入数据库。
    /// </summary>
    /// <param name="token">待摘要的明文令牌。</param>
    /// <returns>小写十六进制 SHA-256 摘要。</returns>
    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

/// <summary>
/// 映射频道数据库行。
/// </summary>
internal sealed class ChannelDbRow
{
    /// <summary>
    /// 获取或设置频道标识。
    /// </summary>
    public string Id { get; set; } = "";

    /// <summary>
    /// 获取或设置频道名称。
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// 获取或设置创建时间 Unix 毫秒值。
    /// </summary>
    public long CreatedAtUnixMs { get; set; }

    /// <summary>
    /// 获取或设置更新时间 Unix 毫秒值。
    /// </summary>
    public long UpdatedAtUnixMs { get; set; }
}

/// <summary>
/// 映射标签数据库行。
/// </summary>
internal sealed class TagDbRow
{
    /// <summary>
    /// 获取或设置标签标识。
    /// </summary>
    public string Id { get; set; } = "";

    /// <summary>
    /// 获取或设置标签名称。
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// 获取或设置创建时间 Unix 毫秒值。
    /// </summary>
    public long CreatedAtUnixMs { get; set; }

    /// <summary>
    /// 获取或设置更新时间 Unix 毫秒值。
    /// </summary>
    public long UpdatedAtUnixMs { get; set; }
}

/// <summary>
/// 映射凭据数据库行。
/// </summary>
internal sealed class CredentialDbRow
{
    /// <summary>
    /// 获取或设置凭据标识。
    /// </summary>
    public string Id { get; set; } = "";

    /// <summary>
    /// 获取或设置凭据名称。
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// 获取或设置凭据用途类型。
    /// </summary>
    public string Kind { get; set; } = "";

    /// <summary>
    /// 获取或设置全部频道权限。
    /// </summary>
    public bool AllChannels { get; set; }

    /// <summary>
    /// 获取或设置全部标签权限。
    /// </summary>
    public bool AllTags { get; set; }

    /// <summary>
    /// 获取或设置创建时间 Unix 毫秒值。
    /// </summary>
    public long CreatedAtUnixMs { get; set; }

    /// <summary>
    /// 获取或设置可空的撤销时间 Unix 毫秒值。
    /// </summary>
    public long? RevokedAtUnixMs { get; set; }
}
