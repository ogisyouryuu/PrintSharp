using PrintSharp.Cells;
using PrintSharp.Pdf.Preview;
using PrintSharp.Documents;
using PrintSharp.Layout;
using PrintSharp.Styles;
using SkiaSharp;

namespace PrintSharp.Pdf;

/// <summary>共有グリッドレイアウトを Skia の PDF バックエンドに直接描画します。</summary>
public sealed class SkiaPdfRenderer
{
    /// <summary>既定のレンダラー。</summary>
    public static SkiaPdfRenderer Instance { get; } = new();
    private static readonly Lazy<IPdfTextRenderer> DefaultText = new(() => new NotoPdfTextRenderer(NotoFontRegistry.Default));

    /// <summary>PDF と読み取り専用のページ情報を生成します。</summary>
    public RenderedPdfDocument RenderToDocument(Document document, PdfRenderOptions? options = null)
    {
        using var stream = new MemoryStream();
        var pages = RenderCore(document, stream, options);
        var metadata = document.Metadata;
        return new(stream.ToArray(), pages, new(metadata.Title, metadata.Author, metadata.Subject, metadata.Keywords));
    }

    /// <summary>PDF を書き込みます。出力ストリームは閉じません。</summary>
    public void Render(Document document, Stream outputStream, PdfRenderOptions? options = null) => RenderCore(document, outputStream, options);

    /// <summary>PDF を指定したファイルに保存します。</summary>
    public void Render(Document document, string filePath, PdfRenderOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        using var result = RenderToDocument(document, options);
        result.Save(filePath);
    }

    /// <summary>PDF をバイト配列として生成します。</summary>
    public byte[] RenderToBytes(Document document, PdfRenderOptions? options = null)
    {
        using var stream = new MemoryStream();
        RenderCore(document, stream, options);
        return stream.ToArray();
    }

    private static IReadOnlyList<RenderedPdfPage> RenderCore(Document document, Stream output, PdfRenderOptions? options)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanWrite) throw new ArgumentException("Output stream must be writable.", nameof(output));
        options ??= PdfRenderOptions.Default;
        options = options with { Culture = options.Culture ?? document.Culture ?? System.Globalization.CultureInfo.InvariantCulture };
        document = FormulaEvaluator.Resolve(document);
        ValidateTextPadding(options);
        float scale = options.PointsPerLogicalUnit;
        if (!float.IsFinite(scale) || scale <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "PointsPerLogicalUnit must be a finite positive number.");
        if (GetTextRenderer(options) is IDisplayListTextRenderer)
        {
            var snapshot = Instance.CreatePreview(document, options);
            output.Write(snapshot.ToPdfBytes());
            return snapshot.Pages.Select(p => new RenderedPdfPage(p.Width, p.Height)).ToList().AsReadOnly();
        }
        var layout = GridLayoutEngine.Instance.CalculateDocument(document, usePointRowHeights: true);
        var metadata = document.Metadata;
        var pdfMetadata = SKDocumentPdfMetadata.Default;
        pdfMetadata.Title = metadata.Title;
        pdfMetadata.Author = metadata.Author;
        pdfMetadata.Subject = metadata.Subject;
        pdfMetadata.Keywords = metadata.Keywords;
        pdfMetadata.Creator = "PrintSharp";
        // Skia の整数デバイス座標による用紙寸法の丸めを 0.01 ポイントに抑えます。
        // このレンダラーでは高解像度の中間ビットマップを生む ImageFilter を使用しません。
        pdfMetadata.RasterDpi = 7200;
        var pages = new List<RenderedPdfPage>();
        using var pdf = SKDocument.CreatePdf(output, pdfMetadata) ?? throw new InvalidOperationException("Unable to create a PDF document.");
        foreach (var page in layout.Pages)
        {
            bool landscape = page.Page.Settings.Orientation == PageOrientation.Landscape;
            float width = page.TotalWidth > 0 ? page.TotalWidth * scale : landscape ? 842 : 595;
            float height = page.TotalHeight > 0 ? page.TotalHeight * scale : landscape ? 595 : 842;
            if (!float.IsFinite(width) || !float.IsFinite(height) || width > int.MaxValue / 100f || height > int.MaxValue / 100f)
                throw new ArgumentOutOfRangeException(nameof(options), "Scaled page dimensions exceed the PDF backend coordinate range.");
            width = MathF.Round(width * 100) / 100;
            height = MathF.Round(height * 100) / 100;
            var canvas = pdf.BeginPage(width, height);
            // 既存出力と同様、文字は背景・罫線・画像の上に配置します。
            var background = new DisplayListBuilder(new(), new());
            foreach (var cell in page.Cells) DrawCellBackground(background, cell, scale);
            var backgroundPage = new DisplayPage(1, width, height, background.Commands.AsReadOnly());
            new PreviewDocument([backgroundPage], background.Resources, pdfMetadata).DrawPage(canvas, backgroundPage);
            foreach (var cell in page.Cells) DrawCellText(canvas, cell, scale, options);
            if (page.Drawings.Count != 0)
            {
                var overlay = new DisplayListBuilder(new(), new());
                DrawOverlays(overlay, page.Drawings, scale);
                var overlayPage = new DisplayPage(1, width, height, overlay.Commands.AsReadOnly());
                new PreviewDocument([overlayPage], overlay.Resources, pdfMetadata).DrawPage(canvas, overlayPage);
            }
            pdf.EndPage();
            pages.Add(new(width, height));
        }
        pdf.Close();
        return pages.AsReadOnly();
    }

    /// <summary>PDF と Canvas が共有する確定済み描画計画を作成します。</summary>
    public PreviewDocument CreatePreview(Document document, PdfRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        options ??= PdfRenderOptions.Default;
        options = options with { Culture = options.Culture ?? document.Culture ?? System.Globalization.CultureInfo.InvariantCulture };
        document = FormulaEvaluator.Resolve(document);
        ValidateTextPadding(options);
        float scale = options.PointsPerLogicalUnit;
        if (!float.IsFinite(scale) || scale <= 0) throw new ArgumentOutOfRangeException(nameof(options));
        if (GetTextRenderer(options) is not IDisplayListTextRenderer textRenderer)
            throw new NotSupportedException("Preview requires IDisplayListTextRenderer.");
        var layout = GridLayoutEngine.Instance.CalculateDocument(document, usePointRowHeights: true);
        var resources = new Dictionary<string, DisplayResource>();
        var glyphCache = new Dictionary<(SKTypeface, ushort, float), string>();
        var pages = new List<DisplayPage>();
        foreach (var page in layout.Pages)
        {
            bool landscape = page.Page.Settings.Orientation == PageOrientation.Landscape;
            float width = page.TotalWidth > 0 ? page.TotalWidth * scale : landscape ? 842 : 595;
            float height = page.TotalHeight > 0 ? page.TotalHeight * scale : landscape ? 595 : 842;
            if (!float.IsFinite(width) || !float.IsFinite(height) || width > int.MaxValue / 100f || height > int.MaxValue / 100f)
                throw new ArgumentOutOfRangeException(nameof(options));
            cancellationToken.ThrowIfCancellationRequested();
            var builder = new DisplayListBuilder(resources, glyphCache);
            var textRegions = new List<DisplayTextRegion>();
            foreach (var cell in page.Cells) { cancellationToken.ThrowIfCancellationRequested(); DrawCellBackground(builder, cell, scale); }
            foreach (var cell in page.Cells)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (cell.Cell.Type is CellType.Blank or CellType.Image || cell.Cell.Value is null) continue;
                string text = FormatValue(cell.Cell, cell.EffectiveStyle.Format, options);
                var content = TextContent(cell, scale, options);
                if (text.Length == 0 || content.Width <= 0 || content.Height <= 0) continue;
                var style = cell.EffectiveStyle;
                if (options.FontResolver is { } resolver)
                {
                    var font = style.Font ?? FontSpec.Default;
                    style = style with { Font = font with { Family = resolver.Resolve(font).ResolvedFamilyName } };
                }
                if (textRenderer is NotoPdfTextRenderer notoRenderer)
                {
                    var font = style.Font ?? FontSpec.Default;
                    text = notoRenderer.ResolveText(text, font.Family, font.Bold);
                }
                builder.SetTextBoxes(null);
                textRenderer.AppendText(builder, text, style, content, scale);
                textRegions.Add(new(text, content.X, content.Y, content.Width, content.Height) { Boxes = builder.TextBoxes?.AsReadOnly() });
            }
            DrawOverlays(builder, page.Drawings, scale);
            pages.Add(new(pages.Count + 1, MathF.Round(width * 100) / 100, MathF.Round(height * 100) / 100, builder.Commands.AsReadOnly()) { TextRegions = textRegions.AsReadOnly() });
        }
        var metadata = SKDocumentPdfMetadata.Default;
        metadata.Title = document.Metadata.Title;
        metadata.Author = document.Metadata.Author;
        metadata.Subject = document.Metadata.Subject;
        metadata.Keywords = document.Metadata.Keywords;
        metadata.Creator = "PrintSharp";
        metadata.RasterDpi = 7200;
        return new(pages.AsReadOnly(), new System.Collections.ObjectModel.ReadOnlyDictionary<string, DisplayResource>(resources), metadata);
    }

    private static void DrawOverlays(DisplayListBuilder builder, IReadOnlyList<CalculatedGridDrawing> drawings, float scale)
    {
        foreach (var drawing in drawings)
        {
            if (drawing.Clip is { } clip)
            {
                builder.Add(new("save"));
                builder.Add(new("clipRect") { Values = [clip.X * scale, clip.Y * scale, clip.Width * scale, clip.Height * scale] });
            }

            if (drawing.Kind == GridDrawingKind.Line)
            {
                DrawBorder(builder, drawing.X1 * scale, drawing.Y1 * scale, drawing.X2 * scale, drawing.Y2 * scale,
                    drawing.Stroke, scale);
            }
            else
            {
                AppendShape(builder, drawing, scale);
            }

            if (drawing.Clip is not null) builder.Add(new("restore"));
        }
    }

    private static void AppendShape(DisplayListBuilder builder, CalculatedGridDrawing drawing, float scale)
    {
        // 既存のプレビュー形式で塗りと曲線を送るため、図形だけを透明画像に変換します。
        var bounds = drawing.Bounds;
        var shape = SKRect.Create(bounds.X * scale, bounds.Y * scale, bounds.Width * scale, bounds.Height * scale);
        if (shape.IsEmpty) return;
        var stroke = drawing.Stroke is { Style: not BorderStyle.None } outline ? outline : null;
        if (stroke is null && drawing.Fill is null) return;
        float width = stroke is null ? 0 : StrokeWidth(stroke, scale);
        var imageBounds = shape;
        imageBounds.Inflate(width + 1, width + 1);
        if (drawing.Clip is { } clip)
            imageBounds.Intersect(SKRect.Create(clip.X * scale, clip.Y * scale, clip.Width * scale, clip.Height * scale));
        if (imageBounds.IsEmpty) return;
        float density = Math.Min(3, 4096 / Math.Max(imageBounds.Width, imageBounds.Height));
        using var bitmap = new SKBitmap((int)Math.Ceiling(imageBounds.Width * density),
            (int)Math.Ceiling(imageBounds.Height * density), SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(bitmap.Width / imageBounds.Width, bitmap.Height / imageBounds.Height);
        canvas.Translate(-imageBounds.Left, -imageBounds.Top);
        using var paint = new SKPaint { IsAntialias = true };
        if (drawing.Fill is { } fill)
        {
            paint.Color = ToColor(fill);
            Draw(shape);
        }
        if (stroke is not null)
        {
            paint.Color = ToColor(stroke.Color ?? ColorSpec.Black);
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = width;
            using var dash = StrokeDash(stroke, width) is { } intervals ? SKPathEffect.CreateDash(intervals, 0) : null;
            paint.PathEffect = dash;
            Draw(shape);
            if (stroke.Style == BorderStyle.Double && shape.Width > 3 && shape.Height > 3)
            {
                shape.Inflate(-1.5f, -1.5f);
                Draw(shape);
            }
        }
        canvas.Flush();
        using var image = SKImage.FromBitmap(bitmap);
        builder.DrawImage(image, imageBounds, paint);

        void Draw(SKRect rect)
        {
            if (drawing.Kind == GridDrawingKind.Ellipse) canvas.DrawOval(rect, paint);
            else canvas.DrawRect(rect, paint);
        }
    }

    private static float StrokeWidth(BorderLine line, float scale) => line.Width > 0 ? line.Width * scale : line.Style switch
    {
        BorderStyle.Medium => 1.5f, BorderStyle.Thick => 2.5f, BorderStyle.Hair => 0.25f, _ => 0.75f
    };

    private static float[]? StrokeDash(BorderLine line, float width) => line.Style switch
    {
        BorderStyle.Dashed => [3 * width, width],
        BorderStyle.Dotted => [width, 2 * width],
        _ => null
    };

    private static void DrawCellBackground(DisplayListBuilder canvas, CalculatedCellLayout layout, float scale)
    {
        var bounds = Scale(layout.Bounds, scale);
        if (layout.EffectiveStyle.BackColor is { A: > 0 } background)
        {
            using var paint = new SKPaint { Color = ToColor(background) };
            canvas.DrawRect(bounds.X, bounds.Y, bounds.Width, bounds.Height, paint);
        }
        DrawBorders(canvas, bounds, layout.EffectiveStyle.Border, scale);
        if (layout.Cell.Type != CellType.Image || layout.Cell.Value is not byte[] { Length: > 0 } bytes) return;
        var content = Scale(layout.ContentBounds, scale);
        if (content.Width <= 0 || content.Height <= 0) return;
        using var image = SKImage.FromEncodedData(bytes) ?? throw new InvalidDataException("Unsupported cell image.");
        using var imagePaint = new SKPaint { IsAntialias = true };
        canvas.DrawImage(image, new SKRect(content.X, content.Y, content.Right, content.Bottom), imagePaint);
    }

    private static void DrawCellText(SKCanvas canvas, CalculatedCellLayout layout, float scale, PdfRenderOptions options)
    {
        var cell = layout.Cell;
        if (cell.Type is CellType.Blank or CellType.Image || cell.Value is null) return;
        string text = FormatValue(cell, layout.EffectiveStyle.Format, options);
        var content = TextContent(layout, scale, options);
        if (text.Length == 0 || content.Width <= 0 || content.Height <= 0) return;
        var style = layout.EffectiveStyle;
        if (options.FontResolver is { } resolver)
        {
            var font = style.Font ?? FontSpec.Default;
            style = style with { Font = font with { Family = resolver.Resolve(font).ResolvedFamilyName } };
        }
        canvas.Save();
        try { GetTextRenderer(options).DrawText(canvas, text, style, content, scale); }
        finally { canvas.Restore(); }
    }

    private static IPdfTextRenderer GetTextRenderer(PdfRenderOptions options) => options.TextRenderer ??
        (options.MissingGlyphBehavior == MissingGlyphBehavior.Replace && options.OnMissingGlyph is null
            ? DefaultText.Value
            : new NotoPdfTextRenderer(NotoFontRegistry.Default, options.MissingGlyphBehavior, options.OnMissingGlyph));

    private static string FormatValue(Cell cell, string? format, PdfRenderOptions options)
    {
        object? value = cell.Value;
        if (cell.Type == CellType.Formula)
        {
            if (value is FormulaValue formula) value = formula.Value;
            else value = options.FormulaWithoutValue switch
            {
                FormulaFallback.Empty => null,
                FormulaFallback.Text => value?.ToString()?.TrimStart('='),
                FormulaFallback.Throw => throw new InvalidOperationException($"Formula has no printable value at {cell.Address}: {value}"),
                _ => throw new ArgumentOutOfRangeException(nameof(options.FormulaWithoutValue))
            };
        }
        var culture = options.Culture ?? System.Globalization.CultureInfo.InvariantCulture;
        return value is IFormattable formatted && !string.IsNullOrWhiteSpace(format)
            ? formatted.ToString(format, culture) ?? string.Empty
            : Convert.ToString(value, culture) ?? string.Empty;
    }

    private static void ValidateTextPadding(PdfRenderOptions options)
    {
        var p = options.DefaultTextPadding;
        if (!float.IsFinite(p.Left) || !float.IsFinite(p.Top) || !float.IsFinite(p.Right) || !float.IsFinite(p.Bottom) ||
            p.Left < 0 || p.Top < 0 || p.Right < 0 || p.Bottom < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "DefaultTextPadding must contain finite non-negative values.");
    }

    private static LayoutRect TextContent(CalculatedCellLayout cell, float scale, PdfRenderOptions options)
    {
        // 明示的なセル・行・列の Padding は既にレイアウトへ適用済みです。二重に加算しません。
        if (cell.EffectiveStyle.Padding is not null) return Scale(cell.ContentBounds, scale);
        var bounds = cell.ContentBounds;
        var p = options.DefaultTextPadding;
        return Scale(new(bounds.X + Math.Min(p.Left, bounds.Width), bounds.Y + Math.Min(p.Top, bounds.Height),
            Math.Max(0, bounds.Width - p.Horizontal), Math.Max(0, bounds.Height - p.Vertical)), scale);
    }

    private static LayoutRect Scale(LayoutRect rect, float scale) => new(rect.X * scale, rect.Y * scale, rect.Width * scale, rect.Height * scale);
    private static SKColor ToColor(ColorSpec color) => new(color.R, color.G, color.B, color.A);

    private static void DrawBorders(DisplayListBuilder canvas, LayoutRect rect, BorderSpec? border, float scale)
    {
        if (border is null) return;
        DrawBorder(canvas, rect.X, rect.Y, rect.Right, rect.Y, border.Top, scale);
        DrawBorder(canvas, rect.X, rect.Bottom, rect.Right, rect.Bottom, border.Bottom, scale);
        DrawBorder(canvas, rect.X, rect.Y, rect.X, rect.Bottom, border.Left, scale);
        DrawBorder(canvas, rect.Right, rect.Y, rect.Right, rect.Bottom, border.Right, scale);
        DrawBorder(canvas, rect.X, rect.Y, rect.Right, rect.Bottom, border.Diagonal, scale);
    }

    private static void DrawBorder(DisplayListBuilder canvas, float x1, float y1, float x2, float y2, BorderLine? line, float scale)
    {
        if (line is null || line.Style == BorderStyle.None) return;
        float width = StrokeWidth(line, scale);
        using var paint = new SKPaint
        {
            Color = line.Color is { } color ? ToColor(color) : SKColors.Black,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = width,
            IsAntialias = true
        };
        canvas.DrawLine(x1, y1, x2, y2, paint, StrokeDash(line, width));
        if (line.Style != BorderStyle.Double) return;
        // 互換性のため、二本目の罫線は従来と同じ 1.5 ポイントずらします。
        const float inset = 1.5f;
        if (Math.Abs(y2 - y1) < 0.0001f) canvas.DrawLine(x1, y1 + inset, x2, y2 + inset, paint);
        else canvas.DrawLine(x1 + inset, y1, x2 + inset, y2, paint);
    }
}
