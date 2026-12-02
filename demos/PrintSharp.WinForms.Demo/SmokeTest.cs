using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using PrintSharp.Excel;
using PrintSharp.Html;
using PrintSharp.Image;
using PrintSharp.Pdf;
using PrintSharp.Windows;
using PrintSharp.Word;
using WordTable = DocumentFormat.OpenXml.Wordprocessing.Table;
using System.Drawing.Printing;

namespace PrintSharp.WinForms.Demo;

internal static class SmokeTest
{
    private static void ValidateGreedyPagination(PrintSharp.Layout.CalculatedDocumentLayout layout)
    {
        foreach (var page in layout.Pages.SkipLast(1))
        {
            var context = page.Page.Context!;
            int nextRow = context.SourcePage.Pagination!.HeaderRowCount + context.BodyRowOffset + context.BodyRowCount;
            float nextHeight = context.SourcePage.Rows.FirstOrDefault(r => r.Index == nextRow)?.Height
                ?? context.SourcePage.Settings.DefaultRowHeight;
            float remaining = page.TotalHeight - page.Page.Settings.Margins.Top - page.Page.Settings.Margins.Bottom - page.ContentHeight;
            if (remaining + 0.01f >= nextHeight)
                throw new InvalidOperationException("次の明細行を配置できるのに改ページしています。");
        }
    }

    private static void ValidateStructuredReport(ReportKind kind, PrintSharp.Documents.Document document, List<StayRecord> data)
    {
        var cells = document.Pages.SelectMany(p => p.Cells).ToArray();
        if (kind == ReportKind.Grouped)
        {
            var subtotalCells = cells.Where(c => Equals(c.Value, "グループ小計")).ToArray();
            if (subtotalCells.Length != data.Select(r => r.Nights).Distinct().Count())
                throw new InvalidOperationException("グループ小計の行数が一致しません。");
            if (!document.Pages.SelectMany(p => p.Context!.GroupRanges).GroupBy(g => g.GroupIndex).Any(g => g.Count() > 1))
                throw new InvalidOperationException("複数ページにまたがるグループがありません。");
        }
        else
        {
            if (cells.Count(c => Equals(c.Value, "宿泊料金明細")) != data.Count(r => r.Nights > 1) ||
                cells.Count(c => Equals(c.Value, "うち宿泊基本料")) != data.Count(r => r.Nights > 1))
                throw new InvalidOperationException("子レポートまたは入れ子の明細数が一致しません。");
        }
    }

    public static void Run(string directory)
    {
        Directory.CreateDirectory(directory);
        using var form = new MainForm();
        form.CreateControl();
        var data = StayRecord.CreateSamples();
        foreach (var kind in Enum.GetValues<ReportKind>())
        {
            var logical = ReportService.Build(kind, data);
            var document = PrintSharp.Layout.DocumentPaginator.Instance.Paginate(logical);
            int expected = document.PageCount;
            if (logical.PageCount != 1 || logical.DefaultPage.Pagination is null)
                throw new InvalidOperationException("デモは一つの論理報告書を定義する必要があります。");
            if (document.Pages.SelectMany(p => p.Cells).Any(c => c.Value is string text && text.Contains("{{")))
                throw new InvalidOperationException("未解決のプレースホルダーがあります。");
            var printedNumbers = document.Pages.SelectMany(p => p.Cells)
                .Where(c => c.Column == 0 && c.ColumnSpan == 1)
                .Select(c => Convert.ToString(c.Value))
                .Where(s => int.TryParse(s, out _)).Select(s => int.Parse(s!)).ToArray();
            var expectedNumbers = kind == ReportKind.Grouped
                ? data.OrderBy(r => r.Nights).Select(r => r.Number)
                : data.Select(r => r.Number);
            if (!printedNumbers.SequenceEqual(expectedNumbers))
                throw new InvalidOperationException("明細の欠落または重複があります。");
            var layout = PrintSharp.Layout.GridLayoutEngine.Instance.CalculateDocument(document);
            if (layout.Pages.Any(p => p.ContentHeight + p.Page.Settings.Margins.Top + p.Page.Settings.Margins.Bottom > p.TotalHeight + 0.01f ||
                p.Cells.Any(c => c.Bounds.Right > p.TotalWidth - p.Page.Settings.Margins.Right + 0.01f)))
                throw new InvalidOperationException("明細が A4 の印刷領域を超えています。");
            if (kind is ReportKind.Grouped or ReportKind.Subreports)
                ValidateStructuredReport(kind, document, data);
            else
                ValidateGreedyPagination(layout);

            if (kind == ReportKind.AutomaticPagination)
            {
                foreach (var page in document.Pages)
                {
                    var context = page.Context!;
                    string label = $"{context.CurrentPageNumber} / {expected} ページ・本ページ {context.BodyRowCount} 件・全 {data.Count} 件";
                    if (!page.Cells.Any(c => Equals(c.Value, label)))
                        throw new InvalidOperationException("自動改ページのページ情報が一致しません。");
                    decimal subtotal = data.Skip(context.BodyRowOffset).Take(context.BodyRowCount).Sum(r => r.Amount);
                    string total = $"ページ小計：{StayRecord.Yen(subtotal)} / 総合計：{StayRecord.Yen(data.Sum(r => r.Amount))}";
                    if (!page.Cells.Any(c => Equals(c.Value, total)))
                        throw new InvalidOperationException("自動改ページのページ小計が一致しません。");
                }
                var heights = logical.DefaultPage.Rows.Skip(4).Take(data.Count).Select(r => r.Height).Distinct().ToArray();
                if (heights.Length != 2 || !heights.Contains(24) || !heights.Contains(36))
                    throw new InvalidOperationException("異なる明細行高の例が作成されていません。");
            }
            if (kind == ReportKind.Multilingual)
            {
                var memos = document.Pages.SelectMany(page => page.Cells.Where(cell => cell.Column == 2 && cell.ColumnSpan == 1 &&
                    cell.Row >= page.Context!.SourcePage.Pagination!.HeaderRowCount &&
                    cell.Row < page.Context.SourcePage.Pagination.HeaderRowCount + page.Context.BodyRowCount))
                    .Select(cell => Convert.ToString(cell.Value)).ToArray();
                if (!memos.SequenceEqual(data.Select(record => record.Memo)))
                    throw new InvalidOperationException("多言語メモの欠落、順序違い、または内容の変更があります。");
            }
            string excelPath = Path.Combine(directory, $"{kind}.xlsx");
            logical.SaveAsExcel(excelPath);
            using var workbook = new XLWorkbook(excelPath);
            if (workbook.Worksheets.Count != expected) throw new InvalidOperationException("Excel シート数が一致しません。");
            using var pdf = logical.ToPdfDocument();
            bool fromTemplate = kind is ReportKind.GridTemplate or ReportKind.HotelReceipt or ReportKind.HotelInvoice or ReportKind.DataSet;
            // Excel テンプレート由来の行高は PDF・画像で元のポイント値に戻します。
            if (pdf.PageCount <= 0 || (!fromTemplate && pdf.PageCount != expected))
                throw new InvalidOperationException($"PDF ページ数が一致しません: {kind}。");
            pdf.Save(Path.Combine(directory, $"{kind}.pdf"));
            string htmlPath = Path.Combine(directory, $"{kind}.html");
            logical.SaveAsHtml(htmlPath);
            string html = File.ReadAllText(htmlPath);
            if (html.Split("<section class=\"page\"", StringSplitOptions.None).Length - 1 != expected)
                throw new InvalidOperationException("HTML ページ数が一致しません。");
            foreach (string extension in new[] { "png", "webp" })
            {
                var paths = logical.SavePageImages(Path.Combine(directory, $"{kind}.{extension}"));
                if (paths.Count != pdf.PageCount)
                    throw new InvalidOperationException($"{extension} の画像数が一致しません。");
            }
            string docxPath = Path.Combine(directory, $"{kind}.docx");
            logical.SaveAsDocx(docxPath);
            using (var word = WordprocessingDocument.Open(docxPath, false))
            {
                if (word.MainDocumentPart!.Document.Body!.Elements<WordTable>().Count() != expected)
                    throw new InvalidOperationException("Word の表の数が一致しません。");
                var error = new OpenXmlValidator().Validate(word).FirstOrDefault();
                if (error is not null)
                    throw new InvalidOperationException($"Word 文書の検証エラー: {error.Description}");
            }
            using var print = logical.ToPrintDocument();
            if (print.PrinterSettings.IsValid)
            {
                print.DefaultPageSettings.PaperSize = new PaperSize("A4", 827, 1169);
                var preview = new PreviewPrintController();
                print.PrintController = preview;
                print.Print();
                var pages = preview.GetPreviewPageInfo();
                try
                {
                    using var bitmap = new Bitmap(1240, 1754);
                    using (var graphics = Graphics.FromImage(bitmap))
                    {
                        graphics.Clear(Color.White);
                        graphics.DrawImage(pages[0].Image, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                    }
                    bitmap.Save(Path.Combine(directory, $"{kind}-preview.png"), System.Drawing.Imaging.ImageFormat.Png);
                    if (pages.Length != expected) throw new InvalidOperationException("印刷プレビューページ数が一致しません。");
                }
                finally { foreach (var page in pages) page.Image.Dispose(); }
            }
        }
        TemplateFactory.EnsureTemplates(Path.Combine(directory, "Templates"));
        File.WriteAllText(Path.Combine(directory, "success.txt"), "Excel / PDF / HTML / PNG / WebP / DOCX / Windows preview smoke test passed.");
    }
}


