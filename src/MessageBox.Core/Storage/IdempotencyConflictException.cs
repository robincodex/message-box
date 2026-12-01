namespace MessageBox.Core.Storage;

/// <summary>
/// 表示同一幂等键被用于不同的发送请求。
/// </summary>
public sealed class IdempotencyConflictException : Exception
{
    /// <summary>
    /// 初始化内容与原请求不一致时的幂等冲突异常。
    /// </summary>
    public IdempotencyConflictException()
        : base("同一幂等键不能用于内容不同的请求。") { }
}
