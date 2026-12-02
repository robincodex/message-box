using System.Buffers.Binary;

namespace MessageBox.Core.Imaging;

/// <summary>
/// 帧显示结束后对其区域的处理方式。
/// </summary>
public enum ApngDisposeOp : byte
{
    /// <summary>
    /// 保留帧内容。
    /// </summary>
    None = 0,

    /// <summary>
    /// 把帧区域清为全透明。
    /// </summary>
    Background = 1,

    /// <summary>
    /// 把帧区域恢复为绘制该帧之前的内容。
    /// </summary>
    Previous = 2,
}

/// <summary>
/// 帧绘制到画布时的混合方式。
/// </summary>
public enum ApngBlendOp : byte
{
    /// <summary>
    /// 直接覆盖帧区域（包括 alpha）。
    /// </summary>
    Source = 0,

    /// <summary>
    /// 按 alpha 叠加到现有内容上。
    /// </summary>
    Over = 1,
}

/// <summary>
/// APNG 的一帧。
/// </summary>
/// <param name="X">帧区域在画布上的左边距（像素）。</param>
/// <param name="Y">帧区域在画布上的上边距（像素）。</param>
/// <param name="Width">帧区域宽度（像素）。</param>
/// <param name="Height">帧区域高度（像素）。</param>
/// <param name="DelayMilliseconds">帧显示时长（毫秒）。</param>
/// <param name="Dispose">帧显示结束后的处理方式。</param>
/// <param name="Blend">帧的混合方式。</param>
/// <param name="Png">只包含本帧图像数据的独立 PNG 文件，可交给普通 PNG 解码器。</param>
public sealed record ApngFrame(
    int X,
    int Y,
    int Width,
    int Height,
    int DelayMilliseconds,
    ApngDisposeOp Dispose,
    ApngBlendOp Blend,
    byte[] Png
);

/// <summary>
/// 解析后的 APNG 动画。
/// </summary>
/// <param name="Width">画布宽度（像素）。</param>
/// <param name="Height">画布高度（像素）。</param>
/// <param name="PlayCount">循环次数；0 表示无限循环。</param>
/// <param name="Frames">按播放顺序排列的帧。</param>
public sealed record ApngAnimation(
    int Width,
    int Height,
    int PlayCount,
    IReadOnlyList<ApngFrame> Frames
);

/// <summary>
/// 解析 APNG（动画 PNG）的分块结构，把每一帧拆成独立的 PNG 文件；不解压图像数据。
/// </summary>
public static class ApngParser
{
    /// <summary>
    /// 允许的最大帧数。
    /// </summary>
    public const int MaximumFrames = 1024;

    /// <summary>
    /// 帧时长不超过 10 毫秒时采用的时长（毫秒），与主流浏览器一致。
    /// </summary>
    public const int DefaultDelayMilliseconds = 100;

    /// <summary>
    /// PNG 文件签名。
    /// </summary>
    private static ReadOnlySpan<byte> Signature => [137, 80, 78, 71, 13, 10, 26, 10];

    /// <summary>
    /// CRC-32 查找表。
    /// </summary>
    private static readonly uint[] CrcTable = CreateCrcTable();

    /// <summary>
    /// 尝试把数据解析为 APNG。
    /// </summary>
    /// <param name="data">PNG 文件内容。</param>
    /// <returns>动画；不是 APNG、结构不合法或超出限制时返回 null。</returns>
    public static ApngAnimation? TryParse(ReadOnlySpan<byte> data)
    {
        if (data.Length < Signature.Length || !data[..Signature.Length].SequenceEqual(Signature))
        {
            return null;
        }

        byte[]? header = null;
        int width = 0;
        int height = 0;
        int playCount = 0;
        bool animated = false;
        bool seenImageData = false;
        var sharedChunks = new List<(string Type, byte[] Data)>();
        var frames = new List<ApngFrame>();
        FrameBuilder? current = null;

        int offset = Signature.Length;
        while (offset + 12 <= data.Length)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
            if (length > (uint)(data.Length - offset - 12))
            {
                return null;
            }

            string type = System.Text.Encoding.ASCII.GetString(data.Slice(offset + 4, 4));
            var body = data.Slice(offset + 8, (int)length);
            offset += 12 + (int)length;

            if (header is null)
            {
                if (type != "IHDR" || body.Length != 13)
                {
                    return null;
                }

                header = body.ToArray();
                width = BinaryPrimitives.ReadInt32BigEndian(body);
                height = BinaryPrimitives.ReadInt32BigEndian(body[4..]);
                if (width <= 0 || height <= 0)
                {
                    return null;
                }

                continue;
            }

            switch (type)
            {
                case "acTL":
                    if (seenImageData)
                    {
                        break;
                    }

                    if (body.Length != 8)
                    {
                        return null;
                    }

                    uint frameCount = BinaryPrimitives.ReadUInt32BigEndian(body);
                    uint plays = BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
                    if (frameCount == 0 || frameCount > MaximumFrames || plays > int.MaxValue)
                    {
                        return null;
                    }

                    animated = true;
                    playCount = (int)plays;
                    break;
                case "fcTL":
                    if (
                        !animated
                        || !TryCompleteFrame(current, header, sharedChunks, frames)
                        || frames.Count >= MaximumFrames
                    )
                    {
                        return null;
                    }

                    current = ReadFrameControl(body, width, height);
                    if (current is null)
                    {
                        return null;
                    }

                    // 位于 IDAT 之前的 fcTL 表示默认图像同时是第一帧。
                    current.UsesImageData = !seenImageData;
                    break;
                case "IDAT":
                    if (!animated)
                    {
                        return null;
                    }

                    seenImageData = true;
                    if (current?.UsesImageData == true)
                    {
                        current.Data.Write(body);
                    }

                    break;
                case "fdAT":
                    if (current is null || current.UsesImageData || body.Length <= 4)
                    {
                        return null;
                    }

                    current.Data.Write(body[4..]);
                    break;
                case "IEND":
                    offset = data.Length;
                    break;
                default:
                    // 调色板、透明度、色彩空间等位于图像数据之前的分块需要复制到每一帧。
                    if (!seenImageData)
                    {
                        sharedChunks.Add((type, body.ToArray()));
                    }

                    break;
            }
        }

        if (
            header is null
            || !animated
            || !seenImageData
            || !TryCompleteFrame(current, header, sharedChunks, frames)
            || frames.Count == 0
        )
        {
            return null;
        }

        return new ApngAnimation(width, height, playCount, frames);
    }

    /// <summary>
    /// 读取帧控制块。
    /// </summary>
    /// <param name="body">fcTL 数据。</param>
    /// <param name="canvasWidth">画布宽度。</param>
    /// <param name="canvasHeight">画布高度。</param>
    /// <returns>帧构建器；字段不合法时返回 null。</returns>
    private static FrameBuilder? ReadFrameControl(
        ReadOnlySpan<byte> body,
        int canvasWidth,
        int canvasHeight
    )
    {
        if (body.Length != 26)
        {
            return null;
        }

        uint frameWidth = BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
        uint frameHeight = BinaryPrimitives.ReadUInt32BigEndian(body[8..]);
        uint x = BinaryPrimitives.ReadUInt32BigEndian(body[12..]);
        uint y = BinaryPrimitives.ReadUInt32BigEndian(body[16..]);
        ushort delayNumerator = BinaryPrimitives.ReadUInt16BigEndian(body[20..]);
        ushort delayDenominator = BinaryPrimitives.ReadUInt16BigEndian(body[22..]);
        byte dispose = body[24];
        byte blend = body[25];
        if (
            frameWidth == 0
            || frameHeight == 0
            || (ulong)x + frameWidth > (ulong)canvasWidth
            || (ulong)y + frameHeight > (ulong)canvasHeight
            || dispose > (byte)ApngDisposeOp.Previous
            || blend > (byte)ApngBlendOp.Over
        )
        {
            return null;
        }

        int delay = delayNumerator * 1000 / (delayDenominator == 0 ? 100 : delayDenominator);
        return new FrameBuilder
        {
            X = (int)x,
            Y = (int)y,
            Width = (int)frameWidth,
            Height = (int)frameHeight,
            DelayMilliseconds = delay <= 10 ? DefaultDelayMilliseconds : delay,
            Dispose = (ApngDisposeOp)dispose,
            Blend = (ApngBlendOp)blend,
        };
    }

    /// <summary>
    /// 结束当前帧并加入帧列表。
    /// </summary>
    /// <param name="frame">当前帧；为空表示尚无帧。</param>
    /// <param name="header">原始 IHDR 数据。</param>
    /// <param name="sharedChunks">需要复制到每帧的辅助分块。</param>
    /// <param name="frames">帧列表。</param>
    /// <returns>没有帧或帧数据完整时返回 true；帧缺少图像数据时返回 false。</returns>
    private static bool TryCompleteFrame(
        FrameBuilder? frame,
        byte[] header,
        List<(string Type, byte[] Data)> sharedChunks,
        List<ApngFrame> frames
    )
    {
        if (frame is null)
        {
            return true;
        }

        if (frame.Data.Length == 0)
        {
            return false;
        }

        var png = new MemoryStream();
        png.Write(Signature);
        byte[] frameHeader = (byte[])header.Clone();
        BinaryPrimitives.WriteInt32BigEndian(frameHeader, frame.Width);
        BinaryPrimitives.WriteInt32BigEndian(frameHeader.AsSpan(4), frame.Height);
        WriteChunk(png, "IHDR", frameHeader);
        foreach (var (type, data) in sharedChunks)
        {
            WriteChunk(png, type, data);
        }

        WriteChunk(png, "IDAT", frame.Data.ToArray());
        WriteChunk(png, "IEND", []);
        frames.Add(
            new ApngFrame(
                frame.X,
                frame.Y,
                frame.Width,
                frame.Height,
                frame.DelayMilliseconds,
                frame.Dispose,
                frame.Blend,
                png.ToArray()
            )
        );
        return true;
    }

    /// <summary>
    /// 写入一个带 CRC 的 PNG 分块。
    /// </summary>
    /// <param name="output">输出流。</param>
    /// <param name="type">四字符分块类型。</param>
    /// <param name="data">分块数据。</param>
    private static void WriteChunk(Stream output, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, data.Length);
        output.Write(buffer);
        Span<byte> typeBytes = stackalloc byte[4];
        System.Text.Encoding.ASCII.GetBytes(type, typeBytes);
        output.Write(typeBytes);
        output.Write(data);
        uint crc = UpdateCrc(UpdateCrc(0xFFFFFFFF, typeBytes), data) ^ 0xFFFFFFFF;
        BinaryPrimitives.WriteUInt32BigEndian(buffer, crc);
        output.Write(buffer);
    }

    /// <summary>
    /// 用数据更新 CRC-32 中间值。
    /// </summary>
    /// <param name="crc">当前中间值。</param>
    /// <param name="data">数据。</param>
    /// <returns>新的中间值。</returns>
    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte value in data)
        {
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    /// <summary>
    /// 生成 PNG 使用的 CRC-32 查找表。
    /// </summary>
    /// <returns>查找表。</returns>
    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < table.Length; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }

    /// <summary>
    /// 解析过程中正在收集数据的帧。
    /// </summary>
    private sealed class FrameBuilder
    {
        /// <summary>
        /// 帧区域左边距。
        /// </summary>
        public int X { get; init; }

        /// <summary>
        /// 帧区域上边距。
        /// </summary>
        public int Y { get; init; }

        /// <summary>
        /// 帧区域宽度。
        /// </summary>
        public int Width { get; init; }

        /// <summary>
        /// 帧区域高度。
        /// </summary>
        public int Height { get; init; }

        /// <summary>
        /// 帧显示时长（毫秒）。
        /// </summary>
        public int DelayMilliseconds { get; init; }

        /// <summary>
        /// 帧显示结束后的处理方式。
        /// </summary>
        public ApngDisposeOp Dispose { get; init; }

        /// <summary>
        /// 帧的混合方式。
        /// </summary>
        public ApngBlendOp Blend { get; init; }

        /// <summary>
        /// 是否使用默认图像（IDAT）作为本帧数据。
        /// </summary>
        public bool UsesImageData { get; set; }

        /// <summary>
        /// 已收集的压缩图像数据。
        /// </summary>
        public MemoryStream Data { get; } = new();
    }
}
