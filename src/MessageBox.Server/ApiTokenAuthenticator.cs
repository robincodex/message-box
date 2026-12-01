using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace MessageBox.Server;

/// <summary>
/// 使用消息站配置的 API 令牌校验 Bearer 身份凭据。
/// </summary>
public static class ApiTokenAuthenticator
{
    /// <summary>
    /// 校验 HTTP Authorization 标头，避免普通字符串比较提前泄露令牌匹配位置。
    /// </summary>
    /// <param name="context">当前 HTTP 请求上下文。</param>
    /// <param name="expectedToken">服务端配置的 API 令牌。</param>
    /// <returns>仅当请求携带完全匹配的 Bearer 令牌时返回 true。</returns>
    public static bool IsAuthorized(HttpContext context, string expectedToken)
    {
        string authorization = context.Request.Headers.Authorization.ToString();
        const string prefix = "Bearer ";
        if (!authorization.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        byte[] expected = Encoding.UTF8.GetBytes(expectedToken);
        byte[] supplied = Encoding.UTF8.GetBytes(authorization[prefix.Length..]);
        return supplied.Length == expected.Length
            && CryptographicOperations.FixedTimeEquals(supplied, expected);
    }
}
