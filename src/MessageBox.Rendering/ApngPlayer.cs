using Aprillz.MewUI;

namespace MessageBox.Rendering;

/// <summary>
/// 用一个共享的界面线程计时器推进所有正在播放的 APNG 动画；没有动画时停止计时器。
/// </summary>
internal static class ApngPlayer
{
    /// <summary>
    /// 计时器间隔，足以表现常见的 60 帧以下动画。
    /// </summary>
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(15);

    /// <summary>
    /// 正在播放的动画。
    /// </summary>
    private static readonly List<ApngImageSource> Active = [];

    /// <summary>
    /// 共享计时器，首次登记时在界面线程上创建。
    /// </summary>
    private static DispatcherTimer? _timer;

    /// <summary>
    /// 界面线程的同步上下文，用于把非界面线程上的登记转回界面线程。
    /// </summary>
    private static SynchronizationContext? _ui;

    /// <summary>
    /// 登记需要播放的动画；可以在任意线程调用。
    /// </summary>
    /// <param name="source">动画图片源。</param>
    public static void Register(ApngImageSource source)
    {
        if (_timer is not null && SynchronizationContext.Current == _ui)
        {
            Add(source);
            return;
        }

        if (_timer is null && SynchronizationContext.Current is { } current)
        {
            _ui = current;
            Add(source);
            return;
        }

        _ui?.Post(static state => Add((ApngImageSource)state!), source);
    }

    /// <summary>
    /// 在界面线程上加入播放列表并确保计时器运行。
    /// </summary>
    /// <param name="source">动画图片源。</param>
    private static void Add(ApngImageSource source)
    {
        if (!Active.Contains(source))
        {
            Active.Add(source);
        }

        if (_timer is null)
        {
            _timer = new DispatcherTimer(Interval);
            _timer.Tick += Tick;
        }

        if (!_timer.IsEnabled)
        {
            _timer.Start();
        }
    }

    /// <summary>
    /// 推进各动画，移除已无订阅者或已播放完毕的动画。
    /// </summary>
    private static void Tick()
    {
        long now = Environment.TickCount64;
        for (int i = Active.Count - 1; i >= 0; i--)
        {
            if (!Active[i].Advance(now))
            {
                Active.RemoveAt(i);
            }
        }

        if (Active.Count == 0)
        {
            _timer?.Stop();
        }
    }
}
