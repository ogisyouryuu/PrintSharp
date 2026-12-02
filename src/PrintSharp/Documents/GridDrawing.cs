using PrintSharp.Styles;

namespace PrintSharp.Documents;

/// <summary>0 基準の列と行を表すグリッド座標です。小数部はセル内の比率です。</summary>
public readonly record struct GridPoint(float Column, float Row);

/// <summary>セル内容の上に描画する要素です。</summary>
public sealed record GridDrawing(GridDrawingKind Kind, GridPoint From, GridPoint To,
    BorderLine? Stroke = null, ColorSpec? Fill = null);

/// <summary>グリッド上に配置できる描画要素の種類です。</summary>
public enum GridDrawingKind
{
    /// <summary>2 点を結ぶ線です。</summary>
    Line,
    /// <summary>2 点を対角とする矩形です。</summary>
    Rectangle,
    /// <summary>2 点を外接矩形の対角とする楕円です。</summary>
    Ellipse
}
