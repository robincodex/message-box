using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MessageBox.Desktop;

/// <summary>
/// 通过 GDI 枚举本机已安装的字体族名称。
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class SystemFonts
{
    /// <summary>
    /// GDI 中表示枚举所有字符集的常量。
    /// </summary>
    private const byte DefaultCharset = 1;

    /// <summary>
    /// 枚举本机字体族名称，去掉竖排字体（@ 开头）并去重排序。
    /// </summary>
    /// <returns>字体族名称；枚举失败时返回空列表。</returns>
    public static IReadOnlyList<string> Enumerate()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        nint dc = GetDC(0);
        if (dc == 0)
            return [];
        GCHandle handle = GCHandle.Alloc(names);
        try
        {
            var filter = new LogFont { CharSet = DefaultCharset };
            EnumFontFamiliesExW(dc, ref filter, &Collect, GCHandle.ToIntPtr(handle), 0);
        }
        finally
        {
            handle.Free();
            _ = ReleaseDC(0, dc);
        }
        return [.. names.Order(StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>
    /// 收集一个枚举到的字体族名称。
    /// </summary>
    /// <param name="font">字体描述。</param>
    /// <param name="metric">字体度量（未使用）。</param>
    /// <param name="type">字体类型（未使用）。</param>
    /// <param name="state">保存名称集合的句柄。</param>
    /// <returns>非零表示继续枚举。</returns>
    [UnmanagedCallersOnly]
    private static int Collect(LogFont* font, void* metric, uint type, nint state)
    {
        string name = new(font->FaceName);
        if (name.Length > 0 && name[0] != '@')
            ((HashSet<string>)GCHandle.FromIntPtr(state).Target!).Add(name);
        return 1;
    }

    /// <summary>
    /// 获取屏幕设备上下文。
    /// </summary>
    /// <param name="window">窗口句柄，0 表示整个屏幕。</param>
    /// <returns>设备上下文句柄。</returns>
    [LibraryImport("user32.dll")]
    private static partial nint GetDC(nint window);

    /// <summary>
    /// 释放设备上下文。
    /// </summary>
    /// <param name="window">窗口句柄。</param>
    /// <param name="dc">设备上下文句柄。</param>
    /// <returns>非零表示成功。</returns>
    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(nint window, nint dc);

    /// <summary>
    /// 枚举与筛选条件匹配的字体。
    /// </summary>
    /// <param name="dc">设备上下文句柄。</param>
    /// <param name="filter">筛选条件。</param>
    /// <param name="callback">每个字体的回调。</param>
    /// <param name="state">传给回调的状态。</param>
    /// <param name="flags">保留参数，必须为 0。</param>
    /// <returns>最后一次回调的返回值。</returns>
    [LibraryImport("gdi32.dll")]
    private static partial int EnumFontFamiliesExW(
        nint dc,
        ref LogFont filter,
        delegate* unmanaged<LogFont*, void*, uint, nint, int> callback,
        nint state,
        uint flags
    );

    /// <summary>
    /// GDI 的 LOGFONTW 结构。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct LogFont
    {
        /// <summary>字符高度。</summary>
        public int Height;

        /// <summary>平均字符宽度。</summary>
        public int Width;

        /// <summary>行倾斜角度。</summary>
        public int Escapement;

        /// <summary>字符倾斜角度。</summary>
        public int Orientation;

        /// <summary>字重。</summary>
        public int Weight;

        /// <summary>是否斜体。</summary>
        public byte Italic;

        /// <summary>是否下划线。</summary>
        public byte Underline;

        /// <summary>是否删除线。</summary>
        public byte StrikeOut;

        /// <summary>字符集。</summary>
        public byte CharSet;

        /// <summary>输出精度。</summary>
        public byte OutPrecision;

        /// <summary>裁剪精度。</summary>
        public byte ClipPrecision;

        /// <summary>输出质量。</summary>
        public byte Quality;

        /// <summary>字距与字族。</summary>
        public byte PitchAndFamily;

        /// <summary>以 null 结尾的字体名称。</summary>
        public fixed char FaceName[32];
    }
}
