using System.Runtime.Versioning;
using Aprillz.MewUI;
using MessageBox.Previewer;

[assembly: SupportedOSPlatform("windows")]

if (!OperatingSystem.IsWindows())
{
    throw new PlatformNotSupportedException("消息格式预览器仅支持 Windows。");
}

Application
    .Create()
    .UseWin32()
    .UseDirect2D()
    .UseTheme(ThemeVariant.Dark)
    .BuildMainWindow(() => new PreviewerWindow())
    .Run();
