using System.Runtime.InteropServices;

namespace MessageBox.Desktop;

/// <summary>
/// 提供中英文界面文本；语言在启动时确定，切换后重启生效。
/// </summary>
internal static partial class L
{
    /// <summary>
    /// 获取当前是否使用英文界面。
    /// </summary>
    public static bool IsEnglish { get; private set; }

    /// <summary>
    /// 根据偏好确定界面语言；跟随系统时读取 Windows 界面语言，因为程序启用了固定区域性。
    /// </summary>
    /// <param name="language">偏好中的语言：system、zh 或 en。</param>
    public static void Initialize(string language) =>
        IsEnglish = language switch
        {
            "en" => true,
            "zh" => false,
            // 主语言标识 0x04 表示中文。
            _ => (GetUserDefaultUILanguage() & 0x3FF) != 0x04,
        };

    /// <summary>
    /// 按当前语言选择文本。
    /// </summary>
    /// <param name="zh">中文文本。</param>
    /// <param name="en">英文文本。</param>
    /// <returns>当前语言的文本。</returns>
    public static string T(string zh, string en) => IsEnglish ? en : zh;

    /// <summary>
    /// 读取当前用户的 Windows 界面语言标识。
    /// </summary>
    /// <returns>语言标识，低 10 位为主语言。</returns>
    [LibraryImport("kernel32.dll")]
    private static partial ushort GetUserDefaultUILanguage();
}
