namespace MessageBox.Core.Imaging;

/// <summary>
/// 按 APNG 规则把逐帧像素合成到画布上。像素格式为未预乘 alpha 的 BGRA。
/// </summary>
public sealed class ApngCompositor
{
    /// <summary>
    /// 画布宽度。
    /// </summary>
    private readonly int _width;

    /// <summary>
    /// 画布高度。
    /// </summary>
    private readonly int _height;

    /// <summary>
    /// 上一帧在下一帧绘制前需要执行的处理；为空表示无需处理。
    /// </summary>
    private ApngFrame? _pendingDispose;

    /// <summary>
    /// 处理方式为 Previous 的帧绘制前保存的区域像素。
    /// </summary>
    private byte[]? _saved;

    /// <summary>
    /// 创建合成器。
    /// </summary>
    /// <param name="width">画布宽度。</param>
    /// <param name="height">画布高度。</param>
    public ApngCompositor(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        _width = width;
        _height = height;
        Canvas = new byte[checked(width * height * 4)];
    }

    /// <summary>
    /// 当前画布像素（BGRA，未预乘 alpha，行距为宽度乘 4）。
    /// </summary>
    public byte[] Canvas { get; }

    /// <summary>
    /// 清空画布，准备从第一帧重新播放。
    /// </summary>
    public void Reset()
    {
        Array.Clear(Canvas);
        _pendingDispose = null;
        _saved = null;
    }

    /// <summary>
    /// 先处理上一帧的显示结束操作，再把一帧绘制到画布上。
    /// </summary>
    /// <param name="frame">帧信息。</param>
    /// <param name="pixels">帧区域像素（BGRA，未预乘 alpha，行距为帧宽乘 4）。</param>
    public void Render(ApngFrame frame, ReadOnlySpan<byte> pixels)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (
            frame.X < 0
            || frame.Y < 0
            || frame.Width <= 0
            || frame.Height <= 0
            || frame.X + frame.Width > _width
            || frame.Y + frame.Height > _height
        )
        {
            throw new ArgumentException("帧区域超出画布。", nameof(frame));
        }

        if (pixels.Length < frame.Width * frame.Height * 4)
        {
            throw new ArgumentException("帧像素数据不足。", nameof(pixels));
        }

        ApplyPendingDispose();
        if (frame.Dispose == ApngDisposeOp.Previous)
        {
            _saved = CopyRegion(frame);
        }

        int rowBytes = frame.Width * 4;
        for (int row = 0; row < frame.Height; row++)
        {
            var source = pixels.Slice(row * rowBytes, rowBytes);
            var target = Canvas.AsSpan(((frame.Y + row) * _width + frame.X) * 4, rowBytes);
            if (frame.Blend == ApngBlendOp.Source)
            {
                source.CopyTo(target);
            }
            else
            {
                BlendOver(source, target);
            }
        }

        _pendingDispose = frame;
    }

    /// <summary>
    /// 执行上一帧的显示结束操作。
    /// </summary>
    private void ApplyPendingDispose()
    {
        var frame = _pendingDispose;
        _pendingDispose = null;
        if (frame is null || frame.Dispose == ApngDisposeOp.None)
        {
            return;
        }

        int rowBytes = frame.Width * 4;
        for (int row = 0; row < frame.Height; row++)
        {
            var target = Canvas.AsSpan(((frame.Y + row) * _width + frame.X) * 4, rowBytes);
            if (frame.Dispose == ApngDisposeOp.Previous && _saved is not null)
            {
                _saved.AsSpan(row * rowBytes, rowBytes).CopyTo(target);
            }
            else
            {
                target.Clear();
            }
        }

        _saved = null;
    }

    /// <summary>
    /// 复制画布上一帧区域的像素。
    /// </summary>
    /// <param name="frame">帧信息。</param>
    /// <returns>区域像素。</returns>
    private byte[] CopyRegion(ApngFrame frame)
    {
        int rowBytes = frame.Width * 4;
        var region = new byte[rowBytes * frame.Height];
        for (int row = 0; row < frame.Height; row++)
        {
            Canvas
                .AsSpan(((frame.Y + row) * _width + frame.X) * 4, rowBytes)
                .CopyTo(region.AsSpan(row * rowBytes));
        }

        return region;
    }

    /// <summary>
    /// 把一行未预乘 alpha 的像素按 Over 方式叠加到目标行。
    /// </summary>
    /// <param name="source">源像素。</param>
    /// <param name="target">目标像素。</param>
    private static void BlendOver(ReadOnlySpan<byte> source, Span<byte> target)
    {
        for (int i = 0; i < source.Length; i += 4)
        {
            int sa = source[i + 3];
            if (sa == 255)
            {
                source.Slice(i, 4).CopyTo(target[i..]);
                continue;
            }

            if (sa == 0)
            {
                continue;
            }

            int da = target[i + 3];
            int dw = da * (255 - sa);
            int a = sa * 255 + dw;
            for (int c = 0; c < 3; c++)
            {
                target[i + c] = (byte)((source[i + c] * sa * 255 + target[i + c] * dw + a / 2) / a);
            }

            target[i + 3] = (byte)((a + 127) / 255);
        }
    }
}
