using Aprillz.MewUI.Controls;

namespace MessageBox.Desktop;

/// <summary>
/// 消息列表；在 MewUI 0.22.1 的 ListBox 基础上公开按像素滚动，用于新消息追加后复位视口。
/// </summary>
internal sealed class MessageListBox : ListBox
{
    /// <summary>
    /// 按指定距离垂直滚动列表。
    /// </summary>
    /// <param name="delta">滚动距离（DIP），正值向下。</param>
    public void ScrollBy(double delta) => _scrollViewer.ScrollBy(delta);
}
