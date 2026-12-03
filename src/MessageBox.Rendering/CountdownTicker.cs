using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using RobinCode.MessageBox.Client.Cards;

namespace MessageBox.Rendering;

/// <summary>
/// 用一个共享的每秒计时器刷新所有倒计时文字，只弱引用文字元素以免延长其生命周期。
/// </summary>
internal static class CountdownTicker
{
    /// <summary>
    /// 正在显示的倒计时。
    /// </summary>
    private static readonly List<(WeakReference<TextBlock> Text, CountdownModule Module)> Entries =
    [];

    /// <summary>
    /// 共享计时器，首次创建倒计时时在界面线程上启动。
    /// </summary>
    private static DispatcherTimer? _timer;

    /// <summary>
    /// 创建倒计时文字并登记刷新。
    /// </summary>
    /// <param name="module">倒计时模块。</param>
    /// <returns>倒计时元素。</returns>
    public static UIElement Create(CountdownModule module)
    {
        var text = new TextBlock()
            .Text(Format(module, DateTimeOffset.Now))
            .ThemedFontSize(metrics => metrics.FontSize + 6)
            .SemiBold();
        Entries.Add((new WeakReference<TextBlock>(text), module));
        if (_timer is null)
        {
            _timer = new DispatcherTimer(TimeSpan.FromSeconds(1));
            _timer.Tick += Tick;
            _timer.Start();
        }

        return new StackPanel()
            .Vertical()
            .Spacing(2)
            .Children(
                text,
                MessageRenderer.MutedText(
                    $"截止 {module.EndTime.ToLocalTime():yyyy-MM-dd HH:mm:ss}"
                )
            );
    }

    /// <summary>
    /// 生成倒计时显示文字。
    /// </summary>
    /// <param name="module">倒计时模块。</param>
    /// <param name="now">当前时间。</param>
    /// <returns>显示文字。</returns>
    internal static string Format(CountdownModule module, DateTimeOffset now)
    {
        if (module.StartTime is DateTimeOffset start && now < start)
        {
            return $"未开始，距开始 {FormatSpan(start - now, "hour")}";
        }

        var remaining = module.EndTime - now;
        return remaining <= TimeSpan.Zero ? "已结束" : $"剩余 {FormatSpan(remaining, module.Mode)}";
    }

    /// <summary>
    /// 按显示方式格式化时间间隔。
    /// </summary>
    /// <param name="span">时间间隔。</param>
    /// <param name="mode">day 显示天数，其他方式显示总小时数。</param>
    /// <returns>格式化文字。</returns>
    private static string FormatSpan(TimeSpan span, string mode) =>
        mode == "day"
            ? $"{span.Days} 天 {span.Hours:00}:{span.Minutes:00}:{span.Seconds:00}"
            : $"{(long)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";

    /// <summary>
    /// 刷新仍存活的倒计时并清理已回收的条目。
    /// </summary>
    private static void Tick()
    {
        var now = DateTimeOffset.Now;
        Entries.RemoveAll(entry =>
        {
            if (!entry.Text.TryGetTarget(out var text))
            {
                return true;
            }

            text.Text = Format(entry.Module, now);
            return false;
        });
    }
}
