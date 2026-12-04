using System.Collections.Concurrent;
using System.Net.Http.Headers;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using Aprillz.MewUI.Markdown;
using Aprillz.MewUI.Rendering;
using Aprillz.MewUI.Resources;
using MessageBox.Core.Storage;
using RobinCode.MessageBox.Client.Cards;

namespace MessageBox.Rendering;

/// <summary>
/// 加载并缓存消息中的远程图片，限制协议、字节数和像素数；可选接入按内容 SHA1 去重的持久缓存。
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
    /// 获取可选的持久缓存；为空时只使用内存缓存。
    /// </summary>
    private readonly IImageCache? _store;

    /// <summary>
    /// 以绝对地址为键缓存加载任务，失败结果也会缓存以免重复请求。
    /// </summary>
    private readonly ConcurrentDictionary<string, Lazy<Task<LoadedImage?>>> _cache = new(
        StringComparer.Ordinal
    );

    /// <summary>
    /// 创建图片加载器。
    /// </summary>
    /// <param name="store">可选的持久缓存，命中时不再请求网络。</param>
    public RemoteImageLoader(IImageCache? store = null)
    {
        _store = store;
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
    /// <param name="owner">引用图片的消息；接入持久缓存时记录引用，以便消息删除时清理图片。</param>
    /// <param name="cancellationToken">取消当前等待，不会取消共享的下载任务。</param>
    /// <returns>可共享的图片；APNG 动画会以 <see cref="ApngImageSource"/> 返回。</returns>
    public async Task<LoadedImage?> LoadAsync(
        string url,
        ImageOwner? owner = null,
        CancellationToken cancellationToken = default
    )
    {
        if (!CardParser.IsWebUrl(url))
        {
            return null;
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
        var image = await entry.Value.WaitAsync(cancellationToken);
        if (image?.Sha1 is { } sha1 && owner is not null && _store is { } store)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    store.AddReference(owner, sha1);
                }
                // 引用记录失败只影响清理时机，不影响显示。
                catch (Exception) { }
            });
        }

        return image;
    }

    /// <summary>
    /// 为指定的 Markdown 视图创建图片解析器，只接受 http/https 地址；APNG 动画换帧时会重绘该视图。
    /// </summary>
    /// <param name="owner">使用解析器的 Markdown 视图。</param>
    /// <param name="message">引用图片的消息；为空时不记录引用。</param>
    /// <returns>图片解析器。</returns>
    public IMarkdownImageResolver CreateMarkdownResolver(
        Element owner,
        ImageOwner? message = null
    ) => new MarkdownResolver(this, owner, message);

    /// <summary>
    /// 清除内存与持久图片缓存，之后显示的图片会重新下载；已显示的图片不受影响。
    /// </summary>
    /// <returns>从持久缓存删除的图片数；只有内存缓存时为 0。</returns>
    public async Task<int> ClearCacheAsync()
    {
        _cache.Clear();
        return _store is { } store ? await Task.Run(store.Clear).ConfigureAwait(false) : 0;
    }

    /// <summary>
    /// 释放 HTTP 客户端。
    /// </summary>
    public void Dispose() => _http.Dispose();

    /// <summary>
    /// 先查持久缓存，未命中再下载；解码成功后按响应头写入缓存，所有失败都转换为 null。
    /// </summary>
    /// <param name="url">绝对地址。</param>
    /// <returns>图片或 null。</returns>
    private async Task<LoadedImage?> DownloadAsync(string url)
    {
        if (_store is { } store)
        {
            try
            {
                if (await Task.Run(() => store.Find(url)).ConfigureAwait(false) is { } cached)
                {
                    if (Decode(cached.Data, cached.Sha1) is { } hit)
                    {
                        return hit;
                    }
                }
            }
            // 缓存损坏或不可用时退回网络下载。
            catch (Exception) { }
        }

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
            var image = Decode(bytes, null);
            if (
                image is null
                || _store is null
                || ImageCachePolicy.GetLifetime(
                    response.Headers,
                    response.Content.Headers,
                    DateTimeOffset.UtcNow
                )
                    is not TimeSpan lifetime
            )
            {
                return image;
            }

            try
            {
                return image with { Sha1 = _store.Save(url, bytes, lifetime) };
            }
            // 写入缓存失败不影响本次显示。
            catch (Exception)
            {
                return image;
            }
        }
        // 远程内容不可信，下载中的任何异常都视为加载失败。
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 解码图片：先尝试 APNG 动画，再交给 MewUI 的静态解码器；超出像素限制或解码失败时返回 null。
    /// </summary>
    /// <param name="bytes">图片原始字节。</param>
    /// <param name="sha1">已知的内容 SHA1；未写入持久缓存时为空。</param>
    /// <returns>图片或 null。</returns>
    private static LoadedImage? Decode(byte[] bytes, string? sha1)
    {
        try
        {
            if (ApngImageSource.TryCreate(bytes) is { } animation)
            {
                return new LoadedImage(
                    animation,
                    animation.PixelWidth,
                    animation.PixelHeight,
                    sha1
                );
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

            return new LoadedImage(source, source.PixelWidth, source.PixelHeight, sha1);
        }
        // 内容不可信，解码器抛出的任何异常都视为解码失败。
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
    /// <param name="message">引用图片的消息。</param>
    private sealed class MarkdownResolver(
        RemoteImageLoader loader,
        Element owner,
        ImageOwner? message
    ) : IMarkdownImageResolver
    {
        /// <inheritdoc/>
        public async ValueTask<MarkdownImageLease?> ResolveAsync(
            MarkdownImageRequest request,
            CancellationToken cancellationToken
        )
        {
            string url = request.ResolvedUri?.AbsoluteUri ?? request.Url;
            // 不使用 ConfigureAwait(false)：动画订阅需要回到界面线程，以便共享播放计时器在界面线程上运行。
            var image = await loader.LoadAsync(url, message, cancellationToken);
            if (image is null)
            {
                return null;
            }

            var sized = MessageRenderer.ReadImageSizeFromTitle(request.Title) is Size bounds
                ? new SizedMarkdownImageSource(image, bounds)
                : null;
            if (sized is not null && Application.IsRunning)
            {
                // 在原生异步解析流程中创建位图，解码失败时仍能显示替代文本。
                sized.Prepare(Application.Current.GraphicsFactory);
            }

            IImageSource source = sized is null ? image.Source : sized;
            if (image.Source is not ApngImageSource animation)
            {
                return new MarkdownImageLease(source, sized is null ? null : sized.Dispose);
            }

            Action redraw = owner.InvalidateVisual;
            animation.Changed += redraw;
            return new MarkdownImageLease(source, () =>
            {
                animation.Changed -= redraw;
                sized?.Dispose();
            });
        }
    }

    /// <summary>
    /// 通过 MewUI 可独立设置布局尺寸的图片接口绘制原图，继续共用缓存和 APNG 的可写位图。
    /// </summary>
    /// <param name="image">已解码的原图。</param>
    /// <param name="bounds">显示宽高的上限。</param>
    private sealed class SizedMarkdownImageSource(LoadedImage image, Size bounds)
        : IVectorImageSource,
            IDisposable
    {
        /// <summary>
        /// 绘制时使用的原图方向。
        /// </summary>
        private readonly ImageOrientation _orientation = GetOrientation(image.Source);

        /// <summary>
        /// 当前图片租约持有的后端位图；动画通过同一位图呈现新帧。
        /// </summary>
        private IImage? _bitmap;

        /// <inheritdoc/>
        public Size IntrinsicSize { get; } =
            Fit(
                OrientationTransform.GetOrientedSize(
                    GetOrientation(image.Source),
                    image.PixelWidth,
                    image.PixelHeight
                ),
                bounds
            );

        /// <inheritdoc/>
        public IImage CreateImage(IGraphicsFactory factory)
        {
            double scale = Math.Min(
                1,
                (double)MessageRenderer.MaximumImageDimension
                    / Math.Max(image.PixelWidth, image.PixelHeight)
            );
            return image.Source.CreateImage(
                factory,
                (int)Math.Ceiling(image.PixelWidth * scale),
                (int)Math.Ceiling(image.PixelHeight * scale)
            );
        }

        /// <inheritdoc/>
        public void Render(IGraphicsContext context, Rect destination)
        {
            var bitmap = _bitmap ?? Prepare(Application.Current.GraphicsFactory);
            var size = OrientationTransform.GetOrientedSize(
                _orientation,
                bitmap.PixelWidth,
                bitmap.PixelHeight
            );
            context.DrawImageOriented(
                bitmap,
                _orientation,
                bitmap.PixelWidth,
                bitmap.PixelHeight,
                new Rect(0, 0, size.Width, size.Height),
                destination
            );
        }

        /// <inheritdoc/>
        public void Dispose() => _bitmap?.Dispose();

        /// <summary>
        /// 准备可在此租约内复用的后端位图。
        /// </summary>
        /// <param name="factory">当前应用的图形工厂。</param>
        /// <returns>后端位图。</returns>
        public IImage Prepare(IGraphicsFactory factory) => _bitmap ??= CreateImage(factory);

        /// <summary>
        /// 读取图片方向；没有方向元数据时保持原方向。
        /// </summary>
        /// <param name="source">原图。</param>
        /// <returns>归一化的方向。</returns>
        private static ImageOrientation GetOrientation(IImageSource source) =>
            source is IOrientedImageSource oriented
                ? OrientationTransform.Normalize(oriented.Orientation)
                : ImageOrientation.Normal;

        /// <summary>
        /// 在不放大和不裁剪的前提下，把原尺寸等比缩放到指定边界内。
        /// </summary>
        /// <param name="original">原图尺寸。</param>
        /// <param name="bounds">尺寸上限。</param>
        /// <returns>缩放后的尺寸。</returns>
        private static Size Fit(Size original, Size bounds)
        {
            double scale = Math.Min(
                1,
                Math.Min(bounds.Width / original.Width, bounds.Height / original.Height)
            );
            return new Size(original.Width * scale, original.Height * scale);
        }
    }
}

/// <summary>
/// 已加载的图片及其像素尺寸。
/// </summary>
/// <param name="Source">图片源；APNG 动画为 <see cref="ApngImageSource"/>。</param>
/// <param name="PixelWidth">像素宽度。</param>
/// <param name="PixelHeight">像素高度。</param>
/// <param name="Sha1">图片内容的 SHA1；未写入持久缓存时为空。</param>
public sealed record LoadedImage(
    IImageSource Source,
    int PixelWidth,
    int PixelHeight,
    string? Sha1 = null
);
