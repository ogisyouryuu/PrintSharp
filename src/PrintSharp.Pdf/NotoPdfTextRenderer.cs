using System.Text;
using PrintSharp.Layout;
using PrintSharp.Pdf.Preview;
using PrintSharp.Styles;
using SkiaSharp;
using Topten.RichTextKit;
using Topten.RichTextKit.Utils;

namespace PrintSharp.Pdf;

/// <summary>同梱 Noto フォントと HarfBuzz を使用してセル内に多言語を描画します。</summary>
public sealed class NotoPdfTextRenderer : IDisplayListTextRenderer
{
    private readonly NotoFontRegistry fonts;
    private readonly MissingGlyphBehavior missingGlyphBehavior;
    private readonly Action<MissingGlyphDiagnostic>? onMissingGlyph;

    /// <summary>フォント、不足文字の処理方法、任意の診断コールバックを指定します。</summary>
    public NotoPdfTextRenderer(NotoFontRegistry fonts, MissingGlyphBehavior missingGlyphBehavior = MissingGlyphBehavior.Replace,
        Action<MissingGlyphDiagnostic>? onMissingGlyph = null)
    {
        this.fonts = fonts;
        this.missingGlyphBehavior = missingGlyphBehavior;
        this.onMissingGlyph = onMissingGlyph;
    }

    /// <summary>表示文字列を同梱フォントで描画できる文字列に変換します。</summary>
    public string ResolveText(string text, string? family, bool bold) =>
        string.Concat(fonts.ResolveRuns(text, family, bold, missingGlyphBehavior, onMissingGlyph).Select(run => run.Text));

    /// <inheritdoc/>
    public void DrawText(SKCanvas canvas, string text, CellStyle style, LayoutRect content, float scale)
    {
        var builder = new DisplayListBuilder(new(), new());
        AppendText(builder, text, style, content, scale);
        var page = new DisplayPage(1, content.Right, content.Bottom, builder.Commands.AsReadOnly());
        new PreviewDocument([page], builder.Resources, SKDocumentPdfMetadata.Default).DrawPage(canvas, page);
    }

    /// <inheritdoc/>
    public void AppendText(DisplayListBuilder builder, string text, CellStyle style, LayoutRect content, float scale)
    {
        var font = style.Font ?? FontSpec.Default;
        var color = style.ForeColor ?? ColorSpec.Black;
        var block = new TextBlock
        {
            FontMapper = fonts,
            MaxWidth = style.WrapText ? content.Width : null,
            RenderWidth = content.Width,
            Alignment = style.HorizontalAlignment switch
            {
                HorizontalAlignment.Center => TextAlignment.Center,
                HorizontalAlignment.Right => TextAlignment.Right,
                HorizontalAlignment.Left or HorizontalAlignment.Justify => TextAlignment.Left,
                _ => TextAlignment.Auto
            }
        };
        var resolvedText = new System.Text.StringBuilder();
        foreach (var run in fonts.ResolveRuns(text, font.Family, font.Bold, missingGlyphBehavior, onMissingGlyph))
        {
            resolvedText.Append(run.Text);
            // UTF-16 の代理対は明示的に Unicode スカラー値へ変換してから渡します。
            // RichTextKit の文字列変換では補助平面の値が欠落する場合があります。
            var codePoints = run.Text.EnumerateRunes().Select(r => r.Value).ToArray();
            block.AddText(new Slice<int>(codePoints), new Style
            {
                FontFamily = run.Family,
                FontSize = Math.Max(1, font.Size * scale),
                FontWeight = font.Bold ? 700 : 400,
                FontItalic = font.Italic,
                TextColor = new SKColor(color.R, color.G, color.B, color.A),
                Underline = font.Underline ? UnderlineStyle.Solid : UnderlineStyle.None,
                StrikeThrough = font.StrikeThrough ? StrikeThroughStyle.Solid : StrikeThroughStyle.None
            });
        }
        float offset = style.VerticalAlignment switch
        {
            VerticalAlignment.Bottom => content.Height - block.MeasuredHeight,
            VerticalAlignment.Middle => (content.Height - block.MeasuredHeight) / 2,
            _ => 0
        };
        // 複数行が収まらない場合は、先頭行から表示します。
        if (block.Lines.Count > 1) offset = Math.Max(0, offset);
        if (style.WrapText && style.HorizontalAlignment == HorizontalAlignment.Justify)
            JustifyLines(block, content.Width);
        builder.SetTextBoxes(SelectionBoxes(block, resolvedText.ToString(), content, offset));
        builder.Add(new("save"));
        builder.Add(new("clipRect") { Values = [content.X, content.Y, content.Width, content.Height] });
        foreach (var run in block.FontRuns.Where(r => r.RunKind != FontRunKind.TrailingWhitespace && r.Glyphs.Length > 0))
        {
            var positions = run.GlyphPositions.ToArray();
            for (int i = 0; i < positions.Length; i++)
                positions[i] = new(positions[i].X + content.X, positions[i].Y + content.Y + offset);
            // PDF の ToUnicode を字形番号から推測せず、元の UTF-8 とクラスタを保持します。
            var codePoints = run.CodePoints.ToArray();
            var utf8 = new List<byte>();
            var offsets = new uint[codePoints.Length];
            for (int i = 0; i < codePoints.Length; i++)
            {
                offsets[i] = (uint)utf8.Count;
                utf8.AddRange(System.Text.Encoding.UTF8.GetBytes(char.ConvertFromUtf32(codePoints[i])));
            }
            var clusters = run.Clusters.ToArray().Select(c => offsets[c - run.Start]).ToArray();
            builder.DrawGlyphRun(run.Typeface, run.Style.FontSize, font.Italic ? -0.2f : 0,
                run.Glyphs.ToArray(), positions, run.Style.TextColor, utf8.ToArray(), clusters);
            using var skFont = new SKFont(run.Typeface, run.Style.FontSize);
            float baseline = content.Y + offset + run.Line.YCoord + run.Line.BaseLine;
            using var paint = new SKPaint { Color = run.Style.TextColor };
            if (run.Style.Underline != UnderlineStyle.None)
            {
                paint.StrokeWidth = Math.Max(1, skFont.Metrics.UnderlineThickness ?? 1);
                float y = baseline + Math.Max(1, skFont.Metrics.UnderlinePosition ?? 1);
                builder.DrawLine(content.X + run.XCoord, y, content.X + run.XCoord + run.Width, y, paint);
            }
            if (run.Style.StrikeThrough != StrikeThroughStyle.None)
            {
                paint.StrokeWidth = Math.Max(1, skFont.Metrics.StrikeoutThickness ?? 1);
                float y = baseline + (skFont.Metrics.StrikeoutPosition ?? -run.Style.FontSize * 0.3f);
                builder.DrawLine(content.X + run.XCoord, y, content.X + run.XCoord + run.Width, y, paint);
            }
        }
        builder.Add(new("restore"));
    }

    private static IReadOnlyList<DisplayTextBox> SelectionBoxes(TextBlock block, string text, LayoutRect content, float offset)
    {
        // UTF-16 の文字要素を使用し、サロゲート対や結合文字を分断しません。
        var starts = System.Globalization.StringInfo.ParseCombiningCharacters(text);
        var boxes = new List<DisplayTextBox>();
        var runs = block.FontRuns.OrderBy(r => r.Start).ToArray();
        int runIndex = 0;
        for (int i = 0; i < starts.Length; i++)
        {
            int start = starts[i], end = i + 1 < starts.Length ? starts[i + 1] : text.Length;
            int first = block.CharacterToCodePointIndex(start), last = block.CharacterToCodePointIndex(end);
            while (runIndex < runs.Length && runs[runIndex].End <= first) runIndex++;
            for (int j = runIndex; j < runs.Length && runs[j].Start < last; j++)
            {
                var run = runs[j];
                if (text.AsSpan(start, end - start).IndexOfAny('\r', '\n') >= 0) continue;
                float a = run.GetXCoordOfCodePointIndex(Math.Max(first, run.Start));
                float b = run.GetXCoordOfCodePointIndex(Math.Min(last, run.End));
                float x = content.X + Math.Min(a, b), y = content.Y + offset + run.Line.YCoord;
                float width = Math.Abs(b - a), height = run.Line.Height;
                if (width <= 0.0001f)
                {
                    // 合字内のゼロ幅要素は直前の論理範囲へ含めます。
                    if (boxes.Count > 0 && boxes[^1].Start + boxes[^1].Length == start)
                        boxes[^1] = boxes[^1] with { Length = end - boxes[^1].Start };
                    continue;
                }
                if (x + width <= content.X || x >= content.Right || y + height <= content.Y || y >= content.Bottom) continue;
                boxes.Add(new(start, end - start, x, y, width, height, a > b));
            }
        }
        return boxes;
    }

    private static void JustifyLines(TextBlock block, float width)
    {
        foreach (var line in block.Lines.Take(block.Lines.Count - 1))
        {
            // 明示的な改行と段落末尾は引き伸ばしません。
            if (line.Runs.Any(r => r.CodePoints.ToArray().Any(cp => cp is 10 or 13 or 0x2028 or 0x2029))) continue;
            var gaps = new List<float>();
            foreach (var run in line.Runs.Where(r => r.RunKind == FontRunKind.Normal))
            {
                var points = run.CodePoints;
                for (int i = 0; i < points.Length; i++)
                    if (points[i] == ' ')
                        gaps.Add(Math.Max(run.GetXCoordOfCodePointIndex(run.Start + i), run.GetXCoordOfCodePointIndex(run.Start + i + 1)));
            }
            if (gaps.Count == 0 || line.Width >= width) continue;
            float extra = (width - line.Width) / gaps.Count;
            float Shift(float x) => gaps.Count(gap => gap <= x + 0.0001f) * extra;
            foreach (var run in line.Runs)
            {
                // 組版キャッシュや別セルと共有する可能性のある配列は変更しません。
                var positions = run.GlyphPositions.ToArray();
                for (int i = 0; i < positions.Length; i++) positions[i].X += Shift(positions[i].X);
                run.GlyphPositions = new Slice<SKPoint>(positions);
                float x = run.XCoord;
                float shift = Shift(x);
                var coordinates = run.RelativeCodePointXCoords.ToArray();
                for (int i = 0; i < coordinates.Length; i++) coordinates[i] += Shift(x + coordinates[i]) - shift;
                run.RelativeCodePointXCoords = new Slice<float>(coordinates);
                run.XCoord += shift;
                run.Width += Shift(x + run.Width) - shift;
            }
        }
    }

}
