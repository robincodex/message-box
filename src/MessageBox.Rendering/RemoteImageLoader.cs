using System.Collections.Concurrent;
using System.Net.Http.Headers;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using Aprillz.MewUI.Markdown;
using MessageBox.Core.Cards;

namespace MessageBox.Rendering;

/// <summary>
/// 加载并缓存消息中的远程图片，限制协议、字节数和像素数；同时作为 Markdown 图片解析器。
/// </summary>
public sealed class RemoteImageLoader : IDisposable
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
    private readonly ConcurrentDictionary<string, Lazy<Task<LoadedImage?>>> _cache = new(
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
    /// <returns>可共享的图片；APNG 动画会以 <see cref="ApngImageSource"/> 返回。</returns>
    public Task<LoadedImage?> LoadAsync(string url, CancellationToken cancellationToken = default)
    {
        if (!CardParser.IsWebUrl(url))
        {
            return Task.FromResult<LoadedImage?>(null);
        }

        string key = new Uri(url).AbsoluteUri;
        if (_cache.Count >= MaximumCacheEntries && !_cache.ContainsKey(key))
        {
            _cache.Clear();
        }

        var entry = _cache.GetOrAdd(
            key,
            static (address, loader) =>
                new Lazy<Task<LoadedImage?>>(() => loader.DownloadAsync(address)),
            this
        );
        return entry.Value.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// 为指定的 Markdown 视图创建图片解析器，只接受 http/https 地址；APNG 动画换帧时会重绘该视图。
    /// </summary>
    /// <param name="owner">使用解析器的 Markdown 视图。</param>
    /// <returns>图片解析器。</returns>
    public IMarkdownImageResolver CreateMarkdownResolver(Element owner) =>
        new MarkdownResolver(this, owner);

    /// <summary>
    /// 释放 HTTP 客户端。
    /// </summary>
    public void Dispose() => _http.Dispose();

    /// <summary>
    /// 下载并解码图片，所有失败都转换为 null。
    /// </summary>
    /// <param name="url">绝对地址。</param>
    /// <returns>图片或 null。</returns>
    private async Task<LoadedImage?> DownloadAsync(string url)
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
            if (ApngImageSource.TryCreate(bytes) is { } animation)
            {
                return new LoadedImage(animation, animation.PixelWidth, animation.PixelHeight);
            }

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

            return new LoadedImage(source, source.PixelWidth, source.PixelHeight);
        }
        // 远程内容不可信，解码器抛出的任何异常都视为加载失败。
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 单个 Markdown 视图使用的图片解析器；APNG 动画换帧时重绘该视图，租约释放时取消订阅。
    /// </summary>
    /// <param name="loader">共享的图片加载器。</param>
    /// <param name="owner">Markdown 视图。</param>
    private sealed class MarkdownResolver(RemoteImageLoader loader, Element owner)
        : IMarkdownImageResolver
    {
        /// <inheritdoc/>
        public async ValueTask<MarkdownImageLease?> ResolveAsync(
            MarkdownImageRequest request,
            CancellationToken cancellationToken
        )
        {
            string url = request.ResolvedUri?.AbsoluteUri ?? request.Url;
            // 不使用 ConfigureAwait(false)：动画订阅需要回到界面线程，以便共享播放计时器在界面线程上运行。
            var image = await loader.LoadAsync(url, cancellationToken);
            if (image is null)
            {
                return null;
            }

            if (image.Source is not ApngImageSource animation)
            {
                return new MarkdownImageLease(image.Source);
            }

            Action redraw = owner.InvalidateVisual;
            animation.Changed += redraw;
            return new MarkdownImageLease(animation, () => animation.Changed -= redraw);
        }
    }
}

/// <summary>
/// 已加载的图片及其像素尺寸。
/// </summary>
/// <param name="Source">图片源；APNG 动画为 <see cref="ApngImageSource"/>。</param>
/// <param name="PixelWidth">像素宽度。</param>
/// <param name="PixelHeight">像素高度。</param>
public sealed record LoadedImage(IImageSource Source, int PixelWidth, int PixelHeight);
