using PrintSharp.Documents;
using PrintSharp.Fluent;
using PrintSharp.Styles;
using BorderStyle = PrintSharp.Styles.BorderStyle;

namespace PrintSharp.WinForms.Demo;

internal static class StructuredReports
{
    private const string AmountFormat = "#,##0";

    public static Document Grouped(IReadOnlyList<StayRecord> records)
    {
        // 連続するキーがグループになるため、呼び出し側で並べ替えます。
        var sorted = records.OrderBy(item => item.Nights).ThenBy(item => item.Number).ToArray();
        return Create("宿泊一覧（グループ小計）", report => report
            .Header(header => Header(header, "宿泊一覧（グループ小計）"))
            .BodyGrouped(sorted, groups => groups
                .Group(item => item.Nights, level => level
                    .Header(24, (row, group) => row.Cell($"宿泊数：{group.Key} 泊", c =>
                        c.ColumnSpan(4).Background("#E8EEF6").Font("Meiryo", 10, true).Padding(4)))
                    .Footer(24, (row, group) =>
                    {
                        row.Cell("グループ小計", c => c.ColumnSpan(2).Bold());
                        row.Cell(group.Items.Count);
                        row.Cell(c => c.SumGroupColumn(3, group.Items.Sum(item => item.Amount))
                            .Format(AmountFormat).AlignRight().Bold());
                    })
                    .RepeatHeaderOnNextPage()
                    .PageBreakBefore()
                    .KeepHeaderWithDetail()
                    .KeepFooterWithDetail())
                .Body(28, Detail))
            .Footer(footer => Footer(footer, records.Sum(item => item.Amount))));
    }

    public static Document WithSubreports(IReadOnlyList<StayRecord> records)
    {
        return Create("宿泊一覧（子レポート）", report => report
            .Header(header => Header(header, "宿泊一覧（子レポート）"))
            .Body(records, 24, Detail)
            .BodySubreport<StayRecord, Charge>(
                item => item.Nights <= 1 ? [] :
                    Enumerable.Range(1, item.Nights).Select(n => new Charge(n, item.UnitPrice)),
                child => child.Columns(1, 3)
                    .Header(header => header.Row(18, row => row.Cell("宿泊料金明細",
                        c => c.ColumnSpan(3).Background("#EDF4F6").Font("Meiryo", 9, true))))
                    .WhenEmpty(SubreportEmptyBehavior.Hide)
                    .KeepWithParent()
                    .KeepTogether()
                    .Body(18, (row, charge) =>
                    {
                        row.Cell($"第 {charge.Night} 泊");
                        row.Cell("宿泊料金");
                        row.Cell(charge.Amount, c => c.Format(AmountFormat).AlignRight());
                    })
                    // 最初の宿泊料金だけ、さらに 1 段下の内訳を表示します。
                    .BodySubreport(charge => charge.Night == 1 ? new[] { charge.Amount } : [],
                        nested => nested.Columns(1, 2).Body(16, (row, amount) =>
                        {
                            row.Cell("うち宿泊基本料", c => c.Font("Meiryo", 8).Color("#51616A"));
                            row.Cell(amount, c => c.Format(AmountFormat).AlignRight());
                        })))
            .Footer(footer => Footer(footer, records.Sum(item => item.Amount))));
    }

    private static Document Create(string title, Action<ReportBuilder> configure)
        => Document.Create(d => d.Title(title).Author("PrintSharp Demo").Page("宿泊一覧", page => page
            .Settings(s => s.PaperKind(PaperKind.A4).Margins(24))
            .Columns(48, 170, 148, 118)
            .Report(configure)));

    private static void Header(PageBuilder header, string title) => header
        .Row(38, row => row.Cell(title, c => c.ColumnSpan(4).Font("Meiryo", 16, true)))
        .Row(24, row =>
        {
            foreach (string value in new[] { "No.", "宿泊者", "客室 / 内訳", "金額 (円)" })
                row.Cell(value, c => c.Font("Meiryo", 9, true).Background("#E8EEF6").Padding(3));
        })
        .Drawings(d => d.Line(new GridPoint(0, 1.95f), new GridPoint(4, 1.95f),
            new BorderLine(BorderStyle.Thin, ColorSpec.FromHex("#466A83"), 1)));

    private static void Detail(RowBuilder row, StayRecord item)
    {
        row.DefaultStyle(s => s.Font("Meiryo", 9).Padding(3));
        row.Cell(item.Number);
        row.Cell(item.Guest);
        row.Cell(item.Room);
        row.Cell(item.Amount, c => c.Format(AmountFormat).AlignRight());
    }

    private static void Footer(PageBuilder footer, decimal total) => footer.Row(26, row =>
    {
        row.Cell(PageValue.PageNumbers, c => c.ColumnSpan(2));
        row.Cell("総合計", c => c.Bold());
        row.Cell(total, c => c.Format(AmountFormat).AlignRight().Bold());
    });

    private sealed record Charge(int Night, decimal Amount);
}
