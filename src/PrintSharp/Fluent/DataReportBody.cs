using PrintSharp.Documents;

namespace PrintSharp.Fluent;

internal sealed class DataReportBody<T> : IReportBody
{
    private readonly List<T> _items = [];
    private readonly Page _rows;
    private readonly List<Action<PageBuilder, T, int>> _children = [];
    private Func<T, bool>? _breakBefore;

    internal DataReportBody(PageSettings settings, IEnumerable<T> items, float height, Action<RowBuilder, T> configure)
    {
        _rows = new Page { Settings = settings };
        var builder = new PageBuilder(_rows);
        foreach (var item in items)
        {
            _items.Add(item);
            builder.AppendRow(height, row => configure(row, item));
        }
    }

    internal void BreakBefore(Func<T, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        _breakBefore = predicate;
    }

    internal void BodySubreport<TChild>(Func<T, IEnumerable<TChild>> selectItems, Action<SubreportBuilder<TChild>> configure)
    {
        ArgumentNullException.ThrowIfNull(selectItems);
        ArgumentNullException.ThrowIfNull(configure);
        var child = new SubreportBuilder<TChild>();
        configure(child);
        _children.Add((page, item, parentRow) => child.Append(page, selectItems(item), parentRow));
    }

    public void Build(PageBuilder page)
    {
        if (_children.Count == 0)
        {
            if (_breakBefore is not null)
                for (int i = 0; i < _items.Count; i++)
                    if (_breakBefore(_items[i])) _rows.PageBreaks.Add(i);
            page.Append(_rows);
            return;
        }

        var cellsByRow = _rows.Cells.ToLookup(c => c.Row);
        int mergedEnd = 0;
        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (_breakBefore?.Invoke(item) == true) page.PageBreak();
            int start = page.NextRow;
            var row = _rows.Rows[i];
            var cells = cellsByRow[i];
            page.AppendDetail(row, cells);
            foreach (var cell in cells) mergedEnd = Math.Max(mergedEnd, i + cell.RowSpan);
            foreach (var child in _children) child(page, item, start);
            if (page.NextRow > start + 1 && mergedEnd > i + 1)
                throw new InvalidOperationException("A subreport cannot interrupt a vertical merge in its parent detail.");
        }
    }
}
