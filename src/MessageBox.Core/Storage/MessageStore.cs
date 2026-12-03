using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using MessageBox.Core.Protocol;
using MessageBox.Core.Validation;
using Microsoft.Data.Sqlite;
using RobinCode.MessageBox.Client;

[assembly: DapperAot]

namespace MessageBox.Core.Storage;

/// <summary>
/// 持久化消息站消息，并提供稳定且有界的序列同步。
/// </summary>
public sealed class MessageStore
{
    /// <summary>
    /// 获取可重复执行的初始数据库结构语句。
    /// </summary>
    private const string SchemaSql = """
        CREATE TABLE IF NOT EXISTS messages (
            sequence INTEGER PRIMARY KEY AUTOINCREMENT,
            id TEXT NOT NULL UNIQUE,
            channel_id TEXT NOT NULL,
            content_type TEXT NOT NULL,
            content TEXT NOT NULL,
            tags_json TEXT NOT NULL,
            sync_tags_json TEXT NOT NULL,
            credential_id TEXT NOT NULL,
            revision INTEGER NOT NULL,
            updated_at_unix_ms INTEGER,
            deleted INTEGER NOT NULL DEFAULT 0,
            created_at_unix_ms INTEGER NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_messages_channel_sequence
            ON messages(channel_id, sequence);
        CREATE TABLE IF NOT EXISTS idempotency_keys (
            credential_id TEXT NOT NULL,
            key TEXT NOT NULL,
            request_hash TEXT NOT NULL,
            message_id TEXT NOT NULL,
            expires_at_unix_ms INTEGER NOT NULL,
            PRIMARY KEY (credential_id, key),
            FOREIGN KEY (message_id) REFERENCES messages(id) ON DELETE CASCADE
        );
        """;

    /// <summary>
    /// 获取短时数据库操作共用的连接配置。
    /// </summary>
    private readonly string _connectionString;

    /// <summary>
    /// 获取生成消息时间及幂等键过期时间所用的时钟。
    /// </summary>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// 打开或创建消息站数据库，并应用初始结构。
    /// </summary>
    /// <param name="databasePath">SQLite 数据库文件的绝对或相对路径。</param>
    /// <param name="timeProvider">用于判断幂等键过期时间的可选时钟。</param>
    public MessageStore(string databasePath, TimeProvider? timeProvider = null)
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
    }

    /// <summary>
    /// 持久化已校验的消息；若幂等键仍有效，则返回原请求结果。
    /// <remarks>
    /// 校验和指纹计算在事务外完成；随后以立即事务串行化幂等键检查、消息插入及键写入。
    /// 内容冲突会中止事务，重复请求不会生成新消息，事务提交后才向调用方返回结果。
    /// </remarks>
    /// </summary>
    /// <param name="request">待存储的消息请求。</param>
    /// <param name="credentialId">发送 API 凭据的稳定标识。</param>
    /// <param name="idempotencyKey">按凭据隔离的可选重试键。</param>
    /// <returns>已存储消息，以及本次调用是否复用了既有结果。</returns>
    /// <exception cref="MessageValidationException">请求或幂等键无效时抛出。</exception>
    /// <exception cref="IdempotencyConflictException">键仍有效但请求内容与原请求不同时抛出。</exception>
    public PublishMessageResult Publish(
        PublishMessageRequest request,
        string credentialId,
        string? idempotencyKey = null
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialId);
        PublishMessageRequest normalized = MessageValidator.Validate(request);
        ValidateIdempotencyKey(idempotencyKey);

        string requestHash = ComputeRequestHash(normalized);
        DateTimeOffset storedAt = _timeProvider.GetUtcNow();
        long now = storedAt.ToUnixTimeMilliseconds();
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);

        if (idempotencyKey is not null)
        {
            var existing = connection.QuerySingleOrDefault<IdempotencyDbRow>(
                """
                SELECT request_hash AS RequestHash,
                       message_id AS MessageId,
                       expires_at_unix_ms AS ExpiresAtUnixMs
                FROM idempotency_keys
                WHERE credential_id = @CredentialId AND key = @Key;
                """,
                new { CredentialId = credentialId, Key = idempotencyKey },
                transaction
            );

            if (existing is not null && existing.ExpiresAtUnixMs > now)
            {
                if (
                    !CryptographicOperations.FixedTimeEquals(
                        Convert.FromHexString(existing.RequestHash),
                        Convert.FromHexString(requestHash)
                    )
                )
                {
                    throw new IdempotencyConflictException();
                }

                MessageEnvelope previous = ReadByMessageId(
                    connection,
                    transaction,
                    existing.MessageId
                );
                transaction.Commit();
                return new PublishMessageResult { Message = previous, IsDuplicate = true };
            }

            if (existing is not null)
            {
                connection.Execute(
                    "DELETE FROM idempotency_keys WHERE credential_id = @CredentialId AND key = @Key;",
                    new { CredentialId = credentialId, Key = idempotencyKey },
                    transaction
                );
            }
        }

        string messageId = Guid.NewGuid().ToString("N");
        connection.Execute(
            """
            INSERT INTO messages
                (id, channel_id, content_type, content, tags_json, sync_tags_json,
                 credential_id, revision, created_at_unix_ms)
            VALUES
                (@Id, @ChannelId, @ContentType, @Content, @TagsJson, @SyncTagsJson,
                 @CredentialId, 1, @CreatedAtUnixMs);
            """,
            new
            {
                Id = messageId,
                normalized.ChannelId,
                normalized.ContentType,
                normalized.Content,
                TagsJson = JsonSerializer.Serialize(normalized.Tags),
                SyncTagsJson = JsonSerializer.Serialize(InitialSyncTags(normalized.Tags)),
                CredentialId = credentialId,
                CreatedAtUnixMs = storedAt.ToUnixTimeMilliseconds(),
            },
            transaction
        );

        long sequence = connection.QuerySingle<long>(
            "SELECT last_insert_rowid();",
            transaction: transaction
        );
        var message = new MessageEnvelope
        {
            Id = messageId,
            Sequence = sequence,
            ChannelId = normalized.ChannelId,
            ContentType = normalized.ContentType,
            Content = normalized.Content,
            Tags = normalized.Tags,
            CreatedAt = storedAt,
            Revision = 1,
        };

        if (idempotencyKey is not null)
        {
            connection.Execute(
                """
                INSERT INTO idempotency_keys
                    (credential_id, key, request_hash, message_id, expires_at_unix_ms)
                VALUES
                    (@CredentialId, @Key, @RequestHash, @MessageId, @ExpiresAtUnixMs);
                """,
                new
                {
                    CredentialId = credentialId,
                    Key = idempotencyKey,
                    RequestHash = requestHash,
                    MessageId = messageId,
                    ExpiresAtUnixMs = storedAt
                        .Add(MessageLimits.IdempotencyKeyLifetime)
                        .ToUnixTimeMilliseconds(),
                },
                transaction
            );
        }

        transaction.Commit();
        return new PublishMessageResult { Message = message, IsDuplicate = false };
    }

    /// <summary>
    /// 读取指定发送凭据可更新的活动消息。
    /// </summary>
    /// <param name="messageId">稳定消息标识。</param>
    /// <param name="credentialId">原发送凭据标识。</param>
    /// <returns>归属凭据的活动消息；不存在、已删除或不属于该凭据时返回 null。</returns>
    public MessageEnvelope? GetMessageForUpdate(string messageId, string credentialId)
    {
        using var connection = OpenConnection();
        MessageDbRow? row = connection.QuerySingleOrDefault<MessageDbRow>(
            """
            SELECT sequence AS Sequence, id AS Id, channel_id AS ChannelId,
                   content_type AS ContentType, content AS Content, tags_json AS TagsJson,
                   sync_tags_json AS SyncTagsJson, credential_id AS CredentialId,
                   revision AS Revision, updated_at_unix_ms AS UpdatedAtUnixMs,
                   deleted AS Deleted, created_at_unix_ms AS CreatedAtUnixMs
            FROM messages
            WHERE id = @MessageId AND credential_id = @CredentialId AND deleted = 0;
            """,
            new { MessageId = messageId, CredentialId = credentialId }
        );
        return row is null ? null : Map(row);
    }

    /// <summary>
    /// 原子更新消息内容、标签、修订号和同步序列。
    /// </summary>
    /// <param name="messageId">稳定消息标识。</param>
    /// <param name="credentialId">原发送凭据标识。</param>
    /// <param name="request">已通过内容校验和授权检查的更新。</param>
    /// <returns>更新后的消息；消息缺失、已删除或不属于该凭据时返回 null。</returns>
    /// <exception cref="MessageRevisionConflictException">预期修订号与当前修订号不匹配时抛出。</exception>
    public MessageEnvelope? UpdateMessage(
        string messageId,
        string credentialId,
        UpdateMessageRequest request
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialId);
        UpdateMessageRequest normalized = MessageValidator.Validate(request);
        long now = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        MessageDbRow? existing = connection.QuerySingleOrDefault<MessageDbRow>(
            """
            SELECT sequence AS Sequence, id AS Id, channel_id AS ChannelId,
                   content_type AS ContentType, content AS Content, tags_json AS TagsJson,
                   sync_tags_json AS SyncTagsJson, credential_id AS CredentialId,
                   revision AS Revision, updated_at_unix_ms AS UpdatedAtUnixMs,
                   deleted AS Deleted, created_at_unix_ms AS CreatedAtUnixMs
            FROM messages
            WHERE id = @MessageId AND credential_id = @CredentialId AND deleted = 0;
            """,
            new { MessageId = messageId, CredentialId = credentialId },
            transaction
        );
        if (existing is null)
            return null;
        if (
            normalized.ExpectedRevision is long expectedRevision
            && expectedRevision != existing.Revision
        )
        {
            throw new MessageRevisionConflictException(existing.Revision);
        }

        string[] syncTags = MergeSyncTags(existing.SyncTagsJson, normalized.Tags);
        long sequence = connection.ExecuteScalar<long>(
            "SELECT COALESCE(MAX(sequence), 0) + 1 FROM messages;",
            transaction: transaction
        );
        connection.Execute(
            """
            UPDATE messages
            SET sequence = @Sequence, content_type = @ContentType, content = @Content,
                tags_json = @TagsJson, sync_tags_json = @SyncTagsJson,
                revision = revision + 1, updated_at_unix_ms = @UpdatedAtUnixMs
            WHERE id = @MessageId;
            """,
            new
            {
                Sequence = sequence,
                normalized.ContentType,
                normalized.Content,
                TagsJson = JsonSerializer.Serialize(normalized.Tags),
                SyncTagsJson = JsonSerializer.Serialize(syncTags),
                UpdatedAtUnixMs = now,
                MessageId = messageId,
            },
            transaction
        );
        transaction.Commit();
        return new MessageEnvelope
        {
            Id = existing.Id,
            Sequence = sequence,
            ChannelId = existing.ChannelId,
            ContentType = normalized.ContentType,
            Content = normalized.Content,
            Tags = normalized.Tags,
            CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(existing.CreatedAtUnixMs),
            Revision = existing.Revision + 1,
            UpdatedAt = DateTimeOffset.FromUnixTimeMilliseconds(now),
        };
    }

    /// <summary>
    /// 删除消息并留下供订阅端同步的墓碑；重复删除不产生新序列。
    /// </summary>
    /// <param name="messageId">稳定消息标识。</param>
    /// <param name="credentialId">原发送凭据标识；为空时表示管理员操作。</param>
    /// <returns>目标消息存在且可由调用者删除时为 true。</returns>
    public bool DeleteMessage(string messageId, string? credentialId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        MessageDbRow? existing = connection.QuerySingleOrDefault<MessageDbRow>(
            """
            SELECT sequence AS Sequence, id AS Id, channel_id AS ChannelId,
                   content_type AS ContentType, content AS Content, tags_json AS TagsJson,
                   sync_tags_json AS SyncTagsJson, credential_id AS CredentialId,
                   revision AS Revision, updated_at_unix_ms AS UpdatedAtUnixMs,
                   deleted AS Deleted, created_at_unix_ms AS CreatedAtUnixMs
            FROM messages
            WHERE id = @MessageId AND (@CredentialId IS NULL OR credential_id = @CredentialId);
            """,
            new { MessageId = messageId, CredentialId = credentialId },
            transaction
        );
        if (existing is null)
            return false;
        if (existing.Deleted)
        {
            transaction.Commit();
            return true;
        }

        long sequence = connection.ExecuteScalar<long>(
            "SELECT COALESCE(MAX(sequence), 0) + 1 FROM messages;",
            transaction: transaction
        );
        long now = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        connection.Execute(
            """
            UPDATE messages
            SET sequence = @Sequence, content_type = @ContentType, content = '',
                tags_json = '[]', revision = revision + 1,
                updated_at_unix_ms = @UpdatedAtUnixMs, deleted = 1
            WHERE id = @MessageId;
            """,
            new
            {
                Sequence = sequence,
                ContentType = MessageContentTypes.Markdown,
                UpdatedAtUnixMs = now,
                MessageId = messageId,
            },
            transaction
        );
        transaction.Commit();
        return true;
    }

    /// <summary>
    /// 按倒序序列读取管理页的消息，并可按频道、标签、正文和游标过滤。
    /// </summary>
    /// <param name="before">可选的独占序列游标。</param>
    /// <param name="limit">页大小，范围为 1 至 50。</param>
    /// <param name="channelId">可选频道筛选。</param>
    /// <param name="tagId">可选标签筛选。</param>
    /// <param name="search">可选正文关键字。</param>
    /// <returns>倒序消息页。</returns>
    /// <exception cref="MessageValidationException">游标、页大小或关键字不合法时抛出。</exception>
    public StoredMessagePage GetAdminMessages(
        long? before,
        int limit = 50,
        string? channelId = null,
        string? tagId = null,
        string? search = null
    )
    {
        if (before is <= 0 || limit is < 1 or > 50 || search?.Length > 200)
        {
            throw new MessageValidationException(
                "invalid_message_query",
                "消息查询游标、页大小或关键字不合法。"
            );
        }

        string? escapedSearch = string.IsNullOrWhiteSpace(search)
            ? null
            : search
                .Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("%", "\\%", StringComparison.Ordinal)
                .Replace("_", "\\_", StringComparison.Ordinal);
        using var connection = OpenConnection();
        List<MessageDbRow> rows = connection
            .Query<MessageDbRow>(
                """
                SELECT sequence AS Sequence, id AS Id, channel_id AS ChannelId,
                       content_type AS ContentType, content AS Content, tags_json AS TagsJson,
                       sync_tags_json AS SyncTagsJson, credential_id AS CredentialId,
                       revision AS Revision, updated_at_unix_ms AS UpdatedAtUnixMs,
                       deleted AS Deleted, created_at_unix_ms AS CreatedAtUnixMs
                FROM messages
                WHERE (@Before IS NULL OR sequence < @Before)
                  AND (@ChannelId IS NULL OR channel_id = @ChannelId)
                  AND (@TagId IS NULL OR EXISTS (
                      SELECT 1 FROM json_each(sync_tags_json) AS tag WHERE tag.value = @TagId
                  ))
                  AND (@Search IS NULL OR content LIKE '%' || @Search || '%' ESCAPE '\')
                ORDER BY sequence DESC
                LIMIT @FetchLimit;
                """,
                new
                {
                    Before = before,
                    ChannelId = string.IsNullOrWhiteSpace(channelId) ? null : channelId,
                    TagId = string.IsNullOrWhiteSpace(tagId) ? null : tagId,
                    Search = escapedSearch,
                    FetchLimit = limit + 1,
                }
            )
            .AsList();
        bool hasMore = rows.Count > limit;
        if (hasMore)
            rows.RemoveAt(rows.Count - 1);
        StoredMessageDetails[] messages = rows.Select(row => new StoredMessageDetails(
                Map(row),
                row.CredentialId
            ))
            .ToArray();
        return new StoredMessagePage(
            messages,
            messages.Length == 0 ? null : messages[^1].Message.Sequence,
            hasMore
        );
    }

    /// <summary>
    /// 读取排在独占游标之后的下一批消息。
    /// </summary>
    /// <param name="afterSequence">上次成功提交的独占游标。</param>
    /// <param name="batchSize">请求的消息数量，范围为 1 至协议上限。</param>
    /// <returns>最多 100 条消息，以及应用后可安全持久化的游标。</returns>
    /// <exception cref="MessageValidationException">游标或批次数量无效时抛出。</exception>
    public MessageSyncBatch GetBatch(
        long afterSequence,
        int batchSize = MessageLimits.MaximumBatchSize
    )
    {
        return GetBatchCore(afterSequence, batchSize, null);
    }

    /// <summary>
    /// 按订阅凭据的频道和标签范围读取下一批可见消息。
    /// </summary>
    /// <param name="afterSequence">上次成功提交的独占游标。</param>
    /// <param name="scope">订阅凭据的频道和标签范围。</param>
    /// <param name="batchSize">请求的消息数量，范围为 1 至协议上限。</param>
    /// <returns>按序列升序排列的可见消息以及下一同步游标。</returns>
    /// <exception cref="MessageValidationException">游标、批次数量或权限范围无效时抛出。</exception>
    public MessageSyncBatch GetBatch(
        long afterSequence,
        CredentialScope scope,
        int batchSize = MessageLimits.MaximumBatchSize
    )
    {
        ArgumentNullException.ThrowIfNull(scope);
        return GetBatchCore(afterSequence, batchSize, scope);
    }

    /// <summary>
    /// 读取首次订阅可见的最新一批消息，并将初始游标定位到当前消息序列末尾。
    /// </summary>
    /// <param name="scope">订阅凭据的频道和标签范围。</param>
    /// <param name="batchSize">首次同步数量，范围为 1 至协议上限。</param>
    /// <returns>按序列升序排列的最新消息；更早历史不会通过该批次自动补齐。</returns>
    /// <exception cref="MessageValidationException">批次数量或权限范围无效时抛出。</exception>
    public MessageSyncBatch GetLatestBatch(
        CredentialScope scope,
        int batchSize = MessageLimits.MaximumBatchSize
    )
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (batchSize is < 1 or > MessageLimits.MaximumBatchSize)
        {
            throw new MessageValidationException(
                "invalid_batch_size",
                "单批同步消息数量必须介于 1 至 100 条。"
            );
        }

        using var connection = OpenConnection();
        List<MessageDbRow> rows = connection
            .Query<MessageDbRow>(
                """
                SELECT sequence AS Sequence, id AS Id, channel_id AS ChannelId,
                       content_type AS ContentType, content AS Content, tags_json AS TagsJson,
                       sync_tags_json AS SyncTagsJson, credential_id AS CredentialId,
                       revision AS Revision, updated_at_unix_ms AS UpdatedAtUnixMs,
                       deleted AS Deleted, created_at_unix_ms AS CreatedAtUnixMs
                FROM messages
                WHERE (
                    @AllChannels = 1
                    OR channel_id IN (SELECT value FROM json_each(@ChannelIdsJson))
                )
                AND (
                    @AllTags = 1
                    OR (
                        @IncludeUncategorized = 1
                        AND json_array_length(tags_json) = 0
                    )
                    OR EXISTS (
                        SELECT 1
                        FROM json_each(messages.sync_tags_json) AS message_tag
                        WHERE message_tag.value IN (SELECT value FROM json_each(@TagIdsJson))
                    )
                )
                ORDER BY sequence DESC
                LIMIT @BatchSize;
                """,
                new
                {
                    scope.AllChannels,
                    scope.AllTags,
                    ChannelIdsJson = JsonSerializer.Serialize(
                        scope.ChannelIds.Order(StringComparer.Ordinal).ToArray()
                    ),
                    TagIdsJson = JsonSerializer.Serialize(
                        scope.TagIds.Order(StringComparer.Ordinal).ToArray()
                    ),
                    IncludeUncategorized = scope.TagIds.Contains(MessageLimits.UncategorizedTagId),
                    BatchSize = batchSize,
                }
            )
            .AsList();
        rows.Reverse();
        long latestSequence = connection.ExecuteScalar<long>(
            "SELECT COALESCE(MAX(sequence), 0) FROM messages;"
        );

        return new MessageSyncBatch
        {
            Messages = rows.Select(row => Map(row, IsCurrentScopeVisible(row, scope))).ToArray(),
            NextCursor = latestSequence,
            HasMore = false,
        };
    }

    /// <summary>
    /// 删除早于保留期限的消息，并通过外键级联清除其幂等记录。
    /// </summary>
    /// <param name="createdBefore">保留截止 UTC 时间。</param>
    /// <returns>本次删除的消息记录数量。</returns>
    public int DeleteMessagesCreatedBefore(DateTimeOffset createdBefore)
    {
        using var connection = OpenConnection();
        return connection.Execute(
            "DELETE FROM messages WHERE created_at_unix_ms < @Cutoff;",
            new { Cutoff = createdBefore.ToUnixTimeMilliseconds() }
        );
    }

    /// <summary>
    /// 执行共用的游标、批量范围和可见性检查。
    /// </summary>
    /// <param name="afterSequence">上次成功提交的独占游标。</param>
    /// <param name="batchSize">请求的消息数量。</param>
    /// <param name="scope">可选的订阅权限；null 表示读取全部消息。</param>
    /// <returns>下一批消息及其游标。</returns>
    private MessageSyncBatch GetBatchCore(long afterSequence, int batchSize, CredentialScope? scope)
    {
        if (afterSequence < 0)
        {
            throw new MessageValidationException("invalid_cursor", "同步游标不能为负数。");
        }

        if (batchSize is < 1 or > MessageLimits.MaximumBatchSize)
        {
            throw new MessageValidationException(
                "invalid_batch_size",
                "单批同步消息数量必须介于 1 至 100 条。"
            );
        }

        using var connection = OpenConnection();
        List<MessageDbRow> rows = connection
            .Query<MessageDbRow>(
                """
                SELECT sequence AS Sequence, id AS Id, channel_id AS ChannelId,
                       content_type AS ContentType, content AS Content, tags_json AS TagsJson,
                       sync_tags_json AS SyncTagsJson, credential_id AS CredentialId,
                       revision AS Revision, updated_at_unix_ms AS UpdatedAtUnixMs,
                       deleted AS Deleted, created_at_unix_ms AS CreatedAtUnixMs
                FROM messages
                WHERE sequence > @AfterSequence
                  AND (
                      @AllChannels = 1
                      OR channel_id IN (SELECT value FROM json_each(@ChannelIdsJson))
                  )
                  AND (
                      @AllTags = 1
                      OR (
                          @IncludeUncategorized = 1
                          AND json_array_length(tags_json) = 0
                      )
                      OR EXISTS (
                          SELECT 1
                          FROM json_each(messages.sync_tags_json) AS message_tag
                          WHERE message_tag.value IN (SELECT value FROM json_each(@TagIdsJson))
                      )
                  )
                ORDER BY sequence
                LIMIT @FetchLimit;
                """,
                new
                {
                    AfterSequence = afterSequence,
                    FetchLimit = batchSize + 1,
                    AllChannels = scope?.AllChannels ?? true,
                    AllTags = scope?.AllTags ?? true,
                    ChannelIdsJson = JsonSerializer.Serialize(
                        scope is null
                            ? Array.Empty<string>()
                            : scope.ChannelIds.Order(StringComparer.Ordinal).ToArray()
                    ),
                    TagIdsJson = JsonSerializer.Serialize(
                        scope is null
                            ? Array.Empty<string>()
                            : scope.TagIds.Order(StringComparer.Ordinal).ToArray()
                    ),
                    IncludeUncategorized = scope?.TagIds.Contains(MessageLimits.UncategorizedTagId)
                        ?? false,
                }
            )
            .AsList();

        bool hasMore = rows.Count > batchSize;
        if (hasMore)
        {
            rows.RemoveAt(rows.Count - 1);
        }

        MessageEnvelope[] messages = rows.Select(row =>
                Map(row, scope is null || IsCurrentScopeVisible(row, scope))
            )
            .ToArray();
        long cursor = messages.Length == 0 ? afterSequence : messages[^1].Sequence;
        if (scope is not null && messages.Length == 0)
        {
            long latestSequence = connection.ExecuteScalar<long>(
                "SELECT COALESCE(MAX(sequence), 0) FROM messages;"
            );
            cursor = Math.Max(afterSequence, latestSequence);
        }

        return new MessageSyncBatch
        {
            Messages = messages,
            NextCursor = cursor,
            HasMore = hasMore,
        };
    }

    /// <summary>
    /// 使用当前存储配置打开新的 SQLite 连接。
    /// </summary>
    /// <returns>由调用方负责释放的已打开连接。</returns>
    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    /// <summary>
    /// 按已校验的序列号读取一条消息。
    /// </summary>
    /// <param name="connection">已打开的数据库连接。</param>
    /// <param name="transaction">保护幂等检查的事务。</param>
    /// <param name="sequence">已持久化的序列号。</param>
    /// <returns>映射后的消息。</returns>
    private static MessageEnvelope ReadByMessageId(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string messageId
    )
    {
        var row = connection.QuerySingle<MessageDbRow>(
            """
            SELECT sequence AS Sequence, id AS Id, channel_id AS ChannelId,
                   content_type AS ContentType, content AS Content, tags_json AS TagsJson,
                   sync_tags_json AS SyncTagsJson, credential_id AS CredentialId,
                   revision AS Revision, updated_at_unix_ms AS UpdatedAtUnixMs,
                   deleted AS Deleted, created_at_unix_ms AS CreatedAtUnixMs
            FROM messages
            WHERE id = @MessageId;
            """,
            new { MessageId = messageId },
            transaction
        );
        return Map(row);
    }

    /// <summary>
    /// 将数据库中的消息行转换为协议消息。
    /// </summary>
    /// <param name="row">Dapper 返回的数据库行。</param>
    /// <returns>包含解码标签和 UTC 时间的消息信封。</returns>
    private static MessageEnvelope Map(MessageDbRow row, bool currentlyVisible = true)
    {
        bool deleted = row.Deleted || !currentlyVisible;
        return new MessageEnvelope
        {
            Id = row.Id,
            Sequence = row.Sequence,
            ChannelId = row.ChannelId,
            ContentType = deleted ? MessageContentTypes.Markdown : row.ContentType,
            Content = deleted ? "" : row.Content,
            Tags = deleted ? [] : JsonSerializer.Deserialize<string[]>(row.TagsJson) ?? [],
            CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedAtUnixMs),
            Revision = row.Revision,
            UpdatedAt = row.UpdatedAtUnixMs is long updatedAt
                ? DateTimeOffset.FromUnixTimeMilliseconds(updatedAt)
                : null,
            Deleted = deleted,
        };
    }

    /// <summary>
    /// 判断消息的当前标签是否对指定订阅可见。
    /// </summary>
    /// <param name="row">数据库消息行。</param>
    /// <param name="scope">订阅权限范围。</param>
    /// <returns>当前正文可下发时为 true。</returns>
    private static bool IsCurrentScopeVisible(MessageDbRow row, CredentialScope scope)
    {
        if (scope.AllTags)
            return true;
        string[] tags = JsonSerializer.Deserialize<string[]>(row.TagsJson) ?? [];
        return tags.Length == 0
            ? scope.TagIds.Contains(MessageLimits.UncategorizedTagId)
            : tags.Any(scope.TagIds.Contains);
    }

    /// <summary>
    /// 将本次和以往的标签合并为增量同步的可见性路由集合。
    /// </summary>
    /// <param name="previousJson">此前累积的标签集合。</param>
    /// <param name="currentTags">本次消息标签。</param>
    /// <returns>按序号排序的去重标签，含曾经未分类时的标识。</returns>
    private static string[] MergeSyncTags(string previousJson, IReadOnlyList<string> currentTags)
    {
        var tags = new HashSet<string>(
            JsonSerializer.Deserialize<string[]>(previousJson) ?? [],
            StringComparer.Ordinal
        );
        foreach (string tag in currentTags)
            tags.Add(tag);
        if (currentTags.Count == 0)
            tags.Add(MessageLimits.UncategorizedTagId);
        return tags.Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// 创建新消息的同步可见性路由集合。
    /// </summary>
    /// <param name="tags">新消息标签。</param>
    /// <returns>路由标签。</returns>
    private static string[] InitialSyncTags(IReadOnlyList<string> tags) =>
        tags.Count == 0 ? [MessageLimits.UncategorizedTagId] : tags.ToArray();

    /// <summary>
    /// 对所有影响持久化结果的消息字段计算稳定指纹。
    /// </summary>
    /// <param name="request">已规范化的发送请求。</param>
    /// <returns>大写十六进制 SHA-256 摘要。</returns>
    private static string ComputeRequestHash(PublishMessageRequest request)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendHashField(hash, request.ChannelId);
        AppendHashField(hash, request.ContentType);
        AppendHashField(hash, request.Content);
        foreach (string tagId in request.Tags)
        {
            AppendHashField(hash, tagId);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>
    /// 将一个带长度前缀的 UTF-8 字段追加到幂等指纹。
    /// </summary>
    /// <param name="hash">正在构造的增量哈希。</param>
    /// <param name="value">待追加的字段值。</param>
    private static void AppendHashField(IncrementalHash hash, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        Span<byte> length = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(length, bytes.Length);
        hash.AppendData(length);
        hash.AppendData(bytes);
    }

    /// <summary>
    /// 在将可选幂等键写入 SQLite 前校验其格式。
    /// </summary>
    /// <param name="idempotencyKey">可选的请求幂等键。</param>
    /// <exception cref="MessageValidationException">键为空白或长度超过 128 个字符时抛出。</exception>
    private static void ValidateIdempotencyKey(string? idempotencyKey)
    {
        if (
            idempotencyKey is not null
            && (
                string.IsNullOrWhiteSpace(idempotencyKey)
                || idempotencyKey.Length > MessageLimits.MaximumIdempotencyKeyLength
            )
        )
        {
            throw new MessageValidationException(
                "invalid_idempotency_key",
                "幂等键长度必须为 1 至 128 个字符。"
            );
        }
    }
}

/// <summary>
/// 将一条持久化消息映射到 Dapper AOT 生成的行读取器。
/// </summary>
internal sealed class MessageDbRow
{
    /// <summary>
    /// 获取或设置消息站序列号。
    /// </summary>
    public long Sequence { get; set; }

    /// <summary>
    /// 获取或设置稳定的消息标识。
    /// </summary>
    public string Id { get; set; } = "";

    /// <summary>
    /// 获取或设置目标频道标识。
    /// </summary>
    public string ChannelId { get; set; } = "";

    /// <summary>
    /// 获取或设置内容格式标识。
    /// </summary>
    public string ContentType { get; set; } = "";

    /// <summary>
    /// 获取或设置消息正文。
    /// </summary>
    public string Content { get; set; } = "";

    /// <summary>
    /// 获取或设置序列化后的标签标识数组。
    /// </summary>
    public string TagsJson { get; set; } = "[]";

    /// <summary>
    /// 获取或设置消息历史版本曾用过的路由标签 JSON。
    /// </summary>
    public string SyncTagsJson { get; set; } = "[]";

    /// <summary>
    /// 获取或设置创建消息的发送凭据标识。
    /// </summary>
    public string CredentialId { get; set; } = "";

    /// <summary>
    /// 获取或设置当前修订号。
    /// </summary>
    public long Revision { get; set; } = 1;

    /// <summary>
    /// 获取或设置最近编辑时间的 Unix 毫秒值。
    /// </summary>
    public long? UpdatedAtUnixMs { get; set; }

    /// <summary>
    /// 获取或设置消息是否已删除。
    /// </summary>
    public bool Deleted { get; set; }

    /// <summary>
    /// 获取或设置以 Unix 毫秒表示的消息创建时间。
    /// </summary>
    public long CreatedAtUnixMs { get; set; }
}

/// <summary>
/// 将一条持久化幂等记录映射到 Dapper AOT 生成的行读取器。
/// </summary>
internal sealed class IdempotencyDbRow
{
    /// <summary>
    /// 获取或设置请求指纹。
    /// </summary>
    public string RequestHash { get; set; } = "";

    /// <summary>
    /// 获取或设置原始消息的稳定标识。
    /// </summary>
    public string MessageId { get; set; } = "";

    /// <summary>
    /// 获取或设置以 Unix 毫秒表示的过期时间。
    /// </summary>
    public long ExpiresAtUnixMs { get; set; }
}

/// <summary>
/// 表示管理页中的消息及其原发送凭据标识。
/// </summary>
/// <param name="Message">消息当前状态。</param>
/// <param name="CredentialId">原发送凭据标识。</param>
public sealed record StoredMessageDetails(MessageEnvelope Message, string CredentialId);

/// <summary>
/// 表示按倒序序列读取的管理消息页。
/// </summary>
/// <param name="Messages">当前页消息。</param>
/// <param name="NextBefore">下一页的独占游标。</param>
/// <param name="HasMore">是否还有下一页。</param>
public sealed record StoredMessagePage(
    IReadOnlyList<StoredMessageDetails> Messages,
    long? NextBefore,
    bool HasMore
);

/// <summary>
/// 表示更新请求中的预期修订号与当前消息版本不符。
/// </summary>
/// <param name="currentRevision">数据库中的当前修订号。</param>
public sealed class MessageRevisionConflictException(long currentRevision)
    : Exception("消息已被其他请求更新。")
{
    /// <summary>
    /// 获取数据库中的当前修订号。
    /// </summary>
    public long CurrentRevision { get; } = currentRevision;
}
