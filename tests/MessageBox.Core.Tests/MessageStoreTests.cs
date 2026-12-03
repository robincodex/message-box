using MessageBox.Core.Protocol;
using MessageBox.Core.Storage;
using MessageBox.Core.Validation;
using RobinCode.MessageBox.Client;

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
    /// 验证更新只替换当前消息，稳定保留标识、频道和创建时间，并递增修订号与序列。
    /// </summary>
    [Fact]
    public void UpdateMessage_ReplacesCurrentEnvelopeAndAdvancesRevisionAndSequence()
    {
        using var fixture = new StoreFixture();
        const string cardContent = """[{"type":"card","modules":[{"type":"divider"}]}]""";
        MessageEnvelope original = fixture
            .Store.Publish(Request("general", "before", "build"), "credential-1")
            .Message;
        fixture.Clock.Advance(TimeSpan.FromSeconds(3));

        MessageEnvelope updated = fixture.Store.UpdateMessage(
            original.Id,
            "credential-1",
            new UpdateMessageRequest
            {
                ContentType = MessageContentTypes.Card,
                Content = cardContent,
                Tags = ["ops"],
                ExpectedRevision = 1,
            }
        )!;

        Assert.Equal(original.Id, updated.Id);
        Assert.Equal(original.ChannelId, updated.ChannelId);
        Assert.Equal(original.CreatedAt, updated.CreatedAt);
        Assert.Equal((2L, 2L), (updated.Sequence, updated.Revision));
        Assert.Equal(DateTimeOffset.UnixEpoch.AddSeconds(3), updated.UpdatedAt);
        Assert.Equal(
            ("card", cardContent, false),
            (updated.ContentType, updated.Content, updated.Deleted)
        );
        Assert.Equal(["ops"], updated.Tags);
        MessageEnvelope synced = Assert.Single(fixture.Store.GetBatch(original.Sequence).Messages);
        Assert.Equal(
            (updated.Id, updated.Sequence, updated.Revision, updated.Content),
            (synced.Id, synced.Sequence, synced.Revision, synced.Content)
        );
        Assert.Equal(updated.Tags, synced.Tags);
        Assert.Single(fixture.Store.GetAdminMessages(null).Messages);
    }

    /// <summary>
    /// 验证更新拒绝其他凭据，并在预期修订号冲突时不修改消息。
    /// </summary>
    [Fact]
    public void UpdateMessage_EnforcesOwnerAndExpectedRevision()
    {
        using var fixture = new StoreFixture();
        MessageEnvelope original = fixture
            .Store.Publish(Request("general", "original"), "owner")
            .Message;
        var update = new UpdateMessageRequest { Content = "changed", ExpectedRevision = 2 };

        Assert.Null(fixture.Store.UpdateMessage(original.Id, "other", update));
        MessageRevisionConflictException conflict = Assert.Throws<MessageRevisionConflictException>(
            () =>
                fixture.Store.UpdateMessage(original.Id, "owner", update)
        );

        Assert.Equal(1, conflict.CurrentRevision);
        MessageEnvelope unchanged = Assert.Single(fixture.Store.GetBatch(0).Messages);
        Assert.Equal(
            (original.Id, original.Sequence, original.Revision, original.Content),
            (unchanged.Id, unchanged.Sequence, unchanged.Revision, unchanged.Content)
        );
    }

    /// <summary>
    /// 验证删除产生空墓碑、重复删除不推进游标，并禁止后续编辑。
    /// </summary>
    [Fact]
    public void DeleteMessage_CreatesIdempotentTombstoneAndPreventsUpdate()
    {
        using var fixture = new StoreFixture();
        MessageEnvelope original = fixture
            .Store.Publish(Request("general", "original", "build"), "owner")
            .Message;

        Assert.False(fixture.Store.DeleteMessage(original.Id, "other"));
        Assert.True(fixture.Store.DeleteMessage(original.Id, "owner"));
        MessageEnvelope tombstone = Assert.Single(
            fixture.Store.GetBatch(original.Sequence).Messages
        );
        long sequenceAfterDelete = tombstone.Sequence;
        Assert.True(fixture.Store.DeleteMessage(original.Id, "owner"));

        Assert.Equal(original.Id, tombstone.Id);
        Assert.Equal(original.CreatedAt, tombstone.CreatedAt);
        Assert.Equal(2, tombstone.Revision);
        Assert.Equal(2, sequenceAfterDelete);
        Assert.Equal(DateTimeOffset.UnixEpoch, tombstone.UpdatedAt);
        Assert.True(tombstone.Deleted);
        Assert.Equal("", tombstone.Content);
        Assert.Empty(tombstone.Tags);
        Assert.Empty(fixture.Store.GetBatch(sequenceAfterDelete).Messages);
        Assert.Null(
            fixture.Store.UpdateMessage(
                original.Id,
                "owner",
                new UpdateMessageRequest { Content = "resurrect" }
            )
        );
    }

    /// <summary>
    /// 验证管理员删除不要求发送凭据，并为订阅端生成消息墓碑。
    /// </summary>
    [Fact]
    public void DeleteMessage_AdminDeletesMessageWithoutCredential()
    {
        using var fixture = new StoreFixture();
        MessageEnvelope original = fixture
            .Store.Publish(Request("general", "original"), "owner")
            .Message;

        Assert.True(fixture.Store.DeleteMessage(original.Id));

        MessageEnvelope tombstone = Assert.Single(
            fixture.Store.GetBatch(original.Sequence).Messages
        );
        Assert.Equal(original.Id, tombstone.Id);
        Assert.True(tombstone.Deleted);
    }

    /// <summary>
    /// 验证标签变更向旧标签订阅者发送空墓碑，向新标签订阅者发送更新正文。
    /// </summary>
    [Fact]
    public void GetBatch_TagScopeTransitionRedactsOutOfScopeUpdate()
    {
        using var fixture = new StoreFixture();
        MessageEnvelope original = fixture
            .Store.Publish(Request("general", "visible before", "build"), "owner")
            .Message;
        fixture.Store.UpdateMessage(
            original.Id,
            "owner",
            new UpdateMessageRequest { Content = "visible after", Tags = ["ops"] }
        );
        var previousTagScope = new CredentialScope
        {
            AllChannels = true,
            TagIds = new HashSet<string>(["build"], StringComparer.Ordinal),
        };
        var currentTagScope = new CredentialScope
        {
            AllChannels = true,
            TagIds = new HashSet<string>(["ops"], StringComparer.Ordinal),
        };

        MessageEnvelope previousTagEvent = Assert.Single(
            fixture.Store.GetBatch(original.Sequence, previousTagScope).Messages
        );
        MessageEnvelope currentTagEvent = Assert.Single(
            fixture.Store.GetBatch(original.Sequence, currentTagScope).Messages
        );

        Assert.True(previousTagEvent.Deleted);
        Assert.Equal("", previousTagEvent.Content);
        Assert.Empty(previousTagEvent.Tags);
        Assert.False(currentTagEvent.Deleted);
        Assert.Equal("visible after", currentTagEvent.Content);
        Assert.Equal(["ops"], currentTagEvent.Tags);
    }

    /// <summary>
    /// 验证管理消息按游标倒序分页，并将正文搜索字符按字面值匹配。
    /// </summary>
    [Fact]
    public void GetAdminMessages_PaginatesInDescendingOrderAndFiltersLiterally()
    {
        using var fixture = new StoreFixture();
        MessageEnvelope first = fixture
            .Store.Publish(Request("build", "needle %_value", "ops"), "credential-1")
            .Message;
        MessageEnvelope second = fixture
            .Store.Publish(Request("alerts", "different", "urgent"), "credential-2")
            .Message;
        MessageEnvelope third = fixture
            .Store.Publish(Request("build", "last", "ops"), "credential-1")
            .Message;

        StoredMessagePage page = fixture.Store.GetAdminMessages(null, 2);
        StoredMessagePage next = fixture.Store.GetAdminMessages(page.NextBefore, 2);
        StoredMessagePage filtered = fixture.Store.GetAdminMessages(
            null,
            channelId: "build",
            tagId: "ops",
            search: "%_"
        );

        Assert.Equal([third.Id, second.Id], page.Messages.Select(item => item.Message.Id));
        Assert.True(page.HasMore);
        Assert.Equal(second.Sequence, page.NextBefore);
        Assert.Equal([first.Id], next.Messages.Select(item => item.Message.Id));
        Assert.False(next.HasMore);
        Assert.Equal([first.Id], filtered.Messages.Select(item => item.Message.Id));
        Assert.Equal("credential-1", filtered.Messages[0].CredentialId);
    }

    /// <summary>
    /// 验证管理消息查询拒绝非正的游标。
    /// </summary>
    /// <param name="before">无效的独占游标。</param>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void GetAdminMessages_RejectsNonPositiveCursor(long before)
    {
        using var fixture = new StoreFixture();

        MessageValidationException exception = Assert.Throws<MessageValidationException>(() =>
            fixture.Store.GetAdminMessages(before)
        );

        Assert.Equal("invalid_message_query", exception.Code);
    }

    /// <summary>
    /// 验证管理消息查询仅接受 1 至 50 条的页大小。
    /// </summary>
    /// <param name="limit">无效页大小。</param>
    [Theory]
    [InlineData(0)]
    [InlineData(51)]
    public void GetAdminMessages_RejectsPageSizeOutsideOneToFifty(int limit)
    {
        using var fixture = new StoreFixture();

        MessageValidationException exception = Assert.Throws<MessageValidationException>(() =>
            fixture.Store.GetAdminMessages(null, limit)
        );

        Assert.Equal("invalid_message_query", exception.Code);
    }

    /// <summary>
    /// 验证管理消息查询拒绝超过 200 个字符的搜索词。
    /// </summary>
    [Fact]
    public void GetAdminMessages_RejectsSearchLongerThan200Characters()
    {
        using var fixture = new StoreFixture();

        MessageValidationException exception = Assert.Throws<MessageValidationException>(() =>
            fixture.Store.GetAdminMessages(null, search: new string('a', 201))
        );

        Assert.Equal("invalid_message_query", exception.Code);
    }

    /// <summary>
    /// 验证发送幂等记录通过稳定 id 查找，在原消息更新序列后仍能重放。
    /// </summary>
    [Fact]
    public void Publish_ActiveIdempotencyKeyAfterUpdateReturnsCurrentMessage()
    {
        using var fixture = new StoreFixture();
        MessageEnvelope original = fixture
            .Store.Publish(Request("general", "original"), "credential-1", "key")
            .Message;
        MessageEnvelope updated = fixture.Store.UpdateMessage(
            original.Id,
            "credential-1",
            new UpdateMessageRequest { Content = "updated" }
        )!;

        PublishMessageResult retry = fixture.Store.Publish(
            Request("general", "original"),
            "credential-1",
            "key"
        );

        Assert.True(retry.IsDuplicate);
        Assert.Equal(
            (updated.Id, updated.Sequence, updated.Revision, updated.Content),
            (
                retry.Message.Id,
                retry.Message.Sequence,
                retry.Message.Revision,
                retry.Message.Content
            )
        );
        Assert.Single(fixture.Store.GetBatch(0).Messages);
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
