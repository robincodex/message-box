using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using MessageBox.Core.Protocol;
using MessageBox.Core.Validation;
using MessageBox.Rendering;
using RobinCode.MessageBox.Client;

namespace MessageBox.Desktop;

/// <summary>
/// 编辑订阅的系统通知开关与通知标签，供添加订阅和通知设置对话框复用。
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
                        L.T("仅通知以下标签的实时消息：", "Notify live messages with these tags:")
                    )
                    .ThemedFontSize(ThemeFontSize.Small),
                _tagPanel.Bind(UIElement.IsEnabledProperty, Enabled, (bool value) => value)
            );
    }

    /// <summary>
    /// 按订阅目录重建标签选项：订阅标签加“未分类”（若订阅包含）。
    /// </summary>
    /// <param name="info">订阅授权目录。</param>
    /// <param name="enabled">是否开启通知。</param>
    /// <param name="tags">已选择的标签；为空时默认全选。</param>
    public void Load(SubscriptionInfo info, bool enabled, IReadOnlySet<string>? tags)
    {
        var options = info.Tags.Select(tag => (tag.Id, tag.Name)).ToList();
        if (info.IncludesUncategorized)
            options.Add((MessageLimits.UncategorizedTagId, L.T("未分类", "Uncategorized")));
        Enabled.Value = enabled;
        _tags.Clear();
        _tags.UnionWith(
            options.Select(option => option.Id).Where(id => tags is null || tags.Contains(id))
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
