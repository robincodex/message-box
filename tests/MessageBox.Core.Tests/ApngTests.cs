using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using MessageBox.Core.Imaging;

namespace MessageBox.Core.Tests;

/// <summary>
/// 验证 APNG 的分块解析与逐帧合成。
/// </summary>
public sealed class ApngTests
{
    /// <summary>
    /// 不透明蓝色（BGRA）。
    /// </summary>
    private static readonly byte[] Blue = [255, 0, 0, 255];

    /// <summary>
    /// 半透明红色（BGRA，未预乘）。
    /// </summary>
    private static readonly byte[] HalfRed = [0, 0, 255, 128];

    /// <summary>
    /// 不透明绿色（BGRA）。
    /// </summary>
    private static readonly byte[] Green = [0, 255, 0, 255];

    /// <summary>
    /// 全透明像素。
    /// </summary>
    private static readonly byte[] Clear = [0, 0, 0, 0];

    /// <summary>
    /// 验证没有 acTL 的普通 PNG 不被当作动画。
    /// </summary>
    [Fact]
    public void TryParse_StaticPng_ReturnsNull()
    {
        byte[] png = Png(Chunk("IHDR", Ihdr(1, 1)), Chunk("IDAT", Zlib(1, [1, 2, 3, 4])));

        Assert.Null(ApngParser.TryParse(png));
    }

    /// <summary>
    /// 验证 IDAT 前有 fcTL 时默认图像作为第一帧，各帧元数据正确，且拆出的单帧 PNG 带共享分块和正确的图像数据。
    /// </summary>
    [Fact]
    public void TryParse_SplitsFramesIntoStandalonePngs()
    {
        byte[] frame0 = Zlib(2, [1, 2, 3, 4, 5, 6, 7, 8]);
        byte[] frame1 = Zlib(1, [9, 10, 11, 12]);
        byte[] gamma = [0, 0, 177, 143];
        byte[] apng = Png(
            Chunk("IHDR", Ihdr(2, 1)),
            Chunk("acTL", Actl(2, 3)),
            Chunk("gAMA", gamma),
            Chunk("fcTL", Fctl(0, 2, 1, 0, 0, 5, 100, 0, 0)),
            Chunk("IDAT", frame0),
            Chunk("fcTL", Fctl(1, 1, 1, 1, 0, 1, 4, 2, 1)),
            Chunk("fdAT", [.. SequenceNumber(2), .. frame1]),
            Chunk("IEND", [])
        );

        var animation = ApngParser.TryParse(apng);

        Assert.NotNull(animation);
        Assert.Equal((2, 1, 3), (animation.Width, animation.Height, animation.PlayCount));
        Assert.Equal(
            [
                (0, 0, 2, 1, 50, ApngDisposeOp.None, ApngBlendOp.Source),
                (1, 0, 1, 1, 250, ApngDisposeOp.Previous, ApngBlendOp.Over),
            ],
            animation.Frames.Select(f =>
                (f.X, f.Y, f.Width, f.Height, f.DelayMilliseconds, f.Dispose, f.Blend)
            )
        );
        AssertStandalonePng(animation.Frames[0].Png, Ihdr(2, 1), gamma, frame0);
        AssertStandalonePng(animation.Frames[1].Png, Ihdr(1, 1), gamma, frame1);
    }

    /// <summary>
    /// 验证 fcTL 位于 IDAT 之后时默认图像不属于动画。
    /// </summary>
    [Fact]
    public void TryParse_DefaultImageBeforeFirstFrameControl_IsNotAFrame()
    {
        byte[] frame = Zlib(1, [9, 10, 11, 12]);
        byte[] apng = Png(
            Chunk("IHDR", Ihdr(1, 1)),
            Chunk("acTL", Actl(1, 0)),
            Chunk("IDAT", Zlib(1, [1, 2, 3, 4])),
            Chunk("fcTL", Fctl(0, 1, 1, 0, 0, 1, 10, 1, 0)),
            Chunk("fdAT", [.. SequenceNumber(1), .. frame]),
            Chunk("IEND", [])
        );

        var animation = ApngParser.TryParse(apng);

        Assert.NotNull(animation);
        var only = Assert.Single(animation.Frames);
        Assert.Equal(
            (0, 0, 1, 1, 100, ApngDisposeOp.Background, ApngBlendOp.Source),
            (
                only.X,
                only.Y,
                only.Width,
                only.Height,
                only.DelayMilliseconds,
                only.Dispose,
                only.Blend
            )
        );
        AssertStandalonePng(only.Png, Ihdr(1, 1), null, frame);
    }

    /// <summary>
    /// 验证帧时长的换算：分母为 0 按 100 处理，不超过 10 毫秒按 100 毫秒处理。
    /// </summary>
    /// <param name="numerator">时长分子。</param>
    /// <param name="denominator">时长分母。</param>
    /// <param name="expected">期望毫秒数。</param>
    [Theory]
    [InlineData(3, 0, 30)]
    [InlineData(1, 0, 100)]
    [InlineData(0, 10, 100)]
    [InlineData(11, 1000, 11)]
    [InlineData(2, 1, 2000)]
    public void TryParse_NormalizesFrameDelay(int numerator, int denominator, int expected)
    {
        byte[] apng = Png(
            Chunk("IHDR", Ihdr(1, 1)),
            Chunk("acTL", Actl(1, 0)),
            Chunk("fcTL", Fctl(0, 1, 1, 0, 0, numerator, denominator, 0, 0)),
            Chunk("IDAT", Zlib(1, [1, 2, 3, 4])),
            Chunk("IEND", [])
        );

        var animation = ApngParser.TryParse(apng);

        Assert.NotNull(animation);
        Assert.Equal(expected, Assert.Single(animation.Frames).DelayMilliseconds);
    }

    /// <summary>
    /// 验证帧区域越界或处理方式非法时拒绝解析。
    /// </summary>
    /// <param name="width">帧宽。</param>
    /// <param name="x">帧左边距。</param>
    /// <param name="dispose">处理方式。</param>
    /// <param name="blend">混合方式。</param>
    [Theory]
    [InlineData(2, 0, 0, 0)]
    [InlineData(1, 1, 0, 0)]
    [InlineData(1, 0, 3, 0)]
    [InlineData(1, 0, 0, 2)]
    public void TryParse_InvalidFrameControl_ReturnsNull(int width, int x, int dispose, int blend)
    {
        byte[] apng = Png(
            Chunk("IHDR", Ihdr(1, 1)),
            Chunk("acTL", Actl(1, 0)),
            Chunk("fcTL", Fctl(0, width, 1, x, 0, 1, 10, dispose, blend)),
            Chunk("IDAT", Zlib(1, [1, 2, 3, 4])),
            Chunk("IEND", [])
        );

        Assert.Null(ApngParser.TryParse(apng));
    }

    /// <summary>
    /// 验证 Source/Over 混合以及 None/Previous/Background 处理方式按顺序生效，重置后画布清空。
    /// </summary>
    [Fact]
    public void Compositor_AppliesBlendAndDisposeInOrder()
    {
        var compositor = new ApngCompositor(2, 1);

        compositor.Render(Frame(0, 2, ApngDisposeOp.None, ApngBlendOp.Source), [.. Blue, .. Clear]);
        Assert.Equal([.. Blue, .. Clear], compositor.Canvas);

        compositor.Render(Frame(1, 1, ApngDisposeOp.Previous, ApngBlendOp.Over), HalfRed);
        Assert.Equal([.. Blue, .. HalfRed], compositor.Canvas);

        compositor.Render(Frame(0, 1, ApngDisposeOp.Background, ApngBlendOp.Over), HalfRed);
        Assert.Equal([127, 0, 128, 255, .. Clear], compositor.Canvas);

        compositor.Render(Frame(1, 1, ApngDisposeOp.None, ApngBlendOp.Over), Green);
        Assert.Equal([.. Clear, .. Green], compositor.Canvas);

        compositor.Reset();
        Assert.Equal([.. Clear, .. Clear], compositor.Canvas);
    }

    /// <summary>
    /// 断言单帧 PNG 的分块序列、尺寸、图像数据与 CRC。
    /// </summary>
    /// <param name="png">单帧 PNG。</param>
    /// <param name="header">期望的 IHDR 数据。</param>
    /// <param name="gamma">期望的 gAMA 数据；为空表示不应包含。</param>
    /// <param name="imageData">期望的 IDAT 数据。</param>
    private static void AssertStandalonePng(
        byte[] png,
        byte[] header,
        byte[]? gamma,
        byte[] imageData
    )
    {
        Assert.Equal([137, 80, 78, 71, 13, 10, 26, 10], png[..8]);
        var chunks = new List<(string Type, byte[] Data, uint Crc)>();
        for (int offset = 8; offset < png.Length; )
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset));
            chunks.Add(
                (
                    Encoding.ASCII.GetString(png, offset + 4, 4),
                    png[(offset + 8)..(offset + 8 + length)],
                    BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset + 8 + length))
                )
            );
            offset += 12 + length;
        }

        var expected = new List<(string, byte[])> { ("IHDR", header) };
        if (gamma is not null)
        {
            expected.Add(("gAMA", gamma));
        }

        expected.Add(("IDAT", imageData));
        expected.Add(("IEND", []));
        Assert.Equal(expected, chunks.Select(c => (c.Type, c.Data)));
        Assert.Equal(0xAE426082u, chunks[^1].Crc);
        Assert.All(chunks, c => Assert.Equal(Crc32(c.Type, c.Data), c.Crc));
    }

    /// <summary>
    /// 构造帧信息。
    /// </summary>
    /// <param name="x">左边距。</param>
    /// <param name="width">宽度。</param>
    /// <param name="dispose">处理方式。</param>
    /// <param name="blend">混合方式。</param>
    /// <returns>帧信息。</returns>
    private static ApngFrame Frame(int x, int width, ApngDisposeOp dispose, ApngBlendOp blend) =>
        new(x, 0, width, 1, 100, dispose, blend, []);

    /// <summary>
    /// 拼接 PNG 签名与分块。
    /// </summary>
    /// <param name="chunks">分块。</param>
    /// <returns>PNG 数据。</returns>
    private static byte[] Png(params byte[][] chunks) =>
        [137, 80, 78, 71, 13, 10, 26, 10, .. chunks.SelectMany(c => c)];

    /// <summary>
    /// 构造分块；解析器不校验输入 CRC，因此 CRC 写 0。
    /// </summary>
    /// <param name="type">分块类型。</param>
    /// <param name="data">分块数据。</param>
    /// <returns>分块字节。</returns>
    private static byte[] Chunk(string type, byte[] data) =>
        [.. SequenceNumber(data.Length), .. Encoding.ASCII.GetBytes(type), .. data, 0, 0, 0, 0];

    /// <summary>
    /// 构造 8 位 RGBA 的 IHDR 数据。
    /// </summary>
    /// <param name="width">宽度。</param>
    /// <param name="height">高度。</param>
    /// <returns>IHDR 数据。</returns>
    private static byte[] Ihdr(int width, int height) =>
        [.. SequenceNumber(width), .. SequenceNumber(height), 8, 6, 0, 0, 0];

    /// <summary>
    /// 构造 acTL 数据。
    /// </summary>
    /// <param name="frames">帧数。</param>
    /// <param name="plays">循环次数。</param>
    /// <returns>acTL 数据。</returns>
    private static byte[] Actl(int frames, int plays) =>
        [.. SequenceNumber(frames), .. SequenceNumber(plays)];

    /// <summary>
    /// 构造 fcTL 数据。
    /// </summary>
    /// <returns>fcTL 数据。</returns>
    private static byte[] Fctl(
        int sequence,
        int width,
        int height,
        int x,
        int y,
        int delayNumerator,
        int delayDenominator,
        int dispose,
        int blend
    ) =>
        [
            .. SequenceNumber(sequence),
            .. SequenceNumber(width),
            .. SequenceNumber(height),
            .. SequenceNumber(x),
            .. SequenceNumber(y),
            (byte)(delayNumerator >> 8),
            (byte)delayNumerator,
            (byte)(delayDenominator >> 8),
            (byte)delayDenominator,
            (byte)dispose,
            (byte)blend,
        ];

    /// <summary>
    /// 把 32 位整数写成大端字节。
    /// </summary>
    /// <param name="value">数值。</param>
    /// <returns>4 个字节。</returns>
    private static byte[] SequenceNumber(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    /// <summary>
    /// 把单行 RGBA 像素加上过滤字节后用 zlib 压缩。
    /// </summary>
    /// <param name="width">每行像素数。</param>
    /// <param name="rgba">像素数据。</param>
    /// <returns>压缩数据。</returns>
    private static byte[] Zlib(int width, byte[] rgba)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal))
        {
            for (int offset = 0; offset < rgba.Length; offset += width * 4)
            {
                zlib.WriteByte(0);
                zlib.Write(rgba, offset, width * 4);
            }
        }

        return output.ToArray();
    }

    /// <summary>
    /// 按 PNG 规范计算分块 CRC，作为独立的期望值。
    /// </summary>
    /// <param name="type">分块类型。</param>
    /// <param name="data">分块数据。</param>
    /// <returns>CRC 值。</returns>
    private static uint Crc32(string type, byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in (byte[])[.. Encoding.ASCII.GetBytes(type), .. data])
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ (0xEDB88320 & (0u - (crc & 1)));
            }
        }

        return ~crc;
    }
}
