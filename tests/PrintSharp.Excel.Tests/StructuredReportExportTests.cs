using ClosedXML.Excel;
using PrintSharp.Documents;
using PrintSharp.Fluent;
using PrintSharp.Styles;
using Xunit;

namespace PrintSharp.Excel.Tests;

public class StructuredReportExportTests
{
    [Fact]
    public void GroupAndPageSumsUseOnlyDetailRowsAndKeepCrossPageCachedTotals()
    {
        var document = Document.Create(d => d.Page(p => p.Settings(s => s.Size(100, 50).Margins(0))
            .Columns(70).Report(r => r
                .BodyGrouped(Enumerable.Range(1, 4), groups => groups
                    .Group(_ => "A", level => level
                        .Header(10, (row, group) => row.Cell(999))
                        .Footer(10, (row, group) => row.Cell(c => c.SumGroupColumn(0, group.Items.Sum()))))
                    .Body(10, (row, item) => row.Cell(item)))
                .Footer(f => f.Row(10, row => row.Cell(c => c.SumBodyColumn(0, 10)))))));
        using var continuous = document.ToExcelWorkbook(new ExcelRenderOptions { ReportLayout = ExcelReportLayout.SingleSheet });
        Assert.Equal("SUM(A2:A5)", continuous.Worksheet(1).Cell("A6").FormulaA1);
        Assert.Equal("SUM(A2:A5)", continuous.Worksheet(1).Cell("A7").FormulaA1);
        using var physical = document.ToExcelWorkbook();
        Assert.Equal(2, physical.Worksheets.Count);
        Assert.Equal("SUM(A2:A4)", physical.Worksheet(1).Cell("A5").FormulaA1);
        Assert.Equal(10, physical.Worksheet(2).Cell("A2").GetValue<int>());
        Assert.False(physical.Worksheet(2).Cell("A2").HasFormula);
    }

    [Fact]
    public void SingleSheetKeepsRowsContinuousAndAddsPrintBreaks()
    {
        var document = Document.Create(d => d.Page(p => p.Settings(s => s.Size(100, 100).Margins(0))
            .Columns(60).Report(r => r
                .Body(new[] { 1, 2, 3 }, 10, (row, item) => row.Cell(item))
                .BreakBefore<int>(item => item is 1 or 3))));
        using var workbook = document.ToExcelWorkbook(new ExcelRenderOptions { ReportLayout = ExcelReportLayout.SingleSheet });
        var sheet = workbook.Worksheet(1);
        Assert.Equal(new[] { 2 }, sheet.PageSetup.RowBreaks);
        Assert.Equal(100, sheet.PageSetup.Scale);
        Assert.Equal(3, sheet.Cell("A3").GetValue<int>());
    }

    [Fact]
    public void TemplateHooksPreserveStylesAndRemoveRowsBeforePagination()
    {
        using var source = new XLWorkbook();
        var sheet = source.AddWorksheet("Hooks");
        sheet.Column(1).Width = 4;
        sheet.Cell("A1").Value = "Heading";
        sheet.Cell("A2").Value = "{{Items.Amount}}";
        sheet.Cell("A2").Style.Font.FontSize = 14;
        sheet.Cell("A3").Value = "{{Count}}";
        using var stream = new MemoryStream();
        source.SaveAs(stream);
        stream.Position = 0;
        var data = new HookData([new(-1), new(50), new(0)], new PageValue(ctx => ctx.BodyRowCount));
        var indices = new List<(int, bool, bool)>();
        void Configure(TemplateHooks hooks) => hooks.Row<HookItem>((row, item) =>
        {
            indices.Add((row.Index, row.IsFirst, row.IsLast));
            if (item.Amount < 0) row.Cell("Amount").Style(s => s.Bold().Color("#C00000"));
            if (item.Amount == 0) row.Cell(0).Text("-");
            if (item.Amount == 50) row.Hide();
        });

        var typed = ExcelTemplate<HookData>.Load(stream).Render(data, hooks: Configure);
        Assert.Equal(new[] { (0, true, false), (1, false, false), (2, false, true) }, indices);
        Assert.Equal("-", typed.DefaultPage.FindCell("A3")!.Value);
        var font = typed.DefaultPage.FindCell("A2")!.Style!.Font!;
        Assert.True(font.Bold);
        Assert.Equal(14f, font.Size);

        string path = Path.Combine(Path.GetTempPath(), $"PrintSharp-{Guid.NewGuid():N}.xlsx");
        try
        {
            source.SaveAs(path);
            var report = ExcelTemplateParser.Instance.RenderReport(path, data,
                new PageSettings { Width = 100, Height = 100, Margins = new PaddingSpec(0) }, hooks: Configure);
            Assert.Equal(2, report.Paginate().DefaultPage.FindCell("A4")!.Value);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void TemplatePageBreakMarkerDoesNotProduceACellAndUsesOriginalPointHeights()
    {
        using var source = new XLWorkbook();
        var sheet = source.AddWorksheet("Breaks");
        sheet.Column(1).Width = 4;
        sheet.Row(1).Height = 15;
        sheet.Row(3).Height = 20;
        sheet.Cell("A1").Value = "Before";
        sheet.Cell("A2").Value = "{{#PageBreak}}";
        sheet.Cell("A3").Value = "After";
        using var stream = new MemoryStream();
        source.SaveAs(stream);
        stream.Position = 0;

        var report = ExcelTemplate<object>.Load(stream).Render(new object());
        report.DefaultPage.Settings = new PageSettings { Width = 100, Height = 100, Margins = new PaddingSpec(0) };
        Assert.Equal(2, report.Paginate().PageCount);
        Assert.Equal("After", report.DefaultPage.FindCell("A2")!.Value);
        using var single = report.ToExcelWorkbook(new ExcelRenderOptions { ReportLayout = ExcelReportLayout.SingleSheet });
        Assert.Equal(new[] { 1 }, single.Worksheet(1).PageSetup.RowBreaks);
        Assert.Equal(15, single.Worksheet(1).Row(1).Height);
        Assert.Equal(20, single.Worksheet(1).Row(2).Height);
    }

    public sealed record HookData(HookItem[] Items, PageValue Count);
    public sealed record HookItem(int Amount);
}
