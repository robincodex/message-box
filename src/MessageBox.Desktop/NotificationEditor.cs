using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using MessageBox.Core.Client;
using MessageBox.Core.Protocol;
using MessageBox.Core.Validation;
using MessageBox.Rendering;
using RobinCode.MessageBox.Client;

namespace MessageBox.Desktop;

/// <summary>
/// 编辑一个频道的系统通知开关与通知标签。
/// </summary>
internal sealed class NotificationEditor
{
    /// <summary>
    /// 获取当前选中的通知标签。
    /// </summary>
    private readonly HashSet<string> _tags = new(StringComparer.Ordinal);

    /// <summary>
    /// 获取标签复选框容器。
    /// </summary>
    private readonly WrapPanel _tagPanel = new();

    /// <summary>
    /// 获取是否开启系统通知。
    /// </summary>
    public ObservableValue<bool> Enabled { get; } = new(false);

    /// <summary>
    /// 获取当前选中的通知标签。
    /// </summary>
    public IReadOnlyCollection<string> Tags => _tags;

    /// <summary>
    /// 获取编辑器视图。
    /// </summary>
    public FrameworkElement View { get; }

    /// <summary>
    /// 构建开关和标签区域；标签区域仅在开启通知时可编辑。
    /// </summary>
    public NotificationEditor()
    {
        View = new StackPanel()
            .Vertical()
            .Spacing(6)
            .Children(
                new CheckBox()
                    .Content(L.T("系统通知", "System notifications"))
                    .BindIsChecked(Enabled),
                new TextBlock()
                    .Text(
                        L.T(
                            "仅通知此频道中匹配以下标签的新消息：",
                            "Notify for new messages in this channel with these tags:"
                        )
                    )
                    .TextWrapping(TextWrapping.Wrap)
                    .ThemedFontSize(ThemeFontSize.Small),
                _tagPanel.Bind(UIElement.IsEnabledProperty, Enabled, (bool value) => value)
            );
    }

    /// <summary>
    /// 按频道目录重建标签选项：频道授权标签加“未分类”（若订阅包含）。
    /// </summary>
    /// <param name="info">订阅授权目录。</param>
    /// <param name="channel">正在编辑通知的频道。</param>
    /// <param name="settings">频道的已保存设置；为空时通知关闭且默认全选标签。</param>
    public void Load(
        SubscriptionInfo info,
        SubscriptionChannel channel,
        ChannelNotificationSettings? settings
    )
    {
        var options = info.GetChannelTags(channel).Select(tag => (tag.Id, tag.Name)).ToList();
        if (info.IncludesUncategorized)
            options.Add((MessageLimits.UncategorizedTagId, L.T("未分类", "Uncategorized")));
        Enabled.Value = settings?.Enabled ?? false;
        _tags.Clear();
        _tags.UnionWith(
            options
                .Select(option => option.Id)
                .Where(id => settings is null || settings.Tags.Contains(id))
        );
        _tagPanel.Clear();
        foreach ((string id, string name) in options)
        {
            _tagPanel.Add(
                new CheckBox()
                    .Content(name)
                    .IsChecked(_tags.Contains(id))
                    .Margin(0, 0, 12, 4)
                    .OnCheckedChanged(value =>
                    {
                        if (value)
                            _tags.Add(id);
                        else
                            _tags.Remove(id);
                    })
            );
        }
    }
}
