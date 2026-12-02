using Aprillz.MewUI;
using Aprillz.MewUI.Controls;

namespace MessageBox.Rendering;

/// <summary>
/// 等尺寸方格面板：测量时按可用宽度确定列数，排列时沿用同一列数，
/// 避免 <see cref="WrapPanel"/> 在测量与排列宽度存在取整差异时换行结果与测量高度不一致而重叠。
/// </summary>
/// <param name="itemSize">每个子元素的边长。</param>
/// <param name="spacing">子元素之间的间距。</param>
public sealed class UniformTilePanel(double itemSize, double spacing) : Panel
{
    /// <summary>
    /// 获取最近一次测量得到的列数。
    /// </summary>
    private int _columns = 1;

    /// <inheritdoc/>
    protected override Size MeasureContent(Size availableSize)
    {
        var children = VisibleChildren();
        if (children.Count == 0)
        {
            return default;
        }

        _columns = double.IsFinite(availableSize.Width)
            ? Math.Clamp(
                (int)Math.Floor((availableSize.Width + spacing) / (itemSize + spacing)),
                1,
                children.Count
            )
            : children.Count;
        foreach (var child in children)
        {
            child.Measure(new Size(itemSize, itemSize));
        }

        int rows = (children.Count + _columns - 1) / _columns;
        return new Size(Extent(_columns), Extent(rows));
    }

    /// <inheritdoc/>
    protected override void ArrangeContent(Rect bounds)
    {
        var children = VisibleChildren();
        for (int index = 0; index < children.Count; index++)
        {
            int row = index / _columns;
            int column = index % _columns;
            children[index]
                .Arrange(
                    new Rect(
                        bounds.X + column * (itemSize + spacing),
                        bounds.Y + row * (itemSize + spacing),
                        itemSize,
                        itemSize
                    )
                );
        }
    }

    /// <summary>
    /// 计算指定格数占用的长度。
    /// </summary>
    /// <param name="count">格数。</param>
    /// <returns>长度。</returns>
    private double Extent(int count) => count * itemSize + (count - 1) * spacing;

    /// <summary>
    /// 获取可见的子元素。
    /// </summary>
    /// <returns>可见子元素列表。</returns>
    private List<Element> VisibleChildren() =>
        ChildrenList.Where(child => child is not UIElement { IsVisible: false }).ToList();
}
