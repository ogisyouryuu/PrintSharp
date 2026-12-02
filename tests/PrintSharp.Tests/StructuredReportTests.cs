using PrintSharp.Cells;
using PrintSharp.Documents;
using PrintSharp.Fluent;
using PrintSharp.Styles;
using Xunit;

namespace PrintSharp.Tests;

public class StructuredReportTests
{
    [Fact]
    public void GroupsPreserveInputOrderAndExposePageSlices()
    {
        var items = new[] { "A1", "A2", "A3", "A4", "B1", "A5" };
        var groups = new List<GroupContext<string>>();
        var document = Document.Create(d => d.Page(p => p.Settings(s => s.Size(120, 50).Margins(0))
            .Columns(100).Report(r => r.BodyGrouped(items, list => list
                .Group(x => x[0], level => level
                    .Header(10, (row, group) => row.Cell($"Group {group.Key}"))
                    .Footer(10, (row, group) => { groups.Add(group); row.Cell($"Group total {group.Items.Count}"); })
                    .RepeatHeaderOnNextPage()
                    .KeepHeaderWithDetail()
                    .KeepFooterWithDetail())
                .Body(10, (row, item) => row.Cell(item)))
                .Footer(f => f.Row(10, row => row.Cell(new PageValue(ctx =>
                    string.Join(",", ctx.GroupRanges.Select(g => g.RowCount)))))))));
        var pages = document.Paginate().Pages;
        Assert.Equal(new[] { 'A', 'B', 'A' }, groups.Select(g => Assert.IsType<char>(g.Key)));
        Assert.Equal(new[] { 0, 4, 5 }, groups.Select(g => g.ItemsBefore.Count));
        Assert.Equal(new[] { "Group A", "A1", "A2", "A3", "3" }, Values(pages[0]));
        Assert.Equal(new[] { "Group A", "A4", "Group total 4", "1" }, Values(pages[1]));
        Assert.Equal(items, pages.SelectMany(Values).Where(items.Contains));
    }

    [Fact]
    public void NestedSubreportsStayWithTheirParentAndShareColumns()
    {
        var document = Document.Create(d => d.Page(p => p.Settings(s => s.Size(100, 40).Margins(0))
            .Columns(30, 30, 30).Report(r => r
                .Header(h => h.Row(20, row => row.Cell("Page")))
                .Body(new[] { "empty", "parent" }, 10, (row, name) => row.Cell(name))
                .BodySubreport<string, string>(
                    name => name == "empty" ? [] : new[] { "child" },
                    sub => sub.Columns(1, 2).KeepWithParent().Body(5, (row, name) => row.Cell(name))
                        .BodySubreport(_ => new[] { "grandchild" },
                            nested => nested.Columns(1, 1).Body(5, (row, name) => row.Cell(name)))))));
        var pages = document.Paginate().Pages;
        Assert.Equal(2, pages.Count);
        Assert.Equal(new[] { "Page", "empty" }, Values(pages[0]));
        Assert.Equal(new[] { "Page", "parent", "child", "grandchild" }, Values(pages[1]));
        Assert.Equal("child", pages[1].FindCell(2, 1)?.Value);
        Assert.Equal("grandchild", pages[1].FindCell(3, 2)?.Value);
    }

    [Fact]
    public void SubreportHeaderRepeatsWithoutExpandingTheBodyOffset()
    {
        var document = Document.Create(d => d.Page(p => p.Settings(s => s.Size(100, 50).Margins(0))
            .Columns(35, 35).Report(r => r
                .Body(new[] { "parent" }, 10, (row, name) => row.Cell(name))
                .BodySubreport<string, int>(_ => Enumerable.Range(1, 6), sub => sub.Columns(1, 1)
                    .Header(h => h.Row(10, row => row.Cell("Child heading")))
                    .Body(10, (row, value) => row.Cell(value)).RepeatHeaderOnNextPage())
                .Footer(f => f.Row(10, row => row.Cell(c => c.SumBodyColumn(1, 0)))))));
        var pages = document.Paginate().Pages;
        Assert.Equal(3, pages.Count);
        Assert.Equal(4, pages[1].Context!.BodyRowOffset);
        Assert.Equal(3, pages[1].Context!.BodyRowCount);
        Assert.Equal("Child heading", pages[1].FindCell(0, 1)?.Value);
        Assert.Equal("=SUM(B2:B4)", Assert.IsType<FormulaValue>(pages[1].Cells.Last().Value).Formula);
    }

    [Fact]
    public void StaticBreaksSuppressEmptyPagesAndRejectSplittingAMerge()
    {
        var document = Document.Create(d => d.Page(p => p.Settings(s => s.Size(100, 100).Margins(0))
            .Columns(60).PageBreak().Row(10, row => row.Cell("First"))
            .PageBreak().PageBreak().Row(10, row => row.Cell(PageValue.PageNumbers)).PageBreak()));
        Assert.Equal(new[] { "First" }, Values(document.Paginate().Pages[0]));
        Assert.Equal(new[] { "2 / 2" }, Values(document.Paginate().Pages[1]));

        document.DefaultPage.SetCell(new Cell(0, 0, "Merged", rowSpan: 2));
        Assert.Throws<InvalidOperationException>(() => document.Paginate());
    }

    [Fact]
    public void TypedBodyConfiguresRowsBeforeTheFooterCallback()
    {
        int total = 0;
        var document = Document.Create(d => d.Page(p => p.Settings(s => s.Size(100, 100).Margins(0))
            .Columns(60).Report(r => r
                .Body(new[] { 2, 3 }, 10, (row, item) => { total += item; row.Cell(item); })
                .Footer(f => f.Row(10, row => row.Cell(total))))));
        Assert.Equal(5, document.DefaultPage.Cells.Last().Value);
    }

    [Fact]
    public void GridOverlayUsesTheSameSlopeAcrossUnequalRowsAndClipsAtPageBreaks()
    {
        var stroke = new BorderLine(BorderStyle.Thin, ColorSpec.Black, 1);
        var document = Document.Create(d => d.Page(p => p.Settings(s => s.Size(100, 75).Margins(0))
            .Columns(50, 50).Report(r => r
                .Header(h => h.Row(10, row => row.Cell("Page")).Drawings(drawing =>
                    drawing.Line(new GridPoint(0, 0.5f), new GridPoint(2, 0.5f), stroke)))
                .Body(b => b.Row(15, row => row.Cell("First")).PageBreak()
                    .Row(25, row => row.Cell("Second")).Drawings(drawing =>
                        drawing.Line(new GridPoint(0, 0), new GridPoint(2, 2), stroke))))));
        var layout = document.CalculateLayout();
        Assert.Equal(2, layout.PageCount);
        var first = layout.Pages[0].Drawings;
        var second = layout.Pages[1].Drawings;
        Assert.Equal(first[0], second[0]);
        Assert.Equal(25, first[1].Clip!.Value.Bottom);
        Assert.Equal(25, second[1].Clip!.Value.Height);
        Assert.Equal(40, first[1].Y2 - first[1].Y1);
        Assert.Equal(40, second[1].Y2 - second[1].Y1);
    }

    [Fact]
    public void ThreeGroupLevelsKeepOnlyConsecutiveItemsAndRejectInternalBreaks()
    {
        var data = new[] { "ABC1", "ABC2", "ABD1", "AXY1" };
        var document = Document.Create(d => d.Page(p => p.Settings(s => s.Size(100, 100).Margins(0))
            .Columns(60).Report(r => r.BodyGrouped(data, group => group
                .Group(item => item[0], level => level.KeepTogether())
                .Group(item => item[1], level => level.Header(10, (row, context) => row.Cell(context.Key)))
                .Group(item => item[2], level => level.Footer(10, (row, context) => row.Cell(context.Items.Count)))
                .Body(10, (row, text) => row.Cell(text))))));
        var page = Assert.Single(document.Paginate().Pages);
        Assert.Equal(new[] { 1, 2, 3 }, page.Context!.GroupRanges.Select(g => g.Level).Distinct().Order());
        Assert.Equal(data, Values(page).Where(data.Contains));
        new PageBuilder(document.DefaultPage).PageBreakBefore(2);
        Assert.Throws<InvalidOperationException>(() => document.Paginate());
    }

    [Fact]
    public void IndependentEmptySubreportCanReserveRowsInsideARepeatingHeader()
    {
        var document = Document.Create(d => d.Page(p => p.Settings(s => s.Size(100, 40).Margins(0))
            .Columns(50, 50).Report(r => r
                .Header(h => h.Subreport(Array.Empty<int>(), s => s.Columns(1, 1)
                    .WhenEmpty(SubreportEmptyBehavior.Reserve)
                    .Header(header => header.Row(8, row => row.Cell("Empty")))
                    .Footer(footer => footer.Row(8, row => row.Cell("No entries")))))
                .Body(new[] { 1, 2, 3 }, 16, (row, value) => row.Cell(value)))));
        Assert.Equal(3, document.Paginate().PageCount);
        Assert.All(document.Paginate().Pages, page =>
        {
            Assert.Equal("Empty", page.FindCell("B1")!.Value);
            Assert.Equal("No entries", page.FindCell("B2")!.Value);
        });
    }

    private static IEnumerable<string> Values(Page page) => page.Cells.Select(c => c.Value?.ToString() ?? "");
}
