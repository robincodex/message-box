using MessageBox.Core.Protocol;
using MessageBox.Core.Storage;
using MessageBox.Core.Validation;

namespace MessageBox.Core.Tests;

/// <summary>
/// 验证消息持久化、幂等处理及有界序列同步。
/// </summary>
public sealed class MessageStoreTests
{
    /// <summary>
    /// 验证新建存储实例后仍可读取消息正文、标签、UTC 创建时间及递增游标。
    /// </summary>
    [Fact]
    public void Publish_PersistsMessageAndReadsItBackInSequenceOrder()
    {
        using var fixture = new StoreFixture();
        var first = fixture.Store.Publish(
            Request("alerts", "first", "ops", "build"),
            "credential-1"
        );
        var second = new MessageStore(fixture.DatabasePath, fixture.Clock).Publish(
            Request("alerts", "second"),
            "credential-1"
        );

        var batch = fixture.Store.GetBatch(0);

        Assert.Equal(1, first.Message.Sequence);
        Assert.Equal(2, second.Message.Sequence);
        Assert.Equal(["build", "ops"], first.Message.Tags);
        Assert.Equal(DateTimeOffset.UnixEpoch, first.Message.CreatedAt);
        Assert.Equal(["first", "second"], batch.Messages.Select(message => message.Content));
        Assert.Equal(2, batch.NextCursor);
        Assert.False(batch.HasMore);
    }

    /// <summary>
    /// 验证有效幂等键的重试会返回原消息，且不会新增记录。
    /// </summary>
    [Fact]
    public void Publish_ActiveIdempotencyKeyReturnsOriginalMessage()
    {
        using var fixture = new StoreFixture();
        var first = fixture.Store.Publish(Request("alerts", "same"), "credential-1", "request-1");
        var retry = fixture.Store.Publish(Request("alerts", "same"), "credential-1", "request-1");

        var batch = fixture.Store.GetBatch(0);

        Assert.False(first.IsDuplicate);
        Assert.True(retry.IsDuplicate);
        Assert.Equal(first.Message.Id, retry.Message.Id);
        Assert.Single(batch.Messages);
    }

    /// <summary>
    /// 验证有效幂等键用于不同内容时产生冲突，且冲突消息不会入库。
    /// </summary>
    [Fact]
    public void Publish_ActiveIdempotencyKeyWithDifferentRequestConflicts()
    {
        using var fixture = new StoreFixture();
        fixture.Store.Publish(Request("alerts", "first"), "credential-1", "request-1");

        Assert.Throws<IdempotencyConflictException>(() =>
            fixture.Store.Publish(Request("alerts", "changed"), "credential-1", "request-1")
        );

        Assert.Single(fixture.Store.GetBatch(0).Messages);
    }

    /// <summary>
    /// 验证未提供幂等键时，相同内容会作为两条独立消息保存。
    /// </summary>
    [Fact]
    public void Publish_WithoutIdempotencyKeyStoresIdenticalContentTwice()
    {
        using var fixture = new StoreFixture();
        var first = fixture.Store.Publish(Request("alerts", "repeat"), "credential-1");
        var second = fixture.Store.Publish(Request("alerts", "repeat"), "credential-1");

        Assert.NotEqual(first.Message.Id, second.Message.Id);
        Assert.Equal(2, fixture.Store.GetBatch(0).Messages.Count);
    }

    /// <summary>
    /// 验证幂等键按 API 凭据隔离。
    /// </summary>
    [Fact]
    public void Publish_SameKeyOnDifferentCredentialsCreatesSeparateMessages()
    {
        using var fixture = new StoreFixture();
        var first = fixture.Store.Publish(Request("alerts", "one"), "credential-1", "request-1");
        var second = fixture.Store.Publish(Request("alerts", "two"), "credential-2", "request-1");

        Assert.NotEqual(first.Message.Id, second.Message.Id);
        Assert.Equal(2, fixture.Store.GetBatch(0).Messages.Count);
    }

    /// <summary>
    /// 验证幂等键在五分钟前仍有效，并在五分钟边界准时过期。
    /// </summary>
    [Fact]
    public void Publish_IdempotencyKeyExpiresAtFiveMinuteBoundary()
    {
        using var fixture = new StoreFixture();
        var first = fixture.Store.Publish(Request("alerts", "same"), "credential-1", "request-1");
        fixture.Clock.Advance(MessageLimits.IdempotencyKeyLifetime - TimeSpan.FromMilliseconds(1));
        var beforeExpiry = fixture.Store.Publish(
            Request("alerts", "same"),
            "credential-1",
            "request-1"
        );
        fixture.Clock.Advance(TimeSpan.FromMilliseconds(1));
        var atExpiry = fixture.Store.Publish(
            Request("alerts", "same"),
            "credential-1",
            "request-1"
        );

        Assert.True(beforeExpiry.IsDuplicate);
        Assert.False(atExpiry.IsDuplicate);
        Assert.NotEqual(first.Message.Id, atExpiry.Message.Id);
        Assert.Equal(2, fixture.Store.GetBatch(0).Messages.Count);
    }

    /// <summary>
    /// 验证同凭据、同幂等键的并发重试只会持久化一条消息。
    /// </summary>
    [Fact]
    public async Task Publish_ConcurrentRetriesPersistOneMessage()
    {
        using var fixture = new StoreFixture();
        var results = await Task.WhenAll(
            Enumerable
                .Range(0, 12)
                .Select(_ =>
                    Task.Run(() =>
                        fixture.Store.Publish(
                            Request("alerts", "same"),
                            "credential-1",
                            "request-1"
                        )
                    )
                )
        );

        Assert.Single(results.Select(result => result.Message.Id).Distinct(StringComparer.Ordinal));
        Assert.Single(fixture.Store.GetBatch(0).Messages);
    }

    /// <summary>
    /// 验证每批最多返回 100 条，并正确报告后续批次是否存在。
    /// </summary>
    [Fact]
    public void GetBatch_ReturnsAtMost100AndReportsMoreMessages()
    {
        using var fixture = new StoreFixture();
        for (int index = 0; index < MessageLimits.MaximumBatchSize + 1; index++)
        {
            fixture.Store.Publish(Request("alerts", index.ToString()), "credential-1");
        }

        var first = fixture.Store.GetBatch(0);
        var second = fixture.Store.GetBatch(first.NextCursor);

        Assert.Equal(100, first.Messages.Count);
        Assert.True(first.HasMore);
        Assert.Equal(100, first.NextCursor);
        Assert.Single(second.Messages);
        Assert.False(second.HasMore);
        Assert.Equal(101, second.NextCursor);
    }

    /// <summary>
    /// 验证首次同步选择最新的 100 条可见消息，并将游标越过较早历史。
    /// </summary>
    [Fact]
    public void GetLatestBatch_ReturnsMostRecentHundredAndSkipsOlderHistory()
    {
        using var fixture = new StoreFixture();
        for (int index = 1; index <= MessageLimits.MaximumBatchSize + 1; index++)
        {
            fixture.Store.Publish(Request("alerts", index.ToString()), "credential-1");
        }

        MessageSyncBatch initial = fixture.Store.GetLatestBatch(
            new CredentialScope { AllChannels = true, AllTags = true }
        );
        MessageSyncBatch followUp = fixture.Store.GetBatch(initial.NextCursor);

        Assert.Equal(100, initial.Messages.Count);
        Assert.Equal("2", initial.Messages[0].Content);
        Assert.Equal("101", initial.Messages[^1].Content);
        Assert.Equal(101, initial.NextCursor);
        Assert.False(initial.HasMore);
        Assert.Empty(followUp.Messages);
    }

    /// <summary>
    /// 验证调用方不能将协议批次上限提高到 100 条以上。
    /// </summary>
    [Fact]
    public void GetBatch_RejectsBatchSizeAbove100()
    {
        using var fixture = new StoreFixture();

        var exception = Assert.Throws<MessageValidationException>(() =>
            fixture.Store.GetBatch(0, MessageLimits.MaximumBatchSize + 1)
        );

        Assert.Equal("invalid_batch_size", exception.Code);
    }

    /// <summary>
    /// 验证负游标会被拒绝，而不会被静默重置。
    /// </summary>
    [Fact]
    public void GetBatch_RejectsNegativeCursor()
    {
        using var fixture = new StoreFixture();

        var exception = Assert.Throws<MessageValidationException>(() => fixture.Store.GetBatch(-1));

        Assert.Equal("invalid_cursor", exception.Code);
    }

    /// <summary>
    /// 验证订阅任一标签命中时返回完整消息标签，并排除其他频道和标签。
    /// </summary>
    [Fact]
    public void GetBatch_FiltersByChannelAndAnySelectedTagWithoutRedactingMessageTags()
    {
        using var fixture = new StoreFixture();
        fixture.Store.Publish(Request("build", "both", "build", "internal"), "publisher");
        fixture.Store.Publish(Request("build", "other-tag", "ops"), "publisher");
        fixture.Store.Publish(Request("alerts", "other-channel", "build"), "publisher");
        var scope = new CredentialScope
        {
            ChannelIds = new HashSet<string>(["build"], StringComparer.Ordinal),
            TagIds = new HashSet<string>(["build"], StringComparer.Ordinal),
        };

        MessageSyncBatch batch = fixture.Store.GetBatch(0, scope);

        Assert.Equal(["both"], batch.Messages.Select(message => message.Content));
        Assert.Equal(["build", "internal"], batch.Messages[0].Tags);
        Assert.Equal(1, batch.NextCursor);
        Assert.False(batch.HasMore);
    }

    /// <summary>
    /// 验证未分类授权只匹配无标签消息，空标签范围不会意外读取消息。
    /// </summary>
    [Fact]
    public void GetBatch_UncategorizedRequiresExplicitSelectionAndEmptyScopeAdvancesCursor()
    {
        using var fixture = new StoreFixture();
        fixture.Store.Publish(Request("general", "uncategorized"), "publisher");
        fixture.Store.Publish(Request("general", "tagged", "build"), "publisher");
        var emptyScope = new CredentialScope
        {
            ChannelIds = new HashSet<string>(["general"], StringComparer.Ordinal),
        };
        var uncategorizedScope = new CredentialScope
        {
            ChannelIds = new HashSet<string>(["general"], StringComparer.Ordinal),
            TagIds = new HashSet<string>(
                [MessageLimits.UncategorizedTagId],
                StringComparer.Ordinal
            ),
        };

        MessageSyncBatch emptyBatch = fixture.Store.GetBatch(0, emptyScope);
        MessageSyncBatch uncategorizedBatch = fixture.Store.GetBatch(0, uncategorizedScope);

        Assert.Empty(emptyBatch.Messages);
        Assert.Equal(2, emptyBatch.NextCursor);
        Assert.Equal(
            ["uncategorized"],
            uncategorizedBatch.Messages.Select(message => message.Content)
        );
        Assert.Equal(1, uncategorizedBatch.NextCursor);
    }

    /// <summary>
    /// 验证站端保留清理只删除截止时间之前的消息，并且新消息序列不会回退。
    /// </summary>
    [Fact]
    public void DeleteMessagesCreatedBefore_RemovesOnlyExpiredRowsAndKeepsSequenceMonotonic()
    {
        using var fixture = new StoreFixture();
        fixture.Store.Publish(Request("general", "expired"), "publisher", "expired-key");
        fixture.Clock.Advance(TimeSpan.FromDays(30));
        fixture.Store.Publish(Request("general", "retained"), "publisher", "retained-key");

        int deleted = fixture.Store.DeleteMessagesCreatedBefore(fixture.Clock.GetUtcNow());
        var next = fixture.Store.Publish(Request("general", "new"), "publisher", "new-key");
        var remaining = fixture.Store.GetBatch(0);

        Assert.Equal(1, deleted);
        Assert.Equal(["retained", "new"], remaining.Messages.Select(message => message.Content));
        Assert.Equal(3, next.Message.Sequence);
        Assert.Equal(3, remaining.NextCursor);
    }

    /// <summary>
    /// 使用固定频道和调用方指定的正文、标签创建发送请求。
    /// </summary>
    /// <param name="channelId">目标频道标识。</param>
    /// <param name="content">消息正文。</param>
    /// <param name="tags">可选标签标识。</param>
    /// <returns>消息发送请求。</returns>
    private static PublishMessageRequest Request(
        string channelId,
        string content,
        params string[] tags
    ) =>
        new()
        {
            ChannelId = channelId,
            Content = content,
            Tags = tags,
        };
}
