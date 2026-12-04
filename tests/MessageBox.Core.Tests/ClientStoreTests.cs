using System.Net.Http.Headers;
using MessageBox.Core.Client;
using MessageBox.Core.Protocol;
using MessageBox.Core.Storage;
using MessageBox.Core.Validation;
using Microsoft.Data.Sqlite;
using RobinCode.MessageBox.Client;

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
    /// 验证高修订号覆盖原消息、旧版本重放被忽略且更新不刷新本地接收时间。
    /// </summary>
    [Fact]
    public void ApplyBatch_HigherRevisionReplacesAndStaleRevisionIsIgnored()
    {
        using var fixture = new StoreFixture();
        var store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        string id = store.AddSubscription(Link, Info("first"), "First", "encrypted");
        MessageEnvelope original = Copy(Message("message", 1), content: "original");
        store.ApplyBatch(id, Batch(1, original));
        fixture.Clock.Advance(TimeSpan.FromDays(1));
        MessageEnvelope updated = Copy(
            original,
            sequence: 2,
            content: "updated",
            revision: 2,
            updatedAt: fixture.Clock.GetUtcNow()
        );
        store.ApplyBatch(id, Batch(2, updated));
        store.ApplyBatch(id, Batch(3, Copy(original, sequence: 3, content: "stale")));

        CachedMessage cached = Assert.Single(store.GetMessages(id));
        Assert.Equal(
            ("updated", 2L, 2L),
            (cached.Message.Content, cached.Message.Sequence, cached.Message.Revision)
        );
        fixture.Clock.Advance(TimeSpan.FromDays(89) + TimeSpan.FromMilliseconds(1));

        Assert.Equal(1, store.DeleteExpired());
        Assert.Empty(store.GetMessages(id));
        Assert.Equal(3, store.GetSubscriptions().Single(item => item.Id == id).Cursor);
    }

    /// <summary>
    /// 验证本地没有旧消息时不重新插入超过本地保留期限的更新，但仍提交同步游标。
    /// </summary>
    [Fact]
    public void ApplyBatch_OldUnknownRevisionIsSkippedAndCursorAdvances()
    {
        using var fixture = new StoreFixture();
        var store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        string id = store.AddSubscription(Link, Info("first"), "First", "encrypted");
        MessageEnvelope stale = Copy(
            Message("old", 1),
            createdAt: fixture.Clock.GetUtcNow().AddDays(-91),
            revision: 2,
            updatedAt: fixture.Clock.GetUtcNow()
        );

        store.ApplyBatch(id, Batch(1, stale));

        Assert.Empty(store.GetMessages(id));
        Assert.Equal(1, store.GetSubscriptions().Single(item => item.Id == id).Cursor);
    }

    /// <summary>
    /// 验证墓碑删除本地消息和图片引用，保留共享图片，并忽略旧修订号墓碑。
    /// </summary>
    [Fact]
    public void ApplyBatch_TombstoneRemovesMessageAndOnlyUnsharedImages()
    {
        using var fixture = new StoreFixture();
        var store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        string id = store.AddSubscription(Link, Info("first"), "First", "encrypted");
        MessageEnvelope first = Message("first", 1);
        MessageEnvelope second = Message("second", 2);
        store.ApplyBatch(id, Batch(2, first, second));
        string sha1 = store.Save(
            "https://images.example/shared.png",
            "shared"u8.ToArray(),
            TimeSpan.FromHours(1)
        );
        var firstOwner = new ImageOwner("station", first.Id);
        var secondOwner = new ImageOwner("station", second.Id);
        store.AddReference(firstOwner, sha1);
        store.AddReference(secondOwner, sha1);
        MessageEnvelope latestFirst = Copy(first, sequence: 3, revision: 2, content: "edited");
        store.ApplyBatch(id, Batch(3, latestFirst));

        store.ApplyBatch(id, Batch(4, Copy(first, sequence: 4, deleted: true, content: "")));
        Assert.Equal(
            "edited",
            store.GetMessages(id).Single(item => item.Message.Id == first.Id).Message.Content
        );
        Assert.NotNull(store.Find("https://images.example/shared.png"));

        MessageEnvelope deletion = Copy(
            second,
            sequence: 5,
            revision: 2,
            deleted: true,
            content: "",
            tags: []
        );
        store.ApplyBatch(id, Batch(5, deletion));
        Assert.Equal(first.Id, Assert.Single(store.GetMessages(id)).Message.Id);
        Assert.Null(store.Find("https://images.example/shared.png"));
        store.ApplyBatch(
            id,
            Batch(6, Copy(first, sequence: 6, revision: 3, deleted: true, content: ""))
        );

        Assert.Empty(store.GetMessages(id));
        Assert.Null(store.Find("https://images.example/shared.png"));
        Assert.Equal(6, store.GetSubscriptions().Single(item => item.Id == id).Cursor);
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
    /// 验证图片按内容 SHA1 去重：不同地址的相同内容共用一份数据，到期后不再命中，缓存时长最多 7 天。
    /// </summary>
    [Fact]
    public void ImageCache_DeduplicatesByContentAndExpires()
    {
        using var fixture = new StoreFixture();
        var store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        byte[] data = "abc"u8.ToArray();

        string first = store.Save("https://a.example/1.png", data, TimeSpan.FromHours(1));
        string second = store.Save("https://b.example/2.png", data, TimeSpan.FromDays(30));

        Assert.Equal("a9993e364706816aba3e25717850c26c9cd0d89d", first);
        Assert.Equal(first, second);
        Assert.Equal(first, store.Find("https://a.example/1.png")!.Sha1);
        Assert.Equal(data, store.Find("https://a.example/1.png")!.Data);
        Assert.Null(store.Find("https://c.example/missing.png"));

        fixture.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Null(store.Find("https://a.example/1.png"));
        Assert.Equal(data, store.Find("https://b.example/2.png")!.Data);

        fixture.Clock.Advance(TimeSpan.FromDays(7) - TimeSpan.FromHours(1));
        Assert.Null(store.Find("https://b.example/2.png"));
        Assert.Equal(1, store.DeleteExpiredImages());
    }

    /// <summary>
    /// 验证清空图片缓存会删除全部图片、地址映射与消息引用，但保留消息站 logo。
    /// </summary>
    [Fact]
    public void ImageCache_ClearRemovesImagesButKeepsLogos()
    {
        using var fixture = new StoreFixture();
        var store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        string id = store.AddSubscription(Link, Info("first"), "First", "encrypted");
        store.ApplyBatch(id, Batch(1, Message("with-image", 1)));
        CachedMessage message = Assert.Single(store.GetMessages(id));
        string sha1 = store.Save(
            "https://a.example/1.png",
            "abc"u8.ToArray(),
            TimeSpan.FromDays(1)
        );
        store.Save("https://b.example/2.png", "def"u8.ToArray(), TimeSpan.FromDays(1));
        store.AddReference(new ImageOwner(message.StationId, message.Message.Id), sha1);
        store.SaveStationLogo("station-a", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1]);

        Assert.Equal(2, store.Clear());
        Assert.Null(store.Find("https://a.example/1.png"));
        Assert.Null(store.Find("https://b.example/2.png"));
        Assert.Equal(0, store.Clear());
        Assert.NotNull(store.GetStationLogo("station-a"));
        Assert.Equal("with-image", Assert.Single(store.GetMessages(id)).Message.Id);
    }

    /// <summary>
    /// 验证消息站 logo 按站点缓存，重新保存时替换旧内容，并拒绝非图片数据。
    /// </summary>
    [Fact]
    public void StationLogo_IsCachedPerStationAndReplaced()
    {
        using var fixture = new StoreFixture();
        var store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        byte[] first = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1];
        byte[] second = [0xFF, 0xD8, 0xFF, 0xE0, 4, 5];

        store.SaveStationLogo("station-a", first);
        string sha1 = store.SaveStationLogo("station-a", second);
        store.SaveStationLogo("station-b", first);

        Assert.Equal("d44fbbcace19cc47f751ce78fd6699a6164a856f", sha1);
        Assert.Equal(sha1, store.GetStationLogo("station-a")!.Sha1);
        Assert.Equal(second, store.GetStationLogo("station-a")!.Data);
        Assert.Equal(first, store.GetStationLogo("station-b")!.Data);
        Assert.Null(store.GetStationLogo("station-c"));
        Assert.Throws<MessageValidationException>(() =>
            store.SaveStationLogo("station-a", "not an image"u8.ToArray())
        );
        Assert.Equal(second, store.GetStationLogo("station-a")!.Data);
    }

    /// <summary>
    /// 验证删除消息时清理只被这些消息引用的图片，仍被保留消息引用的图片不删除。
    /// </summary>
    [Fact]
    public void DeleteExpired_RemovesImagesNoLongerReferenced()
    {
        using var fixture = new StoreFixture();
        var store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        string id = store.AddSubscription(Link, Info("first"), "First", "encrypted");
        store.ApplyBatch(id, Batch(1, Message("old", 1)));
        fixture.Clock.Advance(TimeSpan.FromDays(2));
        store.ApplyBatch(id, Batch(2, Message("new", 2)));
        string onlyOld = store.Save("https://a.example/old.png", [1, 2, 3], TimeSpan.FromDays(1));
        string shared = store.Save("https://a.example/shared.png", [4, 5, 6], TimeSpan.FromDays(1));
        string unused = store.Save("https://a.example/unused.png", [7, 8, 9], TimeSpan.FromDays(1));
        store.AddReference(new ImageOwner("station", "old"), onlyOld);
        store.AddReference(new ImageOwner("station", "old"), shared);
        store.AddReference(new ImageOwner("station", "new"), shared);
        store.AddReference(new ImageOwner("station", "missing"), unused);

        Assert.Equal(1, store.DeleteExpired(1));

        Assert.Null(store.Find("https://a.example/old.png"));
        Assert.Equal(shared, store.Find("https://a.example/shared.png")!.Sha1);
        Assert.Equal(unused, store.Find("https://a.example/unused.png")!.Sha1);
    }

    /// <summary>
    /// 验证删除订阅只清理仅属于它的消息和图片，同站其他订阅的消息与站点 logo 保留，最后一个订阅删除后清理 logo。
    /// </summary>
    [Fact]
    public void DeleteSubscription_KeepsSharedDataUntilLastSubscription()
    {
        using var fixture = new StoreFixture();
        var store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        string first = store.AddSubscription(Link, Info("first"), "First", "encrypted");
        string second = store.AddSubscription(Link, Info("second"), "Second", "encrypted");
        store.ApplyBatch(first, Batch(2, Message("shared", 1), Message("only", 2)));
        store.ApplyBatch(second, Batch(1, Message("shared", 1)));
        string onlyImage = store.Save("https://a.example/only.png", [1], TimeSpan.FromDays(1));
        string sharedImage = store.Save("https://a.example/shared.png", [2], TimeSpan.FromDays(1));
        store.AddReference(new ImageOwner("station", "only"), onlyImage);
        store.AddReference(new ImageOwner("station", "only"), sharedImage);
        store.AddReference(new ImageOwner("station", "shared"), sharedImage);
        store.SaveStationLogo("station", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1]);

        Assert.True(store.DeleteSubscription(first));

        Assert.Equal(second, Assert.Single(store.GetSubscriptions()).Id);
        Assert.Equal("shared", Assert.Single(store.GetMessages()).Message.Id);
        Assert.Null(store.Find("https://a.example/only.png"));
        Assert.Equal(sharedImage, store.Find("https://a.example/shared.png")!.Sha1);
        Assert.NotNull(store.GetStationLogo("station"));
        Assert.False(store.DeleteSubscription(first));

        Assert.True(store.DeleteSubscription(second));

        Assert.Empty(store.GetSubscriptions());
        Assert.Empty(store.GetMessages());
        Assert.Null(store.Find("https://a.example/shared.png"));
        Assert.Null(store.GetStationLogo("station"));
    }

    /// <summary>
    /// 验证缓存时长的响应头解析：max-age 扣除 Age，其次 Expires 与 Date 之差，缺省 1 天，上限 7 天，禁止缓存时为空。
    /// </summary>
    [Theory]
    [InlineData("max-age=3600", null, null, 3600.0)]
    [InlineData("public, max-age=3600", 600, null, 3000.0)]
    [InlineData("max-age=31536000", null, null, 604800.0)]
    [InlineData(null, null, 7200, 7200.0)]
    [InlineData(null, null, null, 86400.0)]
    [InlineData("no-store", null, null, null)]
    [InlineData("no-cache", null, null, null)]
    [InlineData("max-age=60", 120, null, null)]
    [InlineData(null, null, -60, null)]
    public void ImageCachePolicy_ComputesLifetimeFromHeaders(
        string? cacheControl,
        int? ageSeconds,
        int? expiresAfterSeconds,
        double? expectedSeconds
    )
    {
        var date = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var response = new HttpResponseMessage { Content = new ByteArrayContent([]) };
        response.Headers.Date = date;
        if (cacheControl is not null)
            response.Headers.CacheControl = CacheControlHeaderValue.Parse(cacheControl);
        if (ageSeconds is int age)
            response.Headers.Age = TimeSpan.FromSeconds(age);
        if (expiresAfterSeconds is int expires)
            response.Content.Headers.Expires = date.AddSeconds(expires);

        TimeSpan? lifetime = ImageCachePolicy.GetLifetime(
            response.Headers,
            response.Content.Headers,
            date.AddDays(100)
        );

        Assert.Equal(expectedSeconds, lifetime?.TotalSeconds);
    }

    /// <summary>
    /// 验证未保存时返回默认偏好，保存后重新打开仍能读回全部字段，非法取值被拒绝且不覆盖已有配置。
    /// </summary>
    [Fact]
    public void Settings_RoundTripAndRejectInvalidValues()
    {
        using var fixture = new StoreFixture();
        var store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        Assert.Equal(new ClientSettings(), store.GetSettings());
        var settings = new ClientSettings
        {
            Language = "en",
            Theme = "dark",
            FontFamily = "Segoe UI",
            FontSize = 15,
            CloseAction = "exit",
            LaunchAtStartup = true,
            ShowWindowOnStartup = true,
            RetentionDays = 30,
        };
        store.SaveSettings(settings);

        Assert.Equal(settings, new ClientStore(fixture.DatabasePath, fixture.Clock).GetSettings());
        Assert.Throws<ArgumentException>(() =>
            store.SaveSettings(settings with { Language = "fr" })
        );
        Assert.Throws<ArgumentException>(() => store.SaveSettings(settings with { FontSize = 40 }));
        Assert.Throws<ArgumentException>(() =>
            store.SaveSettings(settings with { RetentionDays = 0 })
        );
        Assert.Equal(settings, store.GetSettings());
    }

    /// <summary>
    /// 验证同一订阅的频道可独立开启通知、保存标签，并拒绝频道范围外的设置。
    /// </summary>
    [Fact]
    public void ChannelNotification_PersistsIndependentlyAndRejectsOutOfScopeSettings()
    {
        using var fixture = new StoreFixture();
        var store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        SubscriptionInfo info = Info("first") with
        {
            Channels =
            [
                new() { Id = "general", Tags = ["build"] },
                new() { Id = "alerts", Tags = ["build", "deploy"] },
                new() { Id = "silent", Tags = ["build"] },
            ],
            Tags = [new() { Id = "build" }, new() { Id = "deploy" }],
            IncludesUncategorized = true,
        };
        string quiet = store.AddSubscription(
            Link,
            info with
            {
                Id = "quiet",
                IncludesUncategorized = false,
            },
            "Quiet",
            "encrypted"
        );
        string id = store.AddSubscription(Link, info, "First", "encrypted");

        Assert.Empty(store.GetChannelNotifications(id));
        store.UpdateChannelNotification(id, "general", true, ["build", "build"]);
        store.UpdateChannelNotification(
            id,
            "alerts",
            true,
            ["deploy", MessageLimits.UncategorizedTagId]
        );

        Assert.Throws<ArgumentException>(() =>
            store.UpdateChannelNotification(id, "general", false, ["deploy"])
        );
        Assert.Throws<ArgumentException>(() =>
            store.UpdateChannelNotification(id, "missing", true, ["build"])
        );
        Assert.Throws<ArgumentException>(() =>
            store.UpdateChannelNotification(
                quiet,
                "general",
                true,
                [MessageLimits.UncategorizedTagId]
            )
        );
        store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        Assert.Empty(store.GetChannelNotifications(quiet));
        var rules = store.GetChannelNotifications(id);
        Assert.Equal(["alerts", "general"], rules.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["build"], rules["general"].Tags);
        Assert.True(NotificationRules.Matches(Message("a", 1, "general", "build"), rules));
        Assert.False(NotificationRules.Matches(Message("b", 2, "alerts", "build"), rules));
        Assert.True(NotificationRules.Matches(Message("c", 3, "alerts", "deploy"), rules));
        Assert.True(NotificationRules.Matches(Message("d", 4, "alerts"), rules));
        Assert.False(NotificationRules.Matches(Message("e", 5, "silent", "build"), rules));

        store.UpdateChannelNotification(id, "general", false, ["build"]);
        rules = store.GetChannelNotifications(id);
        Assert.False(NotificationRules.Matches(Message("f", 6, "general", "build"), rules));
        Assert.Equal(["build"], rules["general"].Tags);
        Assert.True(NotificationRules.Matches(Message("g", 7, "alerts", "deploy"), rules));
        Assert.False(
            NotificationRules.Matches(Copy(Message("g", 8, "alerts", "deploy"), revision: 2), rules)
        );
        Assert.False(
            NotificationRules.Matches(
                Copy(Message("h", 9, "alerts", "deploy"), deleted: true),
                rules
            )
        );

        Assert.True(store.DeleteSubscription(id));
        Assert.Empty(store.GetChannelNotifications(id));
    }

    /// <summary>
    /// 验证旧订阅的通知设置只复制到升级时已有的频道，不覆盖后续修改或新频道。
    /// </summary>
    /// <param name="legacyNotifications">旧版本是否支持订阅级通知。</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Open_MigratesLegacyRulesOnlyToExistingChannels(bool legacyNotifications)
    {
        using var fixture = new StoreFixture();
        using (
            var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = fixture.DatabasePath,
                    Pooling = false,
                }.ToString()
            )
        )
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE client_subscriptions (
                    id TEXT PRIMARY KEY, station_id TEXT NOT NULL, credential_id TEXT NOT NULL,
                    name TEXT NOT NULL, base_address TEXT NOT NULL, protected_token TEXT NOT NULL,
                    info_json TEXT NOT NULL, cursor INTEGER NOT NULL DEFAULT 0,
                    initialized INTEGER NOT NULL DEFAULT 0, revoked INTEGER NOT NULL DEFAULT 0,
                    UNIQUE (station_id, credential_id)
                );
                INSERT INTO client_subscriptions (id, station_id, credential_id, name, base_address, protected_token, info_json)
                VALUES ('legacy', 'station', 'first', 'Legacy', 'https://station.example/', 'encrypted',
                    '{"stationId":"station","id":"first","name":"Station","logoSha1":"","channels":[{"id":"general","name":"General","tags":[]},{"id":"alerts","name":"Alerts","tags":[]}],"tags":[],"includesUncategorized":true}');
                """;
            command.ExecuteNonQuery();
            if (legacyNotifications)
            {
                command.CommandText = """
                    ALTER TABLE client_subscriptions ADD COLUMN notify_enabled INTEGER NOT NULL DEFAULT 0;
                    ALTER TABLE client_subscriptions ADD COLUMN notify_tags TEXT NOT NULL DEFAULT '[]';
                    UPDATE client_subscriptions SET notify_enabled = 1, notify_tags = json_array($tag);
                    """;
                command.Parameters.AddWithValue("$tag", MessageLimits.UncategorizedTagId);
                command.ExecuteNonQuery();
            }
        }

        var store = new ClientStore(fixture.DatabasePath, fixture.Clock);
        LocalSubscription legacy = Assert.Single(store.GetSubscriptions());
        Assert.Equal("legacy", legacy.Id);
        var rules = store.GetChannelNotifications(legacy.Id);
        if (legacyNotifications)
            Assert.Equal(["alerts", "general"], rules.Keys.Order(StringComparer.Ordinal));
        else
            Assert.Empty(rules);
        Assert.Equal(
            legacyNotifications,
            NotificationRules.Matches(Message("a", 1, "general"), rules)
        );
        Assert.Equal(
            legacyNotifications,
            NotificationRules.Matches(Message("b", 2, "alerts"), rules)
        );
        Assert.False(NotificationRules.Matches(Message("c", 3, "general", "build"), rules));

        store.UpdateChannelNotification(legacy.Id, "general", false, []);
        SubscriptionInfo original = legacy.Info;
        store.UpdateInfo(
            legacy.Id,
            original with
            {
                Channels = [.. original.Channels, new() { Id = "new" }],
            }
        );
        rules = new ClientStore(fixture.DatabasePath, fixture.Clock).GetChannelNotifications(
            legacy.Id
        );
        Assert.False(rules["general"].Enabled);
        Assert.Empty(rules["general"].Tags);
        Assert.Equal(
            legacyNotifications,
            NotificationRules.Matches(Message("d", 4, "alerts"), rules)
        );
        Assert.False(rules.ContainsKey("new"));
    }

    /// <summary>
    /// 验证无标签消息只命中未分类，有标签消息命中任一通知标签。
    /// </summary>
    [Fact]
    public void NotificationRules_MatchTagsAndUncategorized()
    {
        var channels = new Dictionary<string, ChannelNotificationSettings>
        {
            ["general"] = new(true, new HashSet<string> { "build" }),
            ["alerts"] = new(true, new HashSet<string> { MessageLimits.UncategorizedTagId }),
        };

        Assert.True(
            NotificationRules.Matches(Message("a", 1, "general", "deploy", "build"), channels)
        );
        Assert.False(NotificationRules.Matches(Message("b", 2, "general", "deploy"), channels));
        Assert.False(NotificationRules.Matches(Message("c", 3), channels));
        Assert.True(NotificationRules.Matches(Message("d", 4, "alerts"), channels));
        Assert.False(NotificationRules.Matches(Message("e", 5, "alerts", "build"), channels));
    }

    /// <summary>
    /// 验证通知摘要：Markdown 去标记并合并空白，卡片取首个标题或文本，超长截断，无文本时使用占位。
    /// </summary>
    [Fact]
    public void NotificationRules_SummarizeContent()
    {
        Assert.Equal(
            "构建 成功 完成",
            NotificationRules.Summarize(new() { Content = "# 构建\n\n**成功**   `完成`" }, "占位")
        );
        Assert.Equal(
            "部署完成",
            NotificationRules.Summarize(
                new()
                {
                    ContentType = MessageContentTypes.Card,
                    Content =
                        """[{"type":"card","modules":[{"type":"divider"},{"type":"header","text":{"type":"plain-text","content":"部署完成"}}]}]""",
                },
                "占位"
            )
        );
        Assert.Equal(
            "main 通过",
            NotificationRules.Summarize(
                new()
                {
                    ContentType = MessageContentTypes.Card,
                    Content =
                        """[{"type":"card","modules":[{"type":"section","text":{"type":"kmarkdown","content":"**main** 通过"}}]}]""",
                },
                "占位"
            )
        );
        Assert.Equal(
            "占位",
            NotificationRules.Summarize(
                new() { ContentType = MessageContentTypes.Card, Content = "not json" },
                "占位"
            )
        );
        Assert.Equal("占位", NotificationRules.Summarize(new() { Content = "# **" }, "占位"));
        Assert.Equal("abcd…", NotificationRules.Summarize(new() { Content = "abcdefgh" }, "", 5));
        Assert.Equal("abcde", NotificationRules.Summarize(new() { Content = "abcde" }, "", 5));
    }

    /// <summary>
    /// 验证同站同消息只登记一次，不同站相同标识独立，超出容量后最早的记录被淘汰。
    /// </summary>
    [Fact]
    public void NotificationTracker_DeduplicatesAndEvictsOldest()
    {
        var tracker = new NotificationTracker(capacity: 2);

        Assert.True(tracker.TryMark("station", "a"));
        Assert.False(tracker.TryMark("station", "a"));
        Assert.True(tracker.TryMark("other", "a"));
        Assert.True(tracker.TryMark("station", "b"));
        Assert.True(tracker.TryMark("station", "a"));
        Assert.False(tracker.TryMark("station", "b"));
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
    /// 复制协议消息并覆盖指定字段，构造后续修订和墓碑批次。
    /// </summary>
    /// <param name="message">源消息。</param>
    /// <param name="sequence">可选的新序列号。</param>
    /// <param name="content">可选的新正文。</param>
    /// <param name="revision">可选的新修订号。</param>
    /// <param name="updatedAt">可选的编辑时间。</param>
    /// <param name="deleted">可选的删除标记。</param>
    /// <param name="createdAt">可选的创建时间。</param>
    /// <param name="tags">可选的新标签。</param>
    /// <returns>复制后的协议消息。</returns>
    private static MessageEnvelope Copy(
        MessageEnvelope message,
        long? sequence = null,
        string? content = null,
        long? revision = null,
        DateTimeOffset? updatedAt = null,
        bool? deleted = null,
        DateTimeOffset? createdAt = null,
        IReadOnlyList<string>? tags = null
    ) =>
        new()
        {
            Id = message.Id,
            Sequence = sequence ?? message.Sequence,
            ChannelId = message.ChannelId,
            ContentType = message.ContentType,
            Content = content ?? message.Content,
            Tags = tags ?? message.Tags,
            CreatedAt = createdAt ?? message.CreatedAt,
            Revision = revision ?? message.Revision,
            UpdatedAt = updatedAt ?? message.UpdatedAt,
            Deleted = deleted ?? message.Deleted,
        };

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
