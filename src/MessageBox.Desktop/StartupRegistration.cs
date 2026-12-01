using System.Runtime.Versioning;
using Microsoft.Win32;

namespace MessageBox.Desktop;

/// <summary>
/// 通过当前用户的 Run 注册表项管理开机启动，不需要管理员权限。
/// </summary>
[SupportedOSPlatform("windows")]
internal static class StartupRegistration
{
    /// <summary>
    /// 获取 Run 注册表项路径。
    /// </summary>
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>
    /// 获取注册表中的值名称。
    /// </summary>
    private const string ValueName = "MessageBox";

    /// <summary>
    /// 获取开机启动时附加的命令行参数，用于区分手动启动。
    /// </summary>
    public const string BackgroundArgument = "--background";

    /// <summary>
    /// 写入或删除开机启动项；写入时指向当前可执行文件。
    /// </summary>
    /// <param name="enabled">是否开机启动。</param>
    public static void Apply(bool enabled)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true)
            ?? throw new InvalidOperationException("无法打开开机启动注册表项。");
        if (enabled)
        {
            string path = Environment.ProcessPath
                ?? throw new InvalidOperationException("无法确定程序路径。");
            key.SetValue(ValueName, $"\"{path}\" {BackgroundArgument}");
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
