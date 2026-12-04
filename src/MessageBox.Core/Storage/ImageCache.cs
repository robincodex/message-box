using System.Net.Http.Headers;

namespace MessageBox.Core.Storage;

/// <summary>
/// 远程图片的持久缓存：以图片内容的 SHA1 去重存储，并记录哪些消息引用了图片。
/// </summary>
public interface IImageCache
{
    /// <summary>
    /// 查找地址对应且尚未过期的图片。
    /// </summary>
    /// <param name="url">图片的绝对地址。</param>
    /// <returns>缓存的图片；不存在或已过期时返回 null。</returns>
    CachedImage? Find(string url);

    /// <summary>
    /// 保存下载的图片，并把地址指向其内容 SHA1。
    /// </summary>
    /// <param name="url">图片的绝对地址。</param>
    /// <param name="data">图片原始字节。</param>
    /// <param name="lifetime">缓存时长。</param>
    /// <returns>图片内容的 SHA1。</returns>
    string Save(string url, byte[] data, TimeSpan lifetime);

    /// <summary>
    /// 记录消息引用了指定图片；消息或图片不存在时忽略。
    /// </summary>
    /// <param name="owner">引用图片的消息。</param>
    /// <param name="sha1">图片内容的 SHA1。</param>
    void AddReference(ImageOwner owner, string sha1);

    /// <summary>
    /// 清空全部缓存图片及其地址映射和消息引用。
    /// </summary>
    /// <returns>删除的图片数。</returns>
    int Clear();
}

/// <summary>
/// 引用图片的本地消息。
/// </summary>
/// <param name="StationId">消息站标识。</param>
/// <param name="MessageId">消息标识。</param>
public sealed record ImageOwner(string StationId, string MessageId);

/// <summary>
/// 缓存中的图片。
/// </summary>
/// <param name="Sha1">图片内容的 SHA1（小写十六进制）。</param>
/// <param name="Data">图片原始字节。</param>
public sealed record CachedImage(string Sha1, byte[] Data);

/// <summary>
/// 根据 HTTP 响应头计算图片缓存时长。
/// </summary>
public static class ImageCachePolicy
{
    /// <summary>
    /// 响应未声明缓存时长时使用的默认值。
    /// </summary>
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromDays(1);

    /// <summary>
    /// 缓存时长上限。
    /// </summary>
    public static readonly TimeSpan MaximumLifetime = TimeSpan.FromDays(7);

    /// <summary>
    /// 计算缓存时长：优先 Cache-Control 的 max-age（扣除 Age），其次 Expires 与 Date 之差；
    /// 都没有时为 1 天，最长 7 天；no-store、no-cache 或已过期时不缓存。
    /// </summary>
    /// <param name="headers">响应头。</param>
    /// <param name="contentHeaders">内容头，包含 Expires。</param>
    /// <param name="now">响应缺少 Date 时使用的当前时间。</param>
    /// <returns>缓存时长；不应缓存时返回 null。</returns>
    public static TimeSpan? GetLifetime(
        HttpResponseHeaders headers,
        HttpContentHeaders? contentHeaders,
        DateTimeOffset now
    )
    {
        CacheControlHeaderValue? control = headers.CacheControl;
        if (control is { NoStore: true } or { NoCache: true })
        {
            return null;
        }

        TimeSpan? lifetime;
        if (control?.MaxAge is TimeSpan maxAge)
        {
            lifetime = maxAge - (headers.Age ?? TimeSpan.Zero);
        }
        else if (contentHeaders?.Expires is DateTimeOffset expires)
        {
            lifetime = expires - (headers.Date ?? now);
        }
        else
        {
            return DefaultLifetime;
        }

        if (lifetime <= TimeSpan.Zero)
        {
            return null;
        }

        return lifetime > MaximumLifetime ? MaximumLifetime : lifetime;
    }
}
