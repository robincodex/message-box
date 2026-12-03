using System.Text.Json;
using System.Text.Json.Serialization;
using MessageBox.Core.Protocol;
using MessageBox.Core.Storage;
using MessageBox.Core.Validation;
using MessageBox.Server;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 1024 * 1024);
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, ProtocolJsonContext.Default);
});

string apiToken = Environment.GetEnvironmentVariable("MESSAGEBOX_API_TOKEN")
    ?? builder.Configuration["MessageBox:ApiToken"]
    ?? throw new InvalidOperationException(
        "启动消息站前必须配置 MessageBox:ApiToken 或 MESSAGEBOX_API_TOKEN。"
    );
string adminToken = Environment.GetEnvironmentVariable("MESSAGEBOX_ADMIN_TOKEN")
    ?? builder.Configuration["MessageBox:AdminToken"]
    ?? throw new InvalidOperationException(
        "启动管理网页前必须配置 MessageBox:AdminToken 或 MESSAGEBOX_ADMIN_TOKEN。"
    );
if (string.IsNullOrWhiteSpace(apiToken) || string.IsNullOrWhiteSpace(adminToken))
{
    throw new InvalidOperationException("消息站 API 令牌和管理员令牌不能为空。");
}

string databasePath = Environment.GetEnvironmentVariable("MESSAGEBOX_DB_PATH")
    ?? builder.Configuration["MessageBox:DatabasePath"]
    ?? Path.Combine(AppContext.BaseDirectory, "messagebox.db");
databasePath = Path.GetFullPath(databasePath, builder.Environment.ContentRootPath);
var messageStore = new MessageStore(databasePath);
var stationStore = new StationStore(databasePath);
stationStore.EnsureBootstrapPublisher(apiToken);
stationStore.EnsureInitialCatalog(ReadInitialCatalog(builder.Configuration));
StationLogo defaultLogo = ReadDefaultLogo();
builder.Services.AddSingleton(messageStore);
builder.Services.AddSingleton(stationStore);
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddHostedService<MessageRetentionService>();

var app = builder.Build();
app.UseWebSockets();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/", () => Results.Redirect("/admin"));
app.MapGet("/admin", () => Results.Content(AdminPage.Html, "text/html; charset=utf-8"));
app.MapGet("/subscribe", () => Results.Content(
        """
        <!doctype html><html lang="zh-CN" style="color-scheme:dark;background:radial-gradient(ellipse 900px 420px at 50% -120px,rgba(59,130,246,.12),transparent 70%) no-repeat,#0f172a"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <meta name="referrer" content="no-referrer"><title>添加订阅</title>
        <body style="margin:0;color:#e2e8f0;font:16px/1.6 Inter,system-ui,'Segoe UI','Microsoft YaHei',sans-serif;padding:10vw">
        <main style="max-width:640px;margin:auto;padding:24px;border:1px solid rgba(255,255,255,.08);border-radius:12px;background:rgba(30,41,59,.5)">
        <h1 style="margin:0 0 16px;font-size:20px;font-weight:600">添加到消息盒子</h1><p>复制地址栏中的完整订阅链接，在桌面客户端选择「添加订阅」。</p>
        <p style="color:#94a3b8;font-size:14px">链接包含访问令牌，请勿公开分享。</p></main></body></html>
        """,
        "text/html; charset=utf-8"
    ));

var admin = app.MapGroup("/admin/api");
admin.AddEndpointFilter(
    async (context, next) =>
    {
        if (!ApiTokenAuthenticator.IsAdminAuthorized(context.HttpContext, adminToken))
        {
            return Results.Unauthorized();
        }

        return await next(context);
    }
);
admin.MapGet("/settings", () => Results.Ok(stationStore.GetSettings()));
admin.MapPut("/settings", (UpdateSettingsRequest request) => RunAdmin(() =>
    {
        stationStore.UpdateSettings(request.Name, request.RetentionDays);
        return stationStore.GetSettings();
    }));
admin.MapPut("/settings/logo", async (HttpRequest request, CancellationToken cancellation) =>
{
    using var buffer = new MemoryStream();
    byte[] chunk = new byte[16 * 1024];
    int read;
    while ((read = await request.Body.ReadAsync(chunk, cancellation)) != 0)
    {
        if (buffer.Length + read > StationLogo.MaximumBytes)
        {
            return Results.BadRequest(
                new { error = "invalid_logo_size", message = "logo 必须为 1 字节至 512 KiB。" }
            );
        }
        buffer.Write(chunk, 0, read);
    }
    return RunAdmin(() =>
    {
        stationStore.SetLogo(buffer.ToArray());
        return stationStore.GetSettings();
    });
});
admin.MapDelete("/settings/logo", () =>
{
    stationStore.ClearLogo();
    return Results.Ok(stationStore.GetSettings());
});
admin.MapGet("/channels", () =>
{
    IReadOnlyDictionary<string, IReadOnlyCollection<string>> channelTags =
        stationStore.GetChannelTags();
    return Results.Ok(
        stationStore
            .GetChannels()
            .Select(channel => new
            {
                channel.Id,
                channel.Name,
                channel.CreatedAt,
                channel.UpdatedAt,
                TagIds = channelTags[channel.Id],
            })
    );
});
admin.MapPut("/channels/{id}", (string id, SaveDirectoryEntryRequest request) => RunAdmin(() =>
    {
        stationStore.SaveChannel(id, request.Name);
        return stationStore.GetChannels().Single(channel => channel.Id == id);
    }));
admin.MapPut("/channels/{id}/tags", (string id, SetChannelTagsRequest request) => RunAdmin(() =>
    {
        stationStore.SetChannelTags(id, request.TagIds);
        return stationStore.GetChannelPolicy(id)!;
    }));
admin.MapDelete("/channels/{id}", (string id) =>
    stationStore.DeleteChannel(id) ? Results.NoContent() : Results.NotFound()
);
admin.MapGet("/tags", () => Results.Ok(stationStore.GetTags()));
admin.MapPut("/tags/{id}", (string id, SaveDirectoryEntryRequest request) => RunAdmin(() =>
    {
        stationStore.SaveTag(id, request.Name);
        return stationStore.GetTags().Single(tag => tag.Id == id);
    }));
admin.MapDelete("/tags/{id}", (string id) =>
    stationStore.DeleteTag(id) ? Results.NoContent() : Results.NotFound()
);
admin.MapGet("/credentials", () => Results.Ok(stationStore.GetCredentials()));
admin.MapGet("/messages", (long? before, int? limit, string? channel, string? tag, string? q) =>
{
    try
    {
        StoredMessagePage page = messageStore.GetAdminMessages(
            before,
            limit ?? 50,
            channel,
            tag,
            q
        );
        IReadOnlyDictionary<string, string> credentialNames = stationStore
            .GetCredentials()
            .ToDictionary(item => item.Id, item => item.Name, StringComparer.Ordinal);
        return Results.Ok(
            new
            {
                Messages = page.Messages.Select(item => new
                {
                    item.Message.Id,
                    item.Message.Sequence,
                    item.Message.ChannelId,
                    item.Message.ContentType,
                    item.Message.Content,
                    item.Message.Tags,
                    item.Message.CreatedAt,
                    item.Message.Revision,
                    item.Message.UpdatedAt,
                    item.Message.Deleted,
                    item.CredentialId,
                    CredentialName = credentialNames.GetValueOrDefault(
                        item.CredentialId,
                        "已删除的凭据"
                    ),
                }),
                page.NextBefore,
                page.HasMore,
            }
        );
    }
    catch (MessageValidationException exception)
    {
        return Results.BadRequest(new { error = exception.Code, message = exception.Message });
    }
});
admin.MapDelete("/messages/{id}", (string id) =>
    messageStore.DeleteMessage(id) ? Results.NoContent() : Results.NotFound()
);
admin.MapPost("/credentials", (SaveCredentialRequest request) =>
    RunAdmin(() =>
        stationStore.IssueCredential(request.Name, request.Kind, ToCredentialScope(request))
    )
);
admin.MapPut("/credentials/{id}", (string id, SaveCredentialRequest request) => RunAdmin(() =>
    {
        stationStore.UpdateCredential(id, request.Name, ToCredentialScope(request));
        return stationStore.GetCredentials().Single(credential => credential.Id == id);
    }));
admin.MapDelete("/credentials/{id}", (string id) =>
{
    bool exists = stationStore.RevokeCredential(id);
    return exists ? Results.NoContent() : Results.NotFound();
});

app.MapGet("/v1/station/logo", (HttpContext context) =>
{
    StationLogo logo = stationStore.GetLogo() ?? defaultLogo;
    // 地址固定不变，要求客户端每次按 ETag 重新验证。
    context.Response.Headers.CacheControl = "no-cache";
    return Results.Bytes(
        logo.Data,
        logo.ContentType,
        entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{logo.Sha1}\"")
    );
});
app.MapGet("/v1/subscription", (HttpContext context) =>
{
    AuthenticatedCredential? credential = Authenticate(context, stationStore);
    if (credential?.Kind != CredentialKinds.Subscription)
    {
        return Results.Unauthorized();
    }

    IReadOnlyList<ChannelDefinition> channels = stationStore
        .GetChannels()
        .Where(channel =>
            credential.Scope.AllChannels || credential.Scope.ChannelIds.Contains(channel.Id)
        )
        .ToArray();
    IReadOnlyList<TagDefinition> tags = stationStore
        .GetTags()
        .Where(tag => credential.Scope.AllTags || credential.Scope.TagIds.Contains(tag.Id))
        .ToArray();
    IReadOnlyDictionary<string, IReadOnlyCollection<string>> channelTags =
        stationStore.GetChannelTags();
    StationSettings settings = stationStore.GetSettings();

    return Results.Ok(
        new SubscriptionInfo
        {
            StationId = stationStore.GetStationId(),
            Id = credential.Id,
            Name = settings.Name,
            LogoSha1 = settings.LogoSha1 ?? defaultLogo.Sha1,
            Channels = channels
                .Select(channel => new SubscriptionChannel
                {
                    Id = channel.Id,
                    Name = channel.Name,
                    Tags = channelTags[channel.Id]
                        .Where(tagId =>
                            credential.Scope.AllTags || credential.Scope.TagIds.Contains(tagId)
                        )
                        .ToArray(),
                })
                .ToArray(),
            Tags = tags,
            IncludesUncategorized =
                credential.Scope.AllTags
                || credential.Scope.TagIds.Contains(MessageLimits.UncategorizedTagId),
        }
    );
});
app.MapPost("/v1/messages", (HttpContext context, PublishMessageRequest request) =>
{
    AuthenticatedCredential? credential = Authenticate(context, stationStore);
    if (credential?.Kind != CredentialKinds.Publisher)
    {
        return Results.Unauthorized();
    }

    try
    {
        PublishMessageRequest validated = MessageValidator.Validate(request);
        ChannelPublishPolicy? channelPolicy = stationStore.GetChannelPolicy(validated.ChannelId);
        if (channelPolicy is null)
        {
            return Results.NotFound(new { error = "channel_not_found" });
        }

        MessageValidator.ValidateAuthorization(validated, credential.Scope, channelPolicy);
        string? idempotencyKey = context.Request.Headers["Idempotency-Key"].FirstOrDefault();
        return Results.Ok(messageStore.Publish(validated, credential.Id, idempotencyKey));
    }
    catch (IdempotencyConflictException exception)
    {
        return Results.Conflict(
            new { error = "idempotency_conflict", message = exception.Message }
        );
    }
    catch (MessageValidationException exception)
    {
        return Results.BadRequest(new { error = exception.Code, message = exception.Message });
    }
});
app.MapPut("/v1/messages/{id}", (HttpContext context, string id, UpdateMessageRequest request) =>
{
    AuthenticatedCredential? credential = Authenticate(context, stationStore);
    if (credential?.Kind != CredentialKinds.Publisher)
        return Results.Unauthorized();

    MessageEnvelope? current = messageStore.GetMessageForUpdate(id, credential.Id);
    if (current is null)
        return Results.NotFound(new { error = "message_not_found" });
    try
    {
        UpdateMessageRequest validated = MessageValidator.Validate(request);
        var authorizationRequest = new PublishMessageRequest
        {
            ChannelId = current.ChannelId,
            ContentType = validated.ContentType,
            Content = validated.Content,
            Tags = validated.Tags,
        };
        ChannelPublishPolicy? channelPolicy = stationStore.GetChannelPolicy(current.ChannelId);
        if (channelPolicy is null)
            return Results.NotFound(new { error = "channel_not_found" });
        MessageValidator.ValidateAuthorization(
            authorizationRequest,
            credential.Scope,
            channelPolicy
        );
        MessageEnvelope? updated = messageStore.UpdateMessage(id, credential.Id, validated);
        return updated is null
            ? Results.NotFound(new { error = "message_not_found" })
            : Results.Ok(updated);
    }
    catch (MessageRevisionConflictException exception)
    {
        return Results.Conflict(
            new
            {
                error = "revision_conflict",
                message = exception.Message,
                currentRevision = exception.CurrentRevision,
            }
        );
    }
    catch (MessageValidationException exception)
    {
        return Results.BadRequest(new { error = exception.Code, message = exception.Message });
    }
});
app.MapDelete("/v1/messages/{id}", (HttpContext context, string id) =>
{
    AuthenticatedCredential? credential = Authenticate(context, stationStore);
    if (credential?.Kind != CredentialKinds.Publisher)
        return Results.Unauthorized();
    return messageStore.DeleteMessage(id, credential.Id)
        ? Results.NoContent()
        : Results.NotFound(new { error = "message_not_found" });
});
app.MapGet("/v1/messages", (HttpContext context, long? after, int? limit) =>
{
    AuthenticatedCredential? credential = Authenticate(context, stationStore);
    if (credential?.Kind != CredentialKinds.Subscription)
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(
            messageStore.GetBatch(
                after ?? 0,
                credential.Scope,
                limit ?? MessageLimits.MaximumBatchSize
            )
        );
    }
    catch (MessageValidationException exception)
    {
        return Results.BadRequest(new { error = exception.Code, message = exception.Message });
    }
});
app.MapGet("/v1/messages/initial", (HttpContext context, int? limit) =>
{
    AuthenticatedCredential? credential = Authenticate(context, stationStore);
    if (credential?.Kind != CredentialKinds.Subscription)
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(
            messageStore.GetLatestBatch(credential.Scope, limit ?? MessageLimits.MaximumBatchSize)
        );
    }
    catch (MessageValidationException exception)
    {
        return Results.BadRequest(new { error = exception.Code, message = exception.Message });
    }
});
app.Map("/v1/stream", context =>
    MessageStreamEndpoint.HandleAsync(context, messageStore, stationStore)
);

app.Run();

/// <summary>
/// 从 HTTP 请求解析有效的订阅或发送凭据。
/// </summary>
/// <param name="context">当前 HTTP 请求上下文。</param>
/// <param name="store">消息站凭据存储。</param>
/// <returns>有效凭据；令牌无效或已撤销时返回 null。</returns>
static AuthenticatedCredential? Authenticate(HttpContext context, StationStore store)
{
    string? token = ApiTokenAuthenticator.GetBearerToken(context);
    return token is null ? null : store.Authenticate(token);
}

/// <summary>
/// 将管理 API 请求转换为统一的频道和标签授权范围。
/// </summary>
/// <param name="request">管理端提交的凭据定义。</param>
/// <returns>用于凭据校验和持久化的授权范围。</returns>
static CredentialScope ToCredentialScope(SaveCredentialRequest request) =>
    new()
    {
        AllChannels = request.AllChannels,
        ChannelIds = request.ChannelIds.ToHashSet(StringComparer.Ordinal),
        AllTags = request.AllTags,
        TagIds = request.TagIds.ToHashSet(StringComparer.Ordinal),
    };

/// <summary>
/// 将管理操作的协议校验失败映射为明确的 HTTP 400 响应。
/// </summary>
/// <typeparam name="T">管理操作的结果类型。</typeparam>
/// <param name="operation">需要执行的管理操作。</param>
/// <returns>操作成功结果或带稳定错误码的 400 响应。</returns>
static IResult RunAdmin<T>(Func<T> operation)
{
    try
    {
        return Results.Ok(operation());
    }
    catch (MessageValidationException exception)
    {
        return Results.BadRequest(new { error = exception.Code, message = exception.Message });
    }
}

/// <summary>
/// 读取随服务端内嵌的默认 logo，管理员未上传时下发给客户端。
/// </summary>
/// <returns>经过校验的默认 logo。</returns>
static StationLogo ReadDefaultLogo()
{
    using Stream stream = typeof(AdminPage).Assembly.GetManifestResourceStream(
        "MessageBox.Server.logo.png"
    ) ?? throw new InvalidOperationException("缺少内嵌的默认 logo。");
    using var buffer = new MemoryStream();
    stream.CopyTo(buffer);
    return StationLogo.Create(buffer.ToArray());
}

/// <summary>
/// 读取配置文件中的初始频道和标签分配。
/// </summary>
/// <param name="configuration">ASP.NET Core 配置源。</param>
/// <returns>仅用于首次初始化的频道及其标签。</returns>
static IReadOnlyDictionary<string, IReadOnlyCollection<string>> ReadInitialCatalog(
    IConfiguration configuration
)
{
    var result = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
    foreach (
        IConfigurationSection channel in configuration
            .GetSection("MessageBox:ChannelTags")
            .GetChildren()
    )
    {
        result[channel.Key] = channel
            .GetChildren()
            .Select(tag => tag.Value)
            .Where(value => value is not null)
            .Select(value => value!)
            .ToArray();
    }

    return result;
}

/// <summary>
/// 为消息协议和管理端请求生成可用于 HTTP JSON 序列化的元数据。
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PublishMessageRequest))]
[JsonSerializable(typeof(UpdateMessageRequest))]
[JsonSerializable(typeof(PublishMessageResult))]
[JsonSerializable(typeof(MessageSyncBatch))]
[JsonSerializable(typeof(StationSettings))]
[JsonSerializable(typeof(ChannelDefinition))]
[JsonSerializable(typeof(TagDefinition))]
[JsonSerializable(typeof(CredentialDefinition))]
[JsonSerializable(typeof(IssuedCredential))]
[JsonSerializable(typeof(SubscriptionInfo))]
[JsonSerializable(typeof(UpdateSettingsRequest))]
[JsonSerializable(typeof(SaveDirectoryEntryRequest))]
[JsonSerializable(typeof(SetChannelTagsRequest))]
[JsonSerializable(typeof(SaveCredentialRequest))]
internal partial class ProtocolJsonContext : JsonSerializerContext { }
