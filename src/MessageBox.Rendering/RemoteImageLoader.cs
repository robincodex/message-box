using System.Collections.Concurrent;
using System.Net.Http.Headers;
using Aprillz.MewUI;
using Aprillz.MewUI.Markdown;
using MessageBox.Core.Cards;

namespace MessageBox.Rendering;

/// <summary>
/// 加载并缓存消息中的远程图片，限制协议、字节数和像素数；同时作为 Markdown 图片解析器。
/// </summary>
public sealed class RemoteImageLoader : IMarkdownImageResolver, IDisposable
{
    /// <summary>
    /// 单张图片允许下载的最大字节数。
    /// </summary>
    public const int MaximumBytes = 10 * 1024 * 1024;

    /// <summary>
    /// 单张图片允许解码的最大像素数。
    /// </summary>
    public const long MaximumPixels = 40_000_000;

    /// <summary>
    /// 缓存条目上限，超出后整体清空以限制内存。
    /// </summary>
    private const int MaximumCacheEntries = 256;

    /// <summary>
    /// 下载图片使用的 HTTP 客户端。
    /// </summary>
    private readonly HttpClient _http;

    /// <summary>
    /// 以绝对地址为键缓存加载任务，失败结果也会缓存以免重复请求。
    /// </summary>
    private readonly ConcurrentDictionary<string, Lazy<Task<ImageSource?>>> _cache = new(
        StringComparer.Ordinal
    );

    /// <summary>
    /// 创建图片加载器。
    /// </summary>
    public RemoteImageLoader()
    {
        _http = new HttpClient(
            new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 }
        )
        {
            Timeout = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = MaximumBytes,
        };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MessageBox", "1.0"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("image/*"));
    }

    /// <summary>
    /// 加载图片；地址不合法、下载失败或超出限制时返回 null。
    /// </summary>
    /// <param name="url">图片的 http 或 https 地址。</param>
    /// <param name="cancellationToken">取消当前等待，不会取消共享的下载任务。</param>
    /// <returns>可共享的图片源。</returns>
    public Task<ImageSource?> LoadAsync(string url, CancellationToken cancellationToken = default)
    {
        if (!CardParser.IsWebUrl(url))
        {
            return Task.FromResult<ImageSource?>(null);
        }

        string key = new Uri(url).AbsoluteUri;
        if (_cache.Count >= MaximumCacheEntries && !_cache.ContainsKey(key))
        {
            _cache.Clear();
        }

        var entry = _cache.GetOrAdd(
            key,
            static (address, loader) =>
                new Lazy<Task<ImageSource?>>(() => loader.DownloadAsync(address)),
            this
        );
        return entry.Value.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// 为 Markdown 正文解析图片，只接受 http/https 地址。
    /// </summary>
    /// <param name="request">Markdown 图片请求。</param>
    /// <param name="cancellationToken">取消等待。</param>
    /// <returns>图片租约；无法加载时返回 null。</returns>
    public async ValueTask<MarkdownImageLease?> ResolveAsync(
        MarkdownImageRequest request,
        CancellationToken cancellationToken
    )
    {
        string url = request.ResolvedUri?.AbsoluteUri ?? request.Url;
        var source = await LoadAsync(url, cancellationToken).ConfigureAwait(false);
        return source is null ? null : new MarkdownImageLease(source);
    }

    /// <summary>
    /// 释放 HTTP 客户端。
    /// </summary>
    public void Dispose() => _http.Dispose();

    /// <summary>
    /// 下载并解码图片，所有失败都转换为 null。
    /// </summary>
    /// <param name="url">绝对地址。</param>
    /// <returns>图片源或 null。</returns>
    private async Task<ImageSource?> DownloadAsync(string url)
    {
        try
        {
            using var response = await _http
                .GetAsync(url, HttpCompletionOption.ResponseHeadersRead)
                .ConfigureAwait(false);
            if (
                !response.IsSuccessStatusCode
                || !CardParser.IsWebUrl(response.RequestMessage?.RequestUri?.AbsoluteUri)
                || response.Content.Headers.ContentLength > MaximumBytes
            )
            {
                return null;
            }

            byte[] bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            var source = ImageSource.FromBytes(bytes);
            if (
                source.PixelWidth <= 0
                || source.PixelHeight <= 0
                || (long)source.PixelWidth * source.PixelHeight > MaximumPixels
            )
            {
                source.Dispose();
                return null;
            }

            return source;
        }
        // 远程内容不可信，解码器抛出的任何异常都视为加载失败。
        catch (Exception)
        {
            return null;
        }
    }
}
