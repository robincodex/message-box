using System.Security.Cryptography;
using MessageBox.Core.Validation;
using RobinCode.MessageBox.Client;

namespace MessageBox.Core.Storage;

/// <summary>
/// 表示经过格式和大小校验的消息站 logo。
/// </summary>
public sealed class StationLogo
{
    /// <summary>
    /// 获取 logo 允许的最大字节数。
    /// </summary>
    public const int MaximumBytes = 512 * 1024;

    /// <summary>
    /// 获取 logo 原始字节。
    /// </summary>
    public byte[] Data { get; }

    /// <summary>
    /// 获取根据文件头识别的 MIME 类型。
    /// </summary>
    public string ContentType { get; }

    /// <summary>
    /// 获取 logo 内容的小写十六进制 SHA1，客户端据此判断是否需要重新下载。
    /// </summary>
    public string Sha1 { get; }

    /// <summary>
    /// 保存已校验的 logo 字段。
    /// </summary>
    /// <param name="data">logo 原始字节。</param>
    /// <param name="contentType">MIME 类型。</param>
    /// <param name="sha1">内容摘要。</param>
    private StationLogo(byte[] data, string contentType, string sha1)
    {
        Data = data;
        ContentType = contentType;
        Sha1 = sha1;
    }

    /// <summary>
    /// 校验 logo 为不超过 512 KiB 的 PNG 或 JPEG，并计算内容摘要。
    /// </summary>
    /// <param name="data">上传的原始字节。</param>
    /// <returns>可保存和下发的 logo。</returns>
    /// <exception cref="MessageValidationException">内容为空、过大或格式不受支持时抛出。</exception>
    public static StationLogo Create(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length == 0 || data.Length > MaximumBytes)
        {
            throw new MessageValidationException(
                "invalid_logo_size",
                "logo 必须为 1 字节至 512 KiB。"
            );
        }

        string contentType =
            data.AsSpan()
                .StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])
                ? "image/png"
            : data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
            : throw new MessageValidationException(
                "invalid_logo_format",
                "logo 仅支持 PNG 或 JPEG 图片。"
            );
        // SHA1 仅作内容版本标识，不用于安全校验。
#pragma warning disable CA5350
        string sha1 = Convert.ToHexStringLower(SHA1.HashData(data));
#pragma warning restore CA5350
        return new StationLogo(data, contentType, sha1);
    }
}
