namespace RobinCode.MessageBox.Client;

/// <summary>
/// 表示消息站拒绝了请求或返回了无法识别的响应。
/// </summary>
public class MessageBoxApiException : Exception
{
    /// <summary>
    /// 使用状态码、错误码和说明初始化异常。
    /// </summary>
    /// <param name="statusCode">HTTP 状态码。</param>
    /// <param name="code">消息站返回的稳定错误码，例如 channel_not_found。</param>
    /// <param name="message">错误说明。</param>
    public MessageBoxApiException(int statusCode, string code, string message)
        : base(message)
    {
        StatusCode = statusCode;
        Code = code;
    }

    /// <summary>
    /// 获取 HTTP 状态码。
    /// </summary>
    public int StatusCode { get; }

    /// <summary>
    /// 获取消息站返回的稳定错误码；没有错误码时为 unauthorized、request_failed 或 invalid_response。
    /// </summary>
    public string Code { get; }
}

/// <summary>
/// 表示更新时预期修订号与消息站上的当前修订号不一致（HTTP 409 revision_conflict）。
/// </summary>
/// <param name="message">错误说明。</param>
/// <param name="currentRevision">消息站上的当前修订号；响应未提供时为空。</param>
public sealed class MessageBoxRevisionConflictException(string message, long? currentRevision)
    : MessageBoxApiException(409, "revision_conflict", message)
{
    /// <summary>
    /// 获取消息站上的当前修订号；响应未提供时为空。
    /// </summary>
    public long? CurrentRevision { get; } = currentRevision;
}
