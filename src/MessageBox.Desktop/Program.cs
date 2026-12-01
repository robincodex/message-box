using System.Runtime.Versioning;
using Aprillz.MewUI;
using MessageBox.Core.Client;
using MessageBox.Desktop;

[assembly: SupportedOSPlatform("windows")]

if (!OperatingSystem.IsWindows())
{
    throw new PlatformNotSupportedException("当前桌面客户端仅支持 Windows。");
}

const string ActivationName = @"Local\MessageBox.Desktop.Activate";
using var instance = new Mutex(true, @"Local\MessageBox.Desktop", out bool created);
if (!created)
{
    // 已有实例在运行：通知它显示主界面后退出。
    if (EventWaitHandle.TryOpenExisting(ActivationName, out EventWaitHandle? existing))
    {
        using (existing)
            existing.Set();
    }
    return;
}

using var activation = new EventWaitHandle(false, EventResetMode.AutoReset, ActivationName);
var state = new DesktopState();
try
{
    ClientSettings settings = state.Settings;
    L.Initialize(settings.Language);
    bool startHidden =
        args.Contains(StartupRegistration.BackgroundArgument) && !settings.ShowWindowOnStartup;
    double size = settings.FontSize;
    Application
        .Create()
        .UseWin32()
        .UseDirect2D()
        .UseTheme(SettingsWindow.ThemeVariantOf(settings.Theme))
        .UseMetrics(
            ThemeMetrics.Default with
            {
                FontFamily = settings.FontFamily,
                FontSize = size,
                FontSizeSmall = size - 1,
                FontSizeMedium = size + 2,
                FontSizeLarge = size + 4,
                FontSizeExtraLarge = size + 8,
            }
        )
        .BuildMainWindow(() => new MainWindow(state, startHidden, activation))
        .Run();
}
finally
{
    instance.ReleaseMutex();
    await state.DisposeAsync().ConfigureAwait(false);
}
