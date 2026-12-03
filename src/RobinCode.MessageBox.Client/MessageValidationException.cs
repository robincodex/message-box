namespace RobinCode.MessageBox.Client;

/// <summary>
/// 表示请求违反消息协议约束。
/// </summary>
public sealed class MessageValidationException : Exception
{
    /// <summary>
    /// 使用稳定的协议错误码和说明初始化校验异常。
    /// </summary>
    /// <param name="code">稳定且可供程序判断的错误码。</param>
    /// <param name="message">面向调用者的校验说明。</param>
    public MessageValidationException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    /// <summary>
    /// 获取稳定且可供程序判断的错误码。
    /// </summary>
    public string Code { get; }
}
