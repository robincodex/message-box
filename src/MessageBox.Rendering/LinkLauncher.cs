using System.Diagnostics;
using RobinCode.MessageBox.Client.Cards;

namespace MessageBox.Rendering;

/// <summary>
/// 使用系统默认浏览器打开消息中的链接，只允许 http 和 https 地址。
/// </summary>
public static class LinkLauncher
{
    /// <summary>
    /// 尝试打开链接；地址不是 http/https 或启动失败时返回 false。
    /// </summary>
    /// <param name="url">待打开的地址。</param>
    /// <returns>成功交给系统打开时返回 true。</returns>
    public static bool TryOpen(string? url)
    {
        if (!CardParser.IsWebUrl(url))
        {
            return false;
        }

        try
        {
            using var process = Process.Start(
                new ProcessStartInfo(new Uri(url!).AbsoluteUri) { UseShellExecute = true }
            );
            return true;
        }
        catch (Exception exception)
            when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
