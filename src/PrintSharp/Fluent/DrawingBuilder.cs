using PrintSharp.Documents;
using PrintSharp.Styles;

namespace PrintSharp.Fluent;

/// <summary>行と列にアンカーした図形を定義します。</summary>
public sealed class DrawingBuilder
{
    private readonly Page _page;
    internal DrawingBuilder(Page page) => _page = page;

    /// <summary>2 点を結ぶ線を追加します。</summary>
    public DrawingBuilder Line(GridPoint from, GridPoint to, BorderLine stroke)
        => Add(new GridDrawing(GridDrawingKind.Line, from, to, stroke));

    /// <summary>矩形を追加します。</summary>
    public DrawingBuilder Rectangle(GridPoint from, GridPoint to, BorderLine? stroke = null, ColorSpec? fill = null)
        => Add(new GridDrawing(GridDrawingKind.Rectangle, from, to, stroke, fill));

    /// <summary>楕円を追加します。</summary>
    public DrawingBuilder Ellipse(GridPoint from, GridPoint to, BorderLine? stroke = null, ColorSpec? fill = null)
        => Add(new GridDrawing(GridDrawingKind.Ellipse, from, to, stroke, fill));

    private DrawingBuilder Add(GridDrawing drawing)
    {
        _page.Drawings.Add(drawing);
        return this;
    }
}
