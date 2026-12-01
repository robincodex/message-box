using MessageBox.Core.Client;
using MessageBox.Core.Protocol;
using MessageBox.Core.Storage;
using Microsoft.Data.Sqlite;

namespace MessageBox.Core.Tests;

/// <summary>
/// 验证客户端缓存的事务边界、去重、游标和独立保留策略。
/// </summary>
public sealed class ClientStoreTests
{
    /// <summary>
    /// 获取不含真实令牌的测试连接。
    /// </summary>
    private static readonly SubscriptionLink Link = new(
        new Uri("https://station.example/"),
        "test-token"
    );

    /// <summary>
    /// 验证订阅快照、平台密文和本地名称持久化，并拒绝同站同凭据重复添加。
    /// </summary>
    [Fact]
    public void AddSubscription_PersistsAndRejectsDuplicateCredential()
    {
        using var fixture = new StoreFixture();
        var store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        store.AddSubscription(Link, Info("first"), " 工作电脑 ", "platform-ciphertext");
        var reopened = new ClientStore(fixture.DatabasePath, fixture.Clock);
        LocalSubscription subscription = Assert.Single(reopened.GetSubscriptions());

        Assert.Equal("工作电脑", subscription.Name);
        Assert.Equal("platform-ciphertext", subscription.ProtectedToken);
        Assert.Equal("https://station.example/", subscription.BaseAddress);
        Assert.Equal("station", subscription.StationId);
        Assert.Equal("first", subscription.Info.Id);
        Assert.False(subscription.IsInitialized);
        Assert.Throws<InvalidOperationException>(() =>
            reopened.AddSubscription(Link, Info("first"), "Duplicate", "encrypted")
        );
        Assert.Single(reopened.GetSubscriptions());
    }

    /// <summary>
    /// 验证批次重放不会重复消息，同站多订阅独立归属，不同站相同消息标识不会误合并。
    /// </summary>
    [Fact]
    public void ApplyBatch_DeduplicatesReplayAndKeepsIndependentMembership()
    {
        using var fixture = new StoreFixture();
        var store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        string first = store.AddSubscription(Link, Info("first"), "First", "encrypted");
        string second = store.AddSubscription(Link, Info("second"), "Second", "encrypted");
        string other = store.AddSubscription(Link, Info("third", "other"), "Other", "encrypted");
        MessageSyncBatch batch = Batch(
            2,
            Message("shared", 1, "alerts", "build", "internal"),
            Message("second", 2)
        );
        store.ApplyBatch(first, batch);
        store.ApplyBatch(first, batch);
        store.ApplyBatch(second, Batch(1, batch.Messages[0]));
        store.ApplyBatch(other, Batch(1, batch.Messages[0]));

        Assert.Equal(
            new[] { "second", "shared" },
            store.GetMessages(first).Select(item => item.Message.Id)
        );
        CachedMessage scoped = Assert.Single(store.GetMessages(second, "alerts"));
        Assert.Equal("shared", scoped.Message.Id);
        Assert.Equal("# Test\n\"中文\"", scoped.Message.Content);
        Assert.Equal(DateTimeOffset.UnixEpoch, scoped.Message.CreatedAt);
        Assert.Equal(new[] { "build", "internal" }, scoped.Message.Tags);
        Assert.Equal(3, store.GetMessages().Count);
        Assert.Equal(2, store.GetMessages().Count(item => item.Message.Id == "shared"));
        Assert.Empty(store.GetMessages(second, "general"));
        Assert.Equal(2, store.GetSubscriptions().Single(item => item.Id == first).Cursor);
        Assert.Equal(1, store.GetSubscriptions().Single(item => item.Id == second).Cursor);
    }

    /// <summary>
    /// 验证 SQLite 在第二条写入失败时回滚第一条、订阅归属与游标。
    /// </summary>
    [Fact]
    public void ApplyBatch_DatabaseFailureRollsBackMessagesAndCursor()
    {
        using var fixture = new StoreFixture();
        var store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        string id = store.AddSubscription(Link, Info("first"), "First", "encrypted");
        using (
            var connection = new SqliteConnection(
                $"Data Source={fixture.DatabasePath};Pooling=False"
            )
        )
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                CREATE TRIGGER reject_test_message BEFORE INSERT ON client_messages
                WHEN NEW.id = 'fail' BEGIN SELECT RAISE(ABORT, 'test failure'); END;
                """;
            command.ExecuteNonQuery();
        }

        Assert.Throws<SqliteException>(() =>
            store.ApplyBatch(id, Batch(2, Message("ok", 1), Message("fail", 2)))
        );

        Assert.Empty(store.GetMessages());
        Assert.Empty(store.GetMessages(id));
        LocalSubscription subscription = Assert.Single(store.GetSubscriptions());
        Assert.Equal(0, subscription.Cursor);
        Assert.False(subscription.IsInitialized);
    }

    /// <summary>
    /// 验证批次中的乱序消息不能产生部分提交。
    /// </summary>
    [Fact]
    public void ApplyBatch_InvalidOrderLeavesCacheUnchanged()
    {
        using var fixture = new StoreFixture();
        var store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        string id = store.AddSubscription(Link, Info("first"), "First", "encrypted");

        Assert.Throws<InvalidDataException>(() =>
            store.ApplyBatch(id, Batch(3, Message("first", 2), Message("second", 1)))
        );
        Assert.Empty(store.GetMessages());
        Assert.False(Assert.Single(store.GetSubscriptions()).IsInitialized);
    }

    /// <summary>
    /// 验证空的首次同步也持久化游标，旧批次重放不会回退进度。
    /// </summary>
    [Fact]
    public void ApplyBatch_EmptyInitialAndOldReplayNeverRegressCursor()
    {
        using var fixture = new StoreFixture();
        var store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        string id = store.AddSubscription(Link, Info("first"), "First", "encrypted");
        store.ApplyBatch(id, Batch(42));
        store.ApplyBatch(id, Batch(2, Message("old", 2)));

        LocalSubscription subscription = Assert.Single(
            new ClientStore(fixture.DatabasePath).GetSubscriptions()
        );
        Assert.True(subscription.IsInitialized);
        Assert.Equal(42, subscription.Cursor);
        Assert.Equal("old", Assert.Single(store.GetMessages()).Message.Id);
    }

    /// <summary>
    /// 验证远端目录可刷新，但不能将既有订阅切换为不同的消息站。
    /// </summary>
    [Fact]
    public void UpdateInfo_RefreshesDirectoryAndRejectsIdentityChange()
    {
        using var fixture = new StoreFixture();
        var store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        string id = store.AddSubscription(Link, Info("first"), "Local name", "encrypted");
        store.UpdateInfo(id, Info("first") with { Name = "Renamed station" });
        Assert.Throws<InvalidDataException>(() => store.UpdateInfo(id, Info("first", "different")));

        LocalSubscription subscription = Assert.Single(store.GetSubscriptions());
        Assert.Equal("Renamed station", subscription.Info.Name);
        Assert.Equal("Local name", subscription.Name);
        Assert.Equal("station", subscription.StationId);
    }

    /// <summary>
    /// 验证撤销后仍可读取完整缓存。
    /// </summary>
    [Fact]
    public void MarkRevoked_PreservesDownloadedMessages()
    {
        using var fixture = new StoreFixture();
        var store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        string id = store.AddSubscription(Link, Info("first"), "First", "encrypted");
        store.ApplyBatch(id, Batch(1, Message("kept", 1)));
        store.MarkRevoked(id);

        Assert.True(Assert.Single(store.GetSubscriptions()).IsRevoked);
        Assert.Equal("kept", Assert.Single(store.GetMessages(id)).Message.Id);
    }

    /// <summary>
    /// 验证本地保留期按接收时间计算，恰好 90 天保留，超过后清理且不回退游标。
    /// </summary>
    [Fact]
    public void DeleteExpired_UsesReceiptBoundaryAndPreservesCursor()
    {
        using var fixture = new StoreFixture();
        var store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        string id = store.AddSubscription(Link, Info("first"), "First", "encrypted");
        store.ApplyBatch(id, Batch(1, Message("old", 1)));
        fixture.Clock.Advance(TimeSpan.FromDays(90));
        Assert.Equal(0, store.DeleteExpired());
        store.ApplyBatch(id, Batch(2, Message("newly-downloaded", 2)));
        fixture.Clock.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal(1, store.DeleteExpired());
        Assert.Equal("newly-downloaded", Assert.Single(store.GetMessages(id)).Message.Id);
        Assert.Equal(2, Assert.Single(store.GetSubscriptions()).Cursor);
    }

    /// <summary>
    /// 构建带有稳定身份和可见目录的测试订阅。
    /// </summary>
    /// <param name="credentialId">远端凭据标识。</param>
    /// <param name="stationId">可选站点标识。</param>
    /// <returns>测试用目录快照。</returns>
    private static SubscriptionInfo Info(string credentialId, string stationId = "station") =>
        new()
        {
            Id = credentialId,
            StationId = stationId,
            Name = "Station",
            Channels = [new() { Id = "general", Name = "General" }],
        };

    /// <summary>
    /// 构建具有明确游标的测试批次。
    /// </summary>
    /// <param name="cursor">下一游标。</param>
    /// <param name="messages">有序消息。</param>
    /// <returns>测试批次。</returns>
    private static MessageSyncBatch Batch(long cursor, params MessageEnvelope[] messages) =>
        new() { NextCursor = cursor, Messages = messages };

    /// <summary>
    /// 构建可验证完整正文和标签的固定消息。
    /// </summary>
    /// <param name="id">消息标识。</param>
    /// <param name="sequence">站内序列。</param>
    /// <param name="channel">频道标识。</param>
    /// <param name="tags">标签列表。</param>
    /// <returns>测试消息。</returns>
    private static MessageEnvelope Message(
        string id,
        long sequence,
        string channel = "general",
        params string[] tags
    ) =>
        new()
        {
            Id = id,
            Sequence = sequence,
            ChannelId = channel,
            Content = "# Test\n\"中文\"",
            Tags = tags,
            CreatedAt = DateTimeOffset.UnixEpoch,
        };
}
