using System.Runtime.Versioning;
using Aprillz.MewUI;
using MessageBox.Desktop;

[assembly: SupportedOSPlatform("windows")]

if (!OperatingSystem.IsWindows())
{
    throw new PlatformNotSupportedException("当前桌面客户端仅支持 Windows。");
}

using var instance = new Mutex(true, @"Local\MessageBox.Desktop", out bool created);
if (!created)
{
    return;
}

var state = new DesktopState();
try
{
    Application
        .Create()
        .UseWin32()
        .UseDirect2D()
        .UseTheme(ThemeVariant.System)
        .BuildMainWindow(() => new MainWindow(state))
        .Run();
}
finally
{
    instance.ReleaseMutex();
    await state.DisposeAsync().ConfigureAwait(false);
}
