using PrintSharp.Documents;
using PrintSharp.Styles;

namespace PrintSharp.Layout;

/// <summary>ページ内のポイント座標に変換した描画要素です。</summary>
public sealed record CalculatedGridDrawing(GridDrawingKind Kind, float X1, float Y1,
    float X2, float Y2, BorderLine? Stroke, ColorSpec? Fill, LayoutRect? Clip)
{
    /// <summary>図形の外接矩形です。</summary>
    public LayoutRect Bounds => new(Math.Min(X1, X2), Math.Min(Y1, Y2), Math.Abs(X2 - X1), Math.Abs(Y2 - Y1));
}
