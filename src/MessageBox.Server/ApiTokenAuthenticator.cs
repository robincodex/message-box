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
        string? suppliedToken = GetBearerToken(context);
        return suppliedToken is not null
            && HasMatchingToken(
                Encoding.UTF8.GetBytes(expectedToken),
                Encoding.UTF8.GetBytes(suppliedToken)
            );
    }

    /// <summary>
    /// 校验管理端请求头中的静态管理员令牌。
    /// </summary>
    /// <param name="context">当前 HTTP 请求上下文。</param>
    /// <param name="expectedToken">服务端配置的管理员令牌。</param>
    /// <returns>仅当请求头完整匹配时返回 true。</returns>
    public static bool IsAdminAuthorized(HttpContext context, string expectedToken)
    {
        string suppliedToken = context.Request.Headers["X-Admin-Token"].ToString();
        return HasMatchingToken(
            Encoding.UTF8.GetBytes(expectedToken),
            Encoding.UTF8.GetBytes(suppliedToken)
        );
    }

    /// <summary>
    /// 从 Authorization 标头解析单个 Bearer 令牌。
    /// </summary>
    /// <param name="context">当前 HTTP 请求上下文。</param>
    /// <returns>Bearer 令牌；请求格式不符时返回 null。</returns>
    public static string? GetBearerToken(HttpContext context)
    {
        string authorization = context.Request.Headers.Authorization.ToString();
        const string prefix = "Bearer ";
        if (!authorization.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string token = authorization[prefix.Length..].Trim();
        return token.Length == 0 ? null : token;
    }

    /// <summary>
    /// 以固定时间比较等长令牌字节。
    /// </summary>
    /// <param name="expected">预期令牌字节。</param>
    /// <param name="supplied">实际令牌字节。</param>
    /// <returns>令牌完全匹配时返回 true。</returns>
    private static bool HasMatchingToken(byte[] expected, byte[] supplied) =>
        supplied.Length == expected.Length
        && CryptographicOperations.FixedTimeEquals(supplied, expected);
}
