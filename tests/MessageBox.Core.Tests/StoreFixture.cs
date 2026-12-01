using MessageBox.Core.Storage;

namespace MessageBox.Core.Tests;

/// <summary>
/// 为单项存储测试提供隔离的文件数据库和可控 UTC 时钟。
/// </summary>
internal sealed class StoreFixture : IDisposable
{
    /// <summary>
    /// 获取由当前夹具独占的临时目录。
    /// </summary>
    private readonly string _directoryPath;

    /// <summary>
    /// 创建唯一的临时数据库，并初始化生产环境使用的结构。
    /// </summary>
    public StoreFixture()
    {
        _directoryPath = Path.Combine(
            Path.GetTempPath(),
            "message-box-tests",
            Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(_directoryPath);
        DatabasePath = Path.Combine(_directoryPath, "messages.db");
        Clock = new AdjustableTimeProvider(DateTimeOffset.UnixEpoch);
        Store = new MessageStore(DatabasePath, Clock);
    }

    /// <summary>
    /// 获取临时数据库路径。
    /// </summary>
    public string DatabasePath { get; }

    /// <summary>
    /// 获取传递给生产存储的可控时钟。
    /// </summary>
    public AdjustableTimeProvider Clock { get; }

    /// <summary>
    /// 获取当前测试使用的生产消息存储。
    /// </summary>
    public MessageStore Store { get; }

    /// <summary>
    /// 删除当前测试独占的数据库目录。
    /// </summary>
    public void Dispose()
    {
        if (Directory.Exists(_directoryPath))
        {
            Directory.Delete(_directoryPath, recursive: true);
        }
    }
}

/// <summary>
/// 为过期时间测试提供可手动推进的 UTC 时钟。
/// </summary>
internal sealed class AdjustableTimeProvider : TimeProvider
{
    /// <summary>
    /// 将时钟初始化为指定的 UTC 时间。
    /// </summary>
    /// <param name="currentTime">存储开始使用的初始时间。</param>
    public AdjustableTimeProvider(DateTimeOffset currentTime)
    {
        CurrentTime = currentTime;
    }

    /// <summary>
    /// 获取提供给生产代码的当前时间。
    /// </summary>
    public DateTimeOffset CurrentTime { get; private set; }

    /// <summary>
    /// 返回当前可控的 UTC 时间。
    /// </summary>
    /// <returns>当前模拟时间。</returns>
    public override DateTimeOffset GetUtcNow() => CurrentTime;

    /// <summary>
    /// 将时钟向前推进非负时长。
    /// </summary>
    /// <param name="duration">要推进的时长。</param>
    public void Advance(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration));
        }

        CurrentTime = CurrentTime.Add(duration);
    }
}
