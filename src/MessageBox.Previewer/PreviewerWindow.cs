using System.Runtime.Versioning;
using System.Text;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using MessageBox.Core.Client;
using MessageBox.Core.Protocol;
using MessageBox.Core.Samples;
using MessageBox.Core.Validation;
using MessageBox.Rendering;
using RobinCode.MessageBox.Client;
using RobinCode.MessageBox.Client.Cards;

namespace MessageBox.Previewer;

/// <summary>
/// 左侧编辑消息正文、右侧实时预览，并可把正文直接发送到消息站的格式预览器窗口。
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class PreviewerWindow : Window
{
    /// <summary>
    /// 顶部工具栏高度。
    /// </summary>
    private const double BarHeight = 48;

    /// <summary>
    /// 格式下拉框中按顺序列出的内容格式。
    /// </summary>
    private static readonly string[] Formats =
    [
        MessageContentTypes.Markdown,
        MessageContentTypes.Card,
    ];

    /// <summary>
    /// 获取共享的远程图片加载器，窗口关闭时释放。
    /// </summary>
    private readonly RemoteImageLoader _images = new();

    /// <summary>
    /// 获取与桌面客户端一致的消息渲染器。
    /// </summary>
    private readonly MessageRenderer _renderer;

    /// <summary>
    /// 获取编辑停止输入后才重新渲染的防抖计时器。
    /// </summary>
    private readonly DispatcherTimer _debounce = new(TimeSpan.FromMilliseconds(350));

    /// <summary>
    /// 获取内置示例模板；倒计时类示例按启动时间生成。
    /// </summary>
    private readonly IReadOnlyList<MessageSample> _samples = MessageSamples.Create(
        DateTimeOffset.Now
    );

    /// <summary>
    /// 获取正在编辑的消息正文。
    /// </summary>
    private readonly ObservableValue<string> _source = new("");

    /// <summary>
    /// 获取当前选择的内容格式在 <see cref="Formats"/> 中的序号。
    /// </summary>
    private readonly ObservableValue<int> _formatIndex = new(0);

    /// <summary>
    /// 获取预览区上方的校验结果。
    /// </summary>
    private readonly ObservableValue<string> _previewStatus = new("");

    /// <summary>
    /// 获取消息站根地址。
    /// </summary>
    private readonly ObservableValue<string> _address = new("http://localhost:5278");

    /// <summary>
    /// 获取发送凭据令牌。
    /// </summary>
    private readonly ObservableValue<string> _token = new("");

    /// <summary>
    /// 获取目标频道标识。
    /// </summary>
    private readonly ObservableValue<string> _channel = new("general");

    /// <summary>
    /// 获取逗号分隔的标签标识。
    /// </summary>
    private readonly ObservableValue<string> _tags = new("");

    /// <summary>
    /// 获取最近一次发送的结果说明。
    /// </summary>
    private readonly ObservableValue<string> _sendStatus = new("填写 API 密钥后可直接发送到消息站");

    /// <summary>
    /// 获取是否正在发送，发送期间禁用按钮。
    /// </summary>
    private readonly ObservableValue<bool> _sending = new(false);

    /// <summary>
    /// 获取是否存在可供更新或删除的最近发送消息。
    /// </summary>
    private readonly ObservableValue<bool> _hasRecentMessage = new(false);

    /// <summary>
    /// 获取最近一次发送消息的稳定标识。
    /// </summary>
    private string? _lastMessageId;

    /// <summary>
    /// 获取最近一次发送消息的修订号。
    /// </summary>
    private long _lastMessageRevision;

    /// <summary>
    /// 获取主题按钮显示的当前主题模式。
    /// </summary>
    private readonly ObservableValue<string> _themeLabel = new("主题：深色");

    /// <summary>
    /// 获取承载渲染结果的容器。
    /// </summary>
    private Border _preview = null!;

    /// <summary>
    /// 获取预览校验状态文字，校验失败时显示为错误色。
    /// </summary>
    private TextBlock _statusText = null!;

    /// <summary>
    /// 标识当前预览是否通过校验，用于切换状态文字颜色。
    /// </summary>
    private bool _previewValid = true;

    /// <summary>
    /// 取消窗口关闭后仍在进行的发送请求。
    /// </summary>
    private readonly CancellationTokenSource _closing = new();

    /// <summary>
    /// 初始化渲染器、防抖计时器与默认模板。
    /// </summary>
    public PreviewerWindow()
    {
        _renderer = new MessageRenderer(_images);
        if (_samples.Count > 0)
        {
            _source.Value = _samples[0].Content.Content;
            _formatIndex.Value = Array.IndexOf(Formats, _samples[0].Content.ContentType);
        }

        _debounce.Tick += () =>
        {
            _debounce.Stop();
            RenderPreview();
        };
        this.Resizable(1280, 800, minWidth: 900, minHeight: 560);
        this.OnLoaded(RenderPreview);
        this.OnClosed(() =>
        {
            _debounce.Stop();
            _closing.Cancel();
            _images.Dispose();
        });
    }

    /// <summary>
    /// 构建编辑区、预览区与发送面板；各区域紧贴，仅以背景深浅和细线区分。
    /// </summary>
    protected override void OnBuild()
    {
        _preview = new Border().Padding(new Thickness(16));
        _statusText = new TextBlock();
        var editor = new MultiLineTextBox()
            .BindText(_source)
            .Wrap(true)
            .FontFamily("Consolas")
            .BorderThickness(0)
            .Placeholder("在此输入 Markdown 文本或卡片 JSON")
            .WithTheme((theme, box) => box.Background(SidebarColor(theme)))
            .OnTextChanged(_ => ScheduleRender());
        var toolbar = Bar(
            new Grid()
                .Columns("auto,140,*,220")
                .Spacing(10)
                .Children(
                    new TextBlock().Text("格式").CenterVertical(),
                    new ComboBox()
                        .Items(Formats)
                        .BindSelectedIndex(_formatIndex)
                        .OnSelectionChanged(_ => ScheduleRender())
                        .Column(1)
                        .CenterVertical(),
                    new ComboBox()
                        .Items(_samples.Select(sample => sample.Name).ToArray())
                        .Placeholder("载入示例模板")
                        .OnSelectionChanged(item => LoadSample(item as string))
                        .Column(3)
                        .CenterVertical()
                )
        );
        var left = new Border()
            .WithTheme(
                (theme, border) =>
                    border
                        .Background(SidebarColor(theme))
                        .BorderBrush(DividerColor(theme))
                        .BorderThickness(new Thickness(0, 0, 1, 0))
            )
            .Child(new DockPanel().Children(toolbar.DockTop(), editor));
        var header = Bar(
            new Grid()
                .Columns("auto,*,auto,auto")
                .Spacing(12)
                .Children(
                    new TextBlock().Text("预览").FontSize(16).Bold().CenterVertical(),
                    _statusText
                        .BindText(_previewStatus)
                        .FontSize(12)
                        .WithTheme((theme, text) => text.Foreground(StatusColor(theme)))
                        .Column(1)
                        .CenterVertical(),
                    new Button()
                        .Content("清除图片缓存")
                        .OnClick(() => _ = ClearImageCacheAsync())
                        .Column(2)
                        .CenterVertical(),
                    new Button()
                        .BindContent(_themeLabel)
                        .OnClick(CycleTheme)
                        .Column(3)
                        .CenterVertical()
                )
        );
        var sendPanel = new Border()
            .Padding(new Thickness(16, 12, 16, 12))
            .WithTheme(
                (theme, border) =>
                    border
                        .Background(SidebarColor(theme))
                        .BorderBrush(DividerColor(theme))
                        .BorderThickness(new Thickness(0, 1, 0, 0))
            )
            .DockBottom()
            .Child(
                new StackPanel()
                    .Vertical()
                    .Spacing(8)
                    .Children(
                        new Grid()
                            .Columns("auto,*,auto,*")
                            .Spacing(8)
                            .Children(
                                new TextBlock().Text("消息站").CenterVertical(),
                                new TextBox().BindText(_address).Column(1),
                                new TextBlock().Text("API 密钥").Column(2).CenterVertical(),
                                new PasswordBox().BindPassword(_token).Column(3)
                            ),
                        new Grid()
                            .Columns("auto,*,auto,*,auto")
                            .Spacing(8)
                            .Children(
                                new TextBlock().Text("频道").CenterVertical(),
                                new TextBox().BindText(_channel).Column(1),
                                new TextBlock().Text("标签").Column(2).CenterVertical(),
                                new TextBox()
                                    .BindText(_tags)
                                    .Placeholder("逗号分隔，可留空")
                                    .Column(3),
                                new Button()
                                    .Content("发送")
                                    .Bind(UIElement.IsEnabledProperty, _sending, value => !value)
                                    .OnClick(Send)
                                    .Column(4)
                            ),
                        MessageRenderer.MutedText("").BindText(_sendStatus),
                        new StackPanel()
                            .Horizontal()
                            .Spacing(8)
                            .Children(
                                new Button()
                                    .Content("更新最近一条")
                                    .Bind(UIElement.IsEnabledProperty, _hasRecentMessage)
                                    .OnClick(UpdateLast),
                                new Button()
                                    .Content("删除最近一条")
                                    .Bind(UIElement.IsEnabledProperty, _hasRecentMessage)
                                    .OnClick(DeleteLast)
                            )
                    )
            );
        var right = new DockPanel().Children(
            header.DockTop(),
            sendPanel,
            new ScrollViewer().NoHorizontalScroll().AutoVerticalScroll().Content(_preview)
        );
        this.Title("消息格式预览器")
            .Content(
                new Border()
                    .WithTheme((theme, border) => border.Background(theme.Palette.WindowBackground))
                    .Child(new Grid().Columns("*,*").Children(left, right.Column(1)))
            );
    }

    /// <summary>
    /// 创建固定高度、底部带分隔线的工具栏。
    /// </summary>
    /// <param name="content">工具栏内容。</param>
    /// <returns>工具栏容器。</returns>
    private static Border Bar(UIElement content) =>
        new Border()
            .Height(BarHeight)
            .Padding(new Thickness(16, 0, 12, 0))
            .WithTheme(
                (theme, border) =>
                    border
                        .BorderBrush(DividerColor(theme))
                        .BorderThickness(new Thickness(0, 0, 0, 1))
            )
            .Child(content);

    /// <summary>
    /// 载入指定名称的示例模板，并同步切换内容格式。
    /// </summary>
    /// <param name="name">模板名称。</param>
    private void LoadSample(string? name)
    {
        MessageSample? sample = _samples.FirstOrDefault(item => item.Name == name);
        if (sample is null)
            return;
        _formatIndex.Value = Array.IndexOf(Formats, sample.Content.ContentType);
        _source.Value = sample.Content.Content;
        ScheduleRender();
    }

    /// <summary>
    /// 重新开始防抖计时，停止输入一段时间后再渲染。
    /// </summary>
    private void ScheduleRender()
    {
        _debounce.Stop();
        _debounce.Start();
    }

    /// <summary>
    /// 校验正文并以桌面客户端相同的渲染器显示预览。
    /// </summary>
    private void RenderPreview()
    {
        if (_preview is null)
            return;
        string contentType = CurrentFormat;
        string content = _source.Value ?? "";
        string? error = Validate(contentType, content);
        _previewValid = error is null;
        int bytes = Encoding.UTF8.GetByteCount(content);
        _previewStatus.Value = error
            ?? $"校验通过 · {bytes:N0} / {MessageLimits.MaximumContentBytes:N0} 字节";
        _statusText.Foreground(StatusColor(Application.Current.Theme));
        _preview.Child(_renderer.Render(contentType, content));
        InvalidateVisual();
    }

    /// <summary>
    /// 清除图片缓存并重新渲染预览，使图片重新下载。
    /// </summary>
    /// <returns>清除并重绘完成的任务。</returns>
    private async Task ClearImageCacheAsync()
    {
        await _images.ClearCacheAsync();
        RenderPreview();
        this.ShowToast("已清除图片缓存");
    }

    /// <summary>
    /// 获取当前选择的内容格式。
    /// </summary>
    private string CurrentFormat =>
        _formatIndex.Value >= 0 && _formatIndex.Value < Formats.Length
            ? Formats[_formatIndex.Value]
            : MessageContentTypes.Markdown;

    /// <summary>
    /// 按消息站相同规则校验格式与大小，不校验频道和标签。
    /// </summary>
    /// <param name="contentType">内容格式。</param>
    /// <param name="content">正文。</param>
    /// <returns>错误说明；通过时为 null。</returns>
    private static string? Validate(string contentType, string content)
    {
        try
        {
            MessageContent.Create(contentType, content, []);
            return null;
        }
        catch (MessageValidationException exception)
        {
            return $"{exception.Code}：{exception.Message}";
        }
    }

    /// <summary>
    /// 按消息站规则校验编辑器中的格式、正文和逗号分隔的标签。
    /// </summary>
    /// <returns>已校验的消息内容。</returns>
    /// <exception cref="MessageValidationException">内容不合法时抛出。</exception>
    private MessageContent CreateContent() =>
        MessageContent.Create(
            CurrentFormat,
            _source.Value ?? "",
            _tags.Value.Split(
                ',',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
            )
        );

    /// <summary>
    /// 使用界面中的地址和发送凭据创建一次性的消息站客户端。
    /// </summary>
    /// <returns>消息站客户端。</returns>
    /// <exception cref="ArgumentException">地址或凭据不合法时抛出。</exception>
    private MessageBoxClient CreateClient() =>
        new(
            new MessageBoxClientOptions
            {
                StationAddress = Uri.TryCreate(
                    _address.Value.Trim(),
                    UriKind.Absolute,
                    out Uri? address
                )
                    ? address
                    : null,
                ApiToken = _token.Value,
            }
        );

    /// <summary>
    /// 先在本地校验，再用发送凭据把当前正文发布到消息站。
    /// </summary>
    private async void Send()
    {
        _sending.Value = true;
        try
        {
            string channelId = _channel.Value.Trim();
            MessageValidator.ValidateIdentifier(channelId, "channelId");
            MessageContent content = CreateContent();
            using MessageBoxClient client = CreateClient();
            PublishMessageResult result = await client.PublishAsync(
                channelId,
                content,
                cancellationToken: _closing.Token
            );
            _lastMessageId = result.Message.Id;
            _lastMessageRevision = result.Message.Revision;
            _hasRecentMessage.Value = true;
            _sendStatus.Value =
                $"已发送：消息 {result.Message.Id}，{result.Message.CreatedAt.ToLocalTime():HH:mm:ss}";
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested) { }
        catch (MessageValidationException exception)
        {
            _sendStatus.Value = $"本地校验失败：{exception.Code}：{exception.Message}";
        }
        catch (MessageBoxApiException exception)
        {
            _sendStatus.Value =
                $"发送失败（{exception.StatusCode}）：{exception.Code}：{exception.Message}";
        }
        catch (Exception exception)
            when (exception
                    is ArgumentException
                        or HttpRequestException
                        or TimeoutException
                        or OperationCanceledException
            )
        {
            _sendStatus.Value = $"发送失败：{exception.Message}";
        }
        finally
        {
            _sending.Value = false;
        }
    }

    /// <summary>
    /// 使用当前编辑器内容更新最近发送的消息，并以修订号避免覆盖并发修改。
    /// </summary>
    private async void UpdateLast()
    {
        if (_sending.Value || _lastMessageId is null)
            return;
        _sending.Value = true;
        try
        {
            MessageContent content = CreateContent();
            using MessageBoxClient client = CreateClient();
            MessageEnvelope updated = await client.UpdateAsync(
                _lastMessageId,
                content,
                _lastMessageRevision,
                _closing.Token
            );
            _lastMessageRevision = updated.Revision;
            _sendStatus.Value = $"已更新：消息 {updated.Id}，修订 {updated.Revision}";
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested) { }
        catch (MessageValidationException exception)
        {
            _sendStatus.Value = $"本地校验失败：{exception.Code}：{exception.Message}";
        }
        catch (MessageBoxApiException exception)
        {
            _sendStatus.Value =
                $"更新失败（{exception.StatusCode}）：{exception.Code}：{exception.Message}";
        }
        catch (Exception exception)
            when (exception
                    is ArgumentException
                        or HttpRequestException
                        or TimeoutException
                        or OperationCanceledException
            )
        {
            _sendStatus.Value = $"更新失败：{exception.Message}";
        }
        finally
        {
            _sending.Value = false;
        }
    }

    /// <summary>
    /// 删除最近发送的消息，成功后禁用后续更新和删除操作。
    /// </summary>
    private async void DeleteLast()
    {
        if (_sending.Value || _lastMessageId is null)
            return;
        _sending.Value = true;
        try
        {
            using MessageBoxClient client = CreateClient();
            await client.DeleteAsync(_lastMessageId, _closing.Token);
            _hasRecentMessage.Value = false;
            _sendStatus.Value = $"已删除：消息 {_lastMessageId}";
            _lastMessageId = null;
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested) { }
        catch (MessageBoxApiException exception)
        {
            _sendStatus.Value =
                $"删除失败（{exception.StatusCode}）：{exception.Code}：{exception.Message}";
        }
        catch (Exception exception)
            when (exception
                    is ArgumentException
                        or HttpRequestException
                        or TimeoutException
                        or OperationCanceledException
            )
        {
            _sendStatus.Value = $"删除失败：{exception.Message}";
        }
        finally
        {
            _sending.Value = false;
        }
    }

    /// <summary>
    /// 按“深色 → 浅色 → 跟随系统”循环切换主题，并刷新预览颜色。
    /// </summary>
    private void CycleTheme()
    {
        (ThemeVariant next, string label) = _themeLabel.Value switch
        {
            "主题：深色" => (ThemeVariant.Light, "主题：浅色"),
            "主题：浅色" => (ThemeVariant.System, "主题：跟随系统"),
            _ => (ThemeVariant.Dark, "主题：深色"),
        };
        Application.Current.SetThemeMode(next);
        _themeLabel.Value = label;
        RenderPreview();
    }

    /// <summary>
    /// 计算校验状态文字颜色：通过时为弱化文字色，失败时为错误色。
    /// </summary>
    /// <param name="theme">当前主题。</param>
    /// <returns>文字颜色。</returns>
    private Color StatusColor(Theme theme) =>
        _previewValid
            ? theme.Palette.WindowText.Lerp(theme.Palette.WindowBackground, 0.4)
            : theme.Palette.Error;

    /// <summary>
    /// 计算编辑区与发送面板背景：比预览区略深。
    /// </summary>
    /// <param name="theme">当前主题。</param>
    /// <returns>背景色。</returns>
    private static Color SidebarColor(Theme theme) =>
        theme.Palette.WindowBackground.Lerp(Color.Black, theme.IsDark ? 0.22 : 0.035);

    /// <summary>
    /// 计算区域之间的细分隔线颜色。
    /// </summary>
    /// <param name="theme">当前主题。</param>
    /// <returns>分隔线颜色。</returns>
    private static Color DividerColor(Theme theme) =>
        theme.Palette.WindowBackground.Lerp(Color.Black, theme.IsDark ? 0.4 : 0.1);
}
