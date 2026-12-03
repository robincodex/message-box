using MessageBox.Core.Protocol;
using MessageBox.Core.Storage;
using MessageBox.Core.Validation;
using Microsoft.Data.Sqlite;
using RobinCode.MessageBox.Client;

namespace MessageBox.Core.Tests;

/// <summary>
/// 验证消息站设置、目录和凭据生命周期的持久化行为。
/// </summary>
public sealed class StationStoreTests
{
    /// <summary>
    /// 验证消息站身份在重启和改名后保持不变。
    /// </summary>
    [Fact]
    public void GetStationId_PersistsAcrossReopenAndRename()
    {
        using var fixture = new StoreFixture();
        var station = new StationStore(fixture.DatabasePath);
        string identity = station.GetStationId();
        station.UpdateSettings("Renamed", 30);
        Assert.True(Guid.TryParseExact(identity, "N", out _));
        Assert.Equal(identity, new StationStore(fixture.DatabasePath).GetStationId());
    }

    /// <summary>
    /// 验证首次初始化默认保留期限，并在重新打开数据库后保留管理设置。
    /// </summary>
    [Fact]
    public void Settings_DefaultToThirtyDaysAndPersistUpdates()
    {
        using var fixture = new StoreFixture();
        var station = new StationStore(fixture.DatabasePath, fixture.Clock);

        Assert.Equal(30, station.GetSettings().RetentionDays);
        station.UpdateSettings("Build Station", 60);
        var reopened = new StationStore(fixture.DatabasePath, fixture.Clock);

        StationSettings persisted = reopened.GetSettings();
        Assert.Equal("Build Station", persisted.Name);
        Assert.Equal(60, persisted.RetentionDays);
    }

    /// <summary>
    /// 验证上传 logo 会替换旧 logo 并在设置中暴露摘要，清除后恢复默认图标。
    /// </summary>
    [Fact]
    public void Logo_UploadReplacesAndClearRestoresDefault()
    {
        using var fixture = new StoreFixture();
        var station = new StationStore(fixture.DatabasePath, fixture.Clock);
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 4, 5];

        Assert.Null(station.GetSettings().LogoSha1);
        station.SetLogo(png);
        station.SetLogo(jpeg);
        var reopened = new StationStore(fixture.DatabasePath, fixture.Clock);
        StationLogo logo = reopened.GetLogo()!;

        Assert.Equal(jpeg, logo.Data);
        Assert.Equal("image/jpeg", logo.ContentType);
        Assert.Equal("d44fbbcace19cc47f751ce78fd6699a6164a856f", logo.Sha1);
        Assert.Equal(logo.Sha1, reopened.GetSettings().LogoSha1);
        Assert.True(reopened.ClearLogo());
        Assert.Null(reopened.GetLogo());
        Assert.Null(reopened.GetSettings().LogoSha1);
        Assert.False(reopened.ClearLogo());
    }

    /// <summary>
    /// 验证非 PNG/JPEG、空内容和超过 512 KiB 的 logo 被拒绝，且不覆盖已有 logo。
    /// </summary>
    /// <param name="kind">待上传内容的种类。</param>
    /// <param name="code">预期错误码。</param>
    [Theory]
    [InlineData("gif", "invalid_logo_format")]
    [InlineData("empty", "invalid_logo_size")]
    [InlineData("oversized", "invalid_logo_size")]
    public void SetLogo_RejectsUnsupportedContent(string kind, string code)
    {
        using var fixture = new StoreFixture();
        var station = new StationStore(fixture.DatabasePath, fixture.Clock);
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1];
        station.SetLogo(png);
        byte[] data = kind switch
        {
            "gif" => "GIF89a"u8.ToArray(),
            "empty" => [],
            _ => [.. png, .. new byte[StationLogo.MaximumBytes]],
        };

        var exception = Assert.Throws<MessageValidationException>(() => station.SetLogo(data));

        Assert.Equal(code, exception.Code);
        Assert.Equal(png, station.GetLogo()!.Data);
    }

    /// <summary>
    /// 验证默认目录仅在首次创建频道时导入，不会覆盖之后的管理员改动。
    /// </summary>
    [Fact]
    public void Catalog_InitialImportDoesNotOverwriteExistingChannelConfiguration()
    {
        using var fixture = new StoreFixture();
        var station = new StationStore(fixture.DatabasePath, fixture.Clock);
        station.EnsureInitialCatalog(
            new Dictionary<string, IReadOnlyCollection<string>> { ["general"] = ["build"] }
        );
        station.SaveChannel("general", "Renamed");
        station.SaveTag("ops", "Operations");
        station.SetChannelTags("general", ["ops"]);
        station.EnsureInitialCatalog(
            new Dictionary<string, IReadOnlyCollection<string>> { ["general"] = ["build"] }
        );

        Assert.Equal("Renamed", Assert.Single(station.GetChannels()).Name);
        Assert.Equal(
            new HashSet<string>(["ops"], StringComparer.Ordinal),
            station.GetChannelPolicy("general")!.AllowedTagIds
        );
    }

    /// <summary>
    /// 验证频道和标签重命名保留稳定标识与创建时间。
    /// </summary>
    [Fact]
    public void Catalog_RenamingKeepsStableIdAndCreationTime()
    {
        using var fixture = new StoreFixture();
        var station = new StationStore(fixture.DatabasePath, fixture.Clock);
        station.SaveChannel("build", "Build");
        station.SaveTag("alerts", "Alerts");
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        station.SaveChannel("build", "Builds");
        station.SaveTag("alerts", "Alerting");

        ChannelDefinition channel = Assert.Single(station.GetChannels());
        TagDefinition tag = Assert.Single(station.GetTags());

        Assert.Equal("build", channel.Id);
        Assert.Equal("Builds", channel.Name);
        Assert.Equal(DateTimeOffset.UnixEpoch, channel.CreatedAt);
        Assert.Equal(fixture.Clock.GetUtcNow(), channel.UpdatedAt);
        Assert.Equal("alerts", tag.Id);
        Assert.Equal("Alerting", tag.Name);
        Assert.Equal(DateTimeOffset.UnixEpoch, tag.CreatedAt);
    }

    /// <summary>
    /// 验证目录拒绝格式错误标识和系统保留的未分类标签标识。
    /// </summary>
    [Theory]
    [InlineData("bad.id", "name")]
    [InlineData("uncategorized", "Uncategorized")]
    public void Catalog_RejectsInvalidOrReservedTagIds(string id, string name)
    {
        using var fixture = new StoreFixture();
        var station = new StationStore(fixture.DatabasePath, fixture.Clock);

        MessageValidationException exception = Assert.Throws<MessageValidationException>(() =>
            station.SaveTag(id, name)
        );

        Assert.True(exception.Code is "invalid_identifier" or "reserved_tag_id");
        Assert.Empty(station.GetTags());
    }

    /// <summary>
    /// 验证频道标签替换具备事务性，未知标签不会清空既有分配。
    /// </summary>
    [Fact]
    public void Catalog_InvalidTagAssignmentLeavesPreviousAssignmentsIntact()
    {
        using var fixture = new StoreFixture();
        var station = new StationStore(fixture.DatabasePath, fixture.Clock);
        station.SaveChannel("general", "General");
        station.SaveTag("build", "Build");
        station.SetChannelTags("general", ["build"]);

        Assert.Throws<MessageValidationException>(() =>
            station.SetChannelTags("general", ["missing"])
        );

        Assert.Equal(
            new HashSet<string>(["build"], StringComparer.Ordinal),
            station.GetChannelPolicy("general")!.AllowedTagIds
        );
    }

    /// <summary>
    /// 验证签发令牌只在返回结果中明文出现，数据库仅保存摘要且范围可重新读取。
    /// </summary>
    [Fact]
    public void IssueCredential_PersistsOnlyTokenHashAndExplicitScope()
    {
        using var fixture = new StoreFixture();
        var station = new StationStore(fixture.DatabasePath, fixture.Clock);
        station.SaveChannel("general", "General");
        station.SaveTag("build", "Build");
        IssuedCredential issued = station.IssueCredential(
            "Build bot",
            CredentialKinds.Publisher,
            new CredentialScope
            {
                ChannelIds = new HashSet<string>(["general"], StringComparer.Ordinal),
                TagIds = new HashSet<string>(
                    ["build", MessageLimits.UncategorizedTagId],
                    StringComparer.Ordinal
                ),
            }
        );

        AuthenticatedCredential authenticated = Assert.IsType<AuthenticatedCredential>(
            station.Authenticate(issued.Token)
        );
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = fixture.DatabasePath,
                Pooling = false,
            }.ToString()
        );
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT token_hash FROM credentials WHERE id = $id;";
        command.Parameters.AddWithValue("$id", issued.Credential.Id);
        string tokenHash = (string)command.ExecuteScalar()!;

        Assert.NotEqual(issued.Token, tokenHash);
        Assert.Equal(CredentialKinds.Publisher, authenticated.Kind);
        Assert.Equal(
            new HashSet<string>(["general"], StringComparer.Ordinal),
            authenticated.Scope.ChannelIds
        );
        Assert.Equal(
            new HashSet<string>(
                ["build", MessageLimits.UncategorizedTagId],
                StringComparer.Ordinal
            ),
            authenticated.Scope.TagIds
        );
        Assert.DoesNotContain(
            issued.Token,
            station.GetCredentials().Select(credential => credential.Name)
        );
    }

    /// <summary>
    /// 验证全部范围凭据保留动态授权标志，允许未来新增频道和标签。
    /// </summary>
    [Fact]
    public void IssueCredential_AllScopeRemainsDynamicAfterCatalogChanges()
    {
        using var fixture = new StoreFixture();
        var station = new StationStore(fixture.DatabasePath, fixture.Clock);
        IssuedCredential issued = station.IssueCredential(
            "Everything",
            CredentialKinds.Subscription,
            new CredentialScope { AllChannels = true, AllTags = true }
        );
        station.SaveChannel("future", "Future");
        station.SaveTag("new", "New");

        CredentialDefinition stored = Assert.Single(station.GetCredentials());

        Assert.True(stored.AllChannels);
        Assert.True(stored.AllTags);
        Assert.Empty(stored.ChannelIds);
        Assert.Empty(stored.TagIds);
        Assert.True(station.Authenticate(issued.Token)!.Scope.AllChannels);
    }

    /// <summary>
    /// 验证未知令牌及撤销后的令牌均不能认证，且重复撤销不覆盖首次撤销时间。
    /// </summary>
    [Fact]
    public void RevokeCredential_RejectsUnknownAndRevokedTokens()
    {
        using var fixture = new StoreFixture();
        var station = new StationStore(fixture.DatabasePath, fixture.Clock);
        IssuedCredential issued = station.IssueCredential(
            "Subscription",
            CredentialKinds.Subscription,
            new CredentialScope { AllChannels = true, AllTags = true }
        );

        Assert.Null(station.Authenticate("unknown-token"));
        Assert.True(station.RevokeCredential(issued.Credential.Id));
        DateTimeOffset revokedAt = Assert.Single(station.GetCredentials()).RevokedAt!.Value;
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));

        Assert.True(station.RevokeCredential(issued.Credential.Id));
        Assert.Null(station.Authenticate(issued.Token));
        Assert.Equal(revokedAt, Assert.Single(station.GetCredentials()).RevokedAt);
        Assert.False(station.RevokeCredential("unknown-id"));
    }

    /// <summary>
    /// 验证更新凭据范围后旧授权立即失效，而新授权在下一次认证时生效。
    /// </summary>
    [Fact]
    public void UpdateCredential_ReplacesScopeForSubsequentAuthentication()
    {
        using var fixture = new StoreFixture();
        var station = new StationStore(fixture.DatabasePath, fixture.Clock);
        station.SaveChannel("first", "First");
        station.SaveChannel("second", "Second");
        IssuedCredential issued = station.IssueCredential(
            "Subscription",
            CredentialKinds.Subscription,
            new CredentialScope
            {
                ChannelIds = new HashSet<string>(["first"], StringComparer.Ordinal),
            }
        );

        station.UpdateCredential(
            issued.Credential.Id,
            "Renamed",
            new CredentialScope
            {
                ChannelIds = new HashSet<string>(["second"], StringComparer.Ordinal),
            }
        );

        AuthenticatedCredential authenticated = station.Authenticate(issued.Token)!;
        Assert.Equal(
            new HashSet<string>(["second"], StringComparer.Ordinal),
            authenticated.Scope.ChannelIds
        );
        Assert.Equal("Renamed", Assert.Single(station.GetCredentials()).Name);
    }

    /// <summary>
    /// 验证已撤销凭据不能再更新授权范围。
    /// </summary>
    [Fact]
    public void UpdateCredential_RejectsRevokedCredential()
    {
        using var fixture = new StoreFixture();
        var station = new StationStore(fixture.DatabasePath, fixture.Clock);
        IssuedCredential issued = station.IssueCredential(
            "Subscription",
            CredentialKinds.Subscription,
            new CredentialScope { AllChannels = true, AllTags = true }
        );
        station.RevokeCredential(issued.Credential.Id);

        MessageValidationException exception = Assert.Throws<MessageValidationException>(() =>
            station.UpdateCredential(
                issued.Credential.Id,
                "Changed",
                new CredentialScope { AllChannels = true, AllTags = true }
            )
        );

        Assert.Equal("credential_not_active", exception.Code);
    }

    /// <summary>
    /// 验证删除频道只标记数据库记录，并同时撤除其标签分配和凭据显式授权；同标识重新保存即恢复。
    /// </summary>
    [Fact]
    public void DeleteChannel_SoftDeletesAndRemovesReferences()
    {
        using var fixture = new StoreFixture();
        var station = new StationStore(fixture.DatabasePath, fixture.Clock);
        station.SaveChannel("general", "General");
        station.SaveChannel("alerts", "Alerts");
        station.SaveTag("build", "Build");
        station.SetChannelTags("general", ["build"]);
        IssuedCredential issued = station.IssueCredential(
            "Subscription",
            CredentialKinds.Subscription,
            new CredentialScope
            {
                ChannelIds = new HashSet<string>(["alerts", "general"], StringComparer.Ordinal),
                AllTags = true,
            }
        );
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));

        Assert.True(station.DeleteChannel("general"));
        Assert.False(station.DeleteChannel("general"));

        Assert.Equal(["alerts"], station.GetChannels().Select(channel => channel.Id));
        Assert.Null(station.GetChannelPolicy("general"));
        Assert.Equal(["alerts"], station.GetChannelTags().Keys);
        Assert.Equal(
            new HashSet<string>(["alerts"], StringComparer.Ordinal),
            station.Authenticate(issued.Token)!.Scope.ChannelIds
        );
        Assert.Equal(
            fixture.Clock.GetUtcNow().ToUnixTimeMilliseconds(),
            QueryScalar(fixture, "SELECT deleted_at_unix_ms FROM channels WHERE id = 'general';")
        );
        Assert.Equal(
            "channel_not_found",
            Assert
                .Throws<MessageValidationException>(() =>
                    station.SetChannelTags("general", ["build"])
                )
                .Code
        );

        station.SaveChannel("general", "General again");
        Assert.Equal("General again", station.GetChannels().Single(c => c.Id == "general").Name);
        Assert.Empty(station.GetChannelPolicy("general")!.AllowedTagIds);
    }

    /// <summary>
    /// 验证删除标签只标记数据库记录，并从频道分配和凭据显式授权中移除。
    /// </summary>
    [Fact]
    public void DeleteTag_SoftDeletesAndRemovesReferences()
    {
        using var fixture = new StoreFixture();
        var station = new StationStore(fixture.DatabasePath, fixture.Clock);
        station.SaveChannel("general", "General");
        station.SaveTag("build", "Build");
        station.SaveTag("ops", "Ops");
        station.SetChannelTags("general", ["build", "ops"]);
        IssuedCredential issued = station.IssueCredential(
            "Publisher",
            CredentialKinds.Publisher,
            new CredentialScope
            {
                AllChannels = true,
                TagIds = new HashSet<string>(["build", "ops"], StringComparer.Ordinal),
            }
        );

        Assert.True(station.DeleteTag("build"));
        Assert.False(station.DeleteTag("missing"));

        Assert.Equal(["ops"], station.GetTags().Select(tag => tag.Id));
        Assert.Equal(
            new HashSet<string>(["ops"], StringComparer.Ordinal),
            station.GetChannelPolicy("general")!.AllowedTagIds
        );
        Assert.Equal(
            new HashSet<string>(["ops"], StringComparer.Ordinal),
            station.Authenticate(issued.Token)!.Scope.TagIds
        );
        Assert.Equal(1L, QueryScalar(fixture, "SELECT COUNT(*) FROM tags WHERE id = 'build';"));
        Assert.Equal(
            "tag_not_found",
            Assert
                .Throws<MessageValidationException>(() =>
                    station.SetChannelTags("general", ["build"])
                )
                .Code
        );
    }

    /// <summary>
    /// 验证旧版数据库在打开时补齐软删除列，并可直接删除既有频道。
    /// </summary>
    [Fact]
    public void Constructor_MigratesLegacyCatalogTables()
    {
        using var fixture = new StoreFixture();
        Execute(
            fixture,
            """
            CREATE TABLE channels (id TEXT PRIMARY KEY, name TEXT NOT NULL,
                created_at_unix_ms INTEGER NOT NULL, updated_at_unix_ms INTEGER NOT NULL);
            CREATE TABLE tags (id TEXT PRIMARY KEY, name TEXT NOT NULL,
                created_at_unix_ms INTEGER NOT NULL, updated_at_unix_ms INTEGER NOT NULL);
            INSERT INTO channels VALUES ('legacy', 'Legacy', 0, 0);
            """
        );

        var station = new StationStore(fixture.DatabasePath, fixture.Clock);

        Assert.Equal("legacy", Assert.Single(station.GetChannels()).Id);
        Assert.True(station.DeleteChannel("legacy"));
        Assert.Empty(station.GetChannels());
    }

    /// <summary>
    /// 在测试数据库上直接执行 SQL。
    /// </summary>
    /// <param name="fixture">测试数据库夹具。</param>
    /// <param name="sql">待执行的 SQL。</param>
    private static void Execute(StoreFixture fixture, string sql) => QueryScalar(fixture, sql);

    /// <summary>
    /// 绕过存储层直接读取测试数据库中的单个值。
    /// </summary>
    /// <param name="fixture">测试数据库夹具。</param>
    /// <param name="sql">返回单个值的查询。</param>
    /// <returns>查询结果的第一行第一列。</returns>
    private static object? QueryScalar(StoreFixture fixture, string sql)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = fixture.DatabasePath,
                Pooling = false,
            }.ToString()
        );
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
