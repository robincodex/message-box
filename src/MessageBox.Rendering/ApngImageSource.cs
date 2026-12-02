using System.Runtime.CompilerServices;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using Aprillz.MewUI.Rendering;
using Aprillz.MewUI.Resources;
using MessageBox.Core.Imaging;

namespace MessageBox.Rendering;

/// <summary>
/// 播放 APNG 动画的图片源，可直接赋给 <see cref="Image"/> 或其他接受 <see cref="IImageSource"/> 的控件。
/// 只有存在订阅者且订阅者显示在未最小化的窗口中时才推进帧；订阅者只被弱引用。
/// </summary>
public sealed class ApngImageSource : IImageSource, INotifyImageChanged, IDisposable
{
    /// <summary>
    /// 所有帧解码后允许占用的最大字节数。
    /// </summary>
    public const long MaximumDecodedBytes = 64L * 1024 * 1024;

    /// <summary>
    /// 播放落后超过该毫秒数时直接从当前时间重新计时，而不是逐帧追赶。
    /// </summary>
    private const long ResyncThresholdMilliseconds = 1000;

    /// <summary>
    /// 动画信息。
    /// </summary>
    private readonly ApngAnimation _animation;

    /// <summary>
    /// 每帧区域解码后的像素（BGRA，未预乘）。
    /// </summary>
    private readonly byte[][] _framePixels;

    /// <summary>
    /// 帧合成器。
    /// </summary>
    private readonly ApngCompositor _compositor;

    /// <summary>
    /// 显示当前画面的可写位图。
    /// </summary>
    private readonly WriteableBitmap _bitmap;

    /// <summary>
    /// 保护订阅者集合。
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// 以委托目标为键保存处理器，目标被回收时处理器随之释放。
    /// </summary>
    private readonly ConditionalWeakTable<object, List<Action>> _handlers = new();

    /// <summary>
    /// 弱引用的委托目标，用于枚举和判断是否正在显示。
    /// </summary>
    private readonly List<WeakReference<object>> _targets = [];

    /// <summary>
    /// 没有目标的静态处理器。
    /// </summary>
    private readonly List<Action> _staticHandlers = [];

    /// <summary>
    /// 当前帧序号。
    /// </summary>
    private int _frameIndex;

    /// <summary>
    /// 已完成的循环次数。
    /// </summary>
    private int _completedLoops;

    /// <summary>
    /// 下一帧应显示的时刻（<see cref="Environment.TickCount64"/>）；0 表示需要重新计时。
    /// </summary>
    private long _nextFrameAt;

    /// <summary>
    /// 是否已按循环次数播放完毕。
    /// </summary>
    private bool _finished;

    /// <summary>
    /// 是否已释放。
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// 用已解码的帧创建图片源并绘制第一帧。
    /// </summary>
    /// <param name="animation">动画信息。</param>
    /// <param name="framePixels">每帧区域像素。</param>
    private ApngImageSource(ApngAnimation animation, byte[][] framePixels)
    {
        _animation = animation;
        _framePixels = framePixels;
        _compositor = new ApngCompositor(animation.Width, animation.Height);
        _bitmap = new WriteableBitmap(animation.Width, animation.Height);
        _compositor.Render(animation.Frames[0], framePixels[0]);
        WriteCanvas();
    }

    /// <summary>
    /// 画面像素宽度。
    /// </summary>
    public int PixelWidth => _animation.Width;

    /// <summary>
    /// 画面像素高度。
    /// </summary>
    public int PixelHeight => _animation.Height;

    /// <summary>
    /// 帧数。
    /// </summary>
    public int FrameCount => _animation.Frames.Count;

    /// <summary>
    /// 尝试把数据创建为 APNG 动画；普通 PNG、其他格式、解码失败或超出内存限制时返回 null。
    /// </summary>
    /// <param name="data">图片文件内容。</param>
    /// <returns>动画图片源或 null。</returns>
    public static ApngImageSource? TryCreate(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        try
        {
            var animation = ApngParser.TryParse(data);
            if (animation is null)
            {
                return null;
            }

            long budget = (long)animation.Width * animation.Height * 4 * 2;
            var pixels = new byte[animation.Frames.Count][];
            for (int i = 0; i < pixels.Length; i++)
            {
                var frame = animation.Frames[i];
                budget += (long)frame.Width * frame.Height * 4;
                if (
                    budget > MaximumDecodedBytes
                    || !ImageDecoders.TryDecode(frame.Png, out var decoded)
                    || decoded.WidthPx != frame.Width
                    || decoded.HeightPx != frame.Height
                    || decoded.Data.Length < frame.Width * frame.Height * 4
                )
                {
                    return null;
                }

                pixels[i] = decoded.Data;
            }

            return new ApngImageSource(animation, pixels);
        }
        // 图片内容不可信，解码器抛出的任何异常都视为不是可用的 APNG。
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 画面变化时触发（在界面线程上）；处理器按其目标对象弱引用保存，订阅后开始播放。
    /// </summary>
    public event Action? Changed
    {
        add
        {
            if (value is null)
            {
                return;
            }

            lock (_gate)
            {
                if (value.Target is { } target)
                {
                    if (!_handlers.TryGetValue(target, out var list))
                    {
                        list = [];
                        _handlers.Add(target, list);
                        _targets.Add(new WeakReference<object>(target));
                    }

                    list.Add(value);
                }
                else
                {
                    _staticHandlers.Add(value);
                }
            }

            if (_animation.Frames.Count > 1)
            {
                ApngPlayer.Register(this);
            }
        }
        remove
        {
            if (value is null)
            {
                return;
            }

            lock (_gate)
            {
                if (value.Target is not { } target)
                {
                    _staticHandlers.Remove(value);
                    return;
                }

                if (_handlers.TryGetValue(target, out var list))
                {
                    list.Remove(value);
                    if (list.Count == 0)
                    {
                        _handlers.Remove(target);
                        _targets.RemoveAll(reference =>
                            !reference.TryGetTarget(out var alive) || ReferenceEquals(alive, target)
                        );
                    }
                }
            }
        }
    }

    /// <inheritdoc/>
    IImage IImageSource.CreateImage(IGraphicsFactory factory) =>
        ((IImageSource)_bitmap).CreateImage(factory);

    /// <summary>
    /// 停止播放并释放位图。
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_gate)
        {
            _handlers.Clear();
            _targets.Clear();
            _staticHandlers.Clear();
        }

        _bitmap.Dispose();
    }

    /// <summary>
    /// 由播放器在界面线程上调用，按时间推进帧。
    /// </summary>
    /// <param name="now">当前时刻（<see cref="Environment.TickCount64"/>）。</param>
    /// <returns>仍需继续调度时返回 true。</returns>
    internal bool Advance(long now)
    {
        if (_disposed || _finished)
        {
            return false;
        }

        if (!TryGetVisibility(out bool shown))
        {
            _nextFrameAt = 0;
            return false;
        }

        if (!shown)
        {
            _nextFrameAt = 0;
            return true;
        }

        if (_nextFrameAt == 0)
        {
            _nextFrameAt = now + CurrentDelay;
            return true;
        }

        if (now < _nextFrameAt)
        {
            return true;
        }

        if (now - _nextFrameAt > ResyncThresholdMilliseconds)
        {
            _nextFrameAt = now;
        }

        // 一次最多追赶一整轮，避免长时间卡顿后连续合成大量帧。
        for (int step = 0; step < FrameCount && now >= _nextFrameAt; step++)
        {
            if (!MoveNext())
            {
                _finished = true;
                break;
            }

            _nextFrameAt += CurrentDelay;
        }

        if (now >= _nextFrameAt)
        {
            _nextFrameAt = now + CurrentDelay;
        }

        WriteCanvas();
        RaiseChanged();
        return !_finished;
    }

    /// <summary>
    /// 当前帧的显示时长（毫秒）。
    /// </summary>
    private int CurrentDelay => _animation.Frames[_frameIndex].DelayMilliseconds;

    /// <summary>
    /// 合成下一帧；一轮结束时清空画布重新开始。
    /// </summary>
    /// <returns>已按循环次数播放完毕时返回 false，画面停留在最后一帧。</returns>
    private bool MoveNext()
    {
        int next = _frameIndex + 1;
        if (next == FrameCount)
        {
            _completedLoops++;
            if (_animation.PlayCount > 0 && _completedLoops >= _animation.PlayCount)
            {
                return false;
            }

            _compositor.Reset();
            next = 0;
        }

        _compositor.Render(_animation.Frames[next], _framePixels[next]);
        _frameIndex = next;
        return true;
    }

    /// <summary>
    /// 把画布写入位图。
    /// </summary>
    private void WriteCanvas() =>
        _bitmap.WritePixels(0, 0, PixelWidth, PixelHeight, _compositor.Canvas, PixelWidth * 4);

    /// <summary>
    /// 判断是否还有订阅者，以及是否有订阅者正显示在未最小化的窗口中。
    /// </summary>
    /// <param name="shown">是否正在显示；静态处理器或非界面元素目标视为正在显示。</param>
    /// <returns>仍有订阅者时返回 true。</returns>
    private bool TryGetVisibility(out bool shown)
    {
        shown = false;
        lock (_gate)
        {
            _targets.RemoveAll(reference => !reference.TryGetTarget(out _));
            if (_staticHandlers.Count > 0)
            {
                shown = true;
                return true;
            }

            foreach (var reference in _targets)
            {
                if (
                    reference.TryGetTarget(out var target)
                    && (
                        target is not Element element
                        || element.FindVisualRoot()
                            is Window { WindowState: not WindowState.Minimized }
                    )
                )
                {
                    shown = true;
                    break;
                }
            }

            return _targets.Count > 0;
        }
    }

    /// <summary>
    /// 在锁外调用所有存活的处理器。
    /// </summary>
    private void RaiseChanged()
    {
        var snapshot = new List<Action>();
        lock (_gate)
        {
            snapshot.AddRange(_staticHandlers);
            foreach (var reference in _targets)
            {
                if (
                    reference.TryGetTarget(out var target)
                    && _handlers.TryGetValue(target, out var list)
                )
                {
                    snapshot.AddRange(list);
                }
            }
        }

        foreach (var handler in snapshot)
        {
            handler();
        }
    }
}
