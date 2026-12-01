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

string apiToken = builder.Configuration["MessageBox:ApiToken"]
    ?? Environment.GetEnvironmentVariable("MESSAGEBOX_API_TOKEN")
    ?? throw new InvalidOperationException(
        "启动消息站前必须配置 MessageBox:ApiToken 或 MESSAGEBOX_API_TOKEN。"
    );
if (string.IsNullOrWhiteSpace(apiToken))
{
    throw new InvalidOperationException("消息站 API 令牌不能为空。");
}

string databasePath = builder.Configuration["MessageBox:DatabasePath"]
    ?? Environment.GetEnvironmentVariable("MESSAGEBOX_DB_PATH")
    ?? Path.Combine(AppContext.BaseDirectory, "messagebox.db");
string stationName = builder.Configuration["MessageBox:StationName"] ?? "Message Station";
Dictionary<string, HashSet<string>> channelTags = ReadChannelTags(builder.Configuration);
var store = new MessageStore(databasePath);

var app = builder.Build();
app.UseWebSockets();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/v1/station", (HttpContext context) =>
{
    if (!ApiTokenAuthenticator.IsAuthorized(context, apiToken))
    {
        return Results.Unauthorized();
    }

    return Results.Json(
        new
        {
            name = stationName,
            channels = channelTags.Select(pair => new
            {
                id = pair.Key,
                tags = pair.Value.Order(StringComparer.Ordinal),
            }),
        }
    );
});
app.MapPost("/v1/messages", (HttpContext context, PublishMessageRequest request) =>
{
    if (!ApiTokenAuthenticator.IsAuthorized(context, apiToken))
    {
        return Results.Unauthorized();
    }

    try
    {
        PublishMessageRequest validated = MessageValidator.Validate(request);
        if (!channelTags.TryGetValue(validated.ChannelId, out HashSet<string>? allowedTagIds))
        {
            return Results.NotFound(new { error = "channel_not_found" });
        }

        MessageValidator.ValidateAuthorization(
            validated,
            new CredentialScope { AllChannels = true, AllTags = true },
            new ChannelPublishPolicy { AllowedTagIds = allowedTagIds }
        );
        string? idempotencyKey = context.Request.Headers["Idempotency-Key"].FirstOrDefault();
        return Results.Ok(store.Publish(validated, "environment-api-token", idempotencyKey));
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
app.MapGet("/v1/messages", (HttpContext context, long? after, int? limit) =>
{
    if (!ApiTokenAuthenticator.IsAuthorized(context, apiToken))
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(store.GetBatch(after ?? 0, limit ?? MessageLimits.MaximumBatchSize));
    }
    catch (MessageValidationException exception)
    {
        return Results.BadRequest(new { error = exception.Code, message = exception.Message });
    }
});
app.Map("/v1/stream", context => MessageStreamEndpoint.HandleAsync(context, store, apiToken));

app.Run();

/// <summary>
/// 从服务端配置源读取频道与标签的对应关系。
/// </summary>
/// <param name="configuration">ASP.NET Core 配置源。</param>
/// <returns>以频道标识为键、当前分配标签为值的映射。</returns>
static Dictionary<string, HashSet<string>> ReadChannelTags(IConfiguration configuration)
{
    var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
    foreach (
        IConfigurationSection channel in configuration
            .GetSection("MessageBox:ChannelTags")
            .GetChildren()
    )
    {
        var tags = channel
            .GetChildren()
            .Select(tag => tag.Value)
            .Where(value => value is not null)
            .Select(value => value!)
            .ToHashSet(StringComparer.Ordinal);
        result.Add(channel.Key, tags);
    }

    return result;
}

/// <summary>
/// 为 HTTP 和 WebSocket 消息协议提供源生成的 JSON 元数据。
/// </summary>
[JsonSerializable(typeof(PublishMessageRequest))]
[JsonSerializable(typeof(PublishMessageResult))]
[JsonSerializable(typeof(MessageSyncBatch))]
internal partial class ProtocolJsonContext : JsonSerializerContext { }
