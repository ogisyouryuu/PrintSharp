using PrintSharp.Documents;

namespace PrintSharp.Layout;

internal sealed class DrawingProjection
{
    private readonly Page _page;
    private readonly float[] _rowEdges;
    private readonly Entry[] _entries;
    private readonly int[] _maxEnds;

    private sealed record Entry(int Order, int Start, int End, CalculatedGridDrawing Drawing);

    internal DrawingProjection(Page page, bool usePointRowHeights)
    {
        _page = page;
        int rowCount = DocumentPaginator.GetRowCount(page);
        int colCount = Math.Max(page.Columns.Select(c => c.Index + 1).DefaultIfEmpty().Max(),
            page.Cells.Select(c => c.Column + c.ColumnSpan).DefaultIfEmpty().Max());
        var rows = page.Rows.ToDictionary(r => r.Index);
        var columns = page.Columns.ToDictionary(c => c.Index);
        _rowEdges = GetEdges(rowCount, row => rows.TryGetValue(row, out var definition)
            ? definition.GetLayoutHeight(usePointRowHeights) : page.Settings.DefaultRowHeight);
        var columnEdges = GetEdges(colCount, col => columns.TryGetValue(col, out var definition)
            ? definition.IsHidden ? 0 : definition.Width : page.Settings.DefaultColumnWidth);
        var (left, top) = (page.Settings.Margins.Left, page.Settings.Margins.Top);
        _entries = page.Drawings.Select((drawing, order) =>
        {
            if (!Enum.IsDefined(drawing.Kind))
                throw new InvalidOperationException("Invalid drawing kind.");
            if (rowCount == 0 || colCount == 0)
                throw new InvalidOperationException("Drawings require an existing grid.");
            var (from, to) = (drawing.From, drawing.To);
            float y1 = Position(_rowEdges, from.Row), y2 = Position(_rowEdges, to.Row);
            float x1 = Position(columnEdges, from.Column), x2 = Position(columnEdges, to.Column);
            int start = Math.Min(rowCount - 1, (int)MathF.Floor(Math.Min(from.Row, to.Row)));
            int end = Math.Max(start + 1, (int)MathF.Ceiling(Math.Max(from.Row, to.Row)));
            return new Entry(order, start, end,
                new CalculatedGridDrawing(drawing.Kind, x1 + left, y1 + top, x2 + left, y2 + top,
                    drawing.Stroke, drawing.Fill, null));
        }).OrderBy(d => d.Start).ToArray();
        _maxEnds = new int[_entries.Length];
        Index(0, _entries.Length);
    }

    internal IReadOnlyList<CalculatedGridDrawing> Project(IEnumerable<int> rows)
    {
        var results = new List<(int Order, CalculatedGridDrawing Drawing)>();
        using var enumerator = rows.GetEnumerator();
        if (!enumerator.MoveNext()) return [];
        int start = enumerator.Current, end = start + 1;
        float targetTop = _page.Settings.Margins.Top;
        while (enumerator.MoveNext())
        {
            int row = enumerator.Current;
            if (row == end) { end++; continue; }
            ProjectRun();
            start = row;
            end = row + 1;
        }
        ProjectRun();
        return results.OrderBy(r => r.Order).Select(r => r.Drawing).ToArray();

        void ProjectRun()
        {
            float top = _rowEdges[start] + _page.Settings.Margins.Top;
            float bottom = _rowEdges[end] + _page.Settings.Margins.Top;
            float offset = targetTop - top;
            if (bottom > top)
                AddMatches(0, _entries.Length);
            targetTop += bottom - top;

            void AddMatches(int left, int right)
            {
                if (left >= right) return;
                int mid = left + (right - left) / 2;
                if (_maxEnds[mid] <= start || _entries[left].Start >= end) return;
                AddMatches(left, mid);
                var entry = _entries[mid];
                if (entry.End > start && entry.Start < end)
                {
                    var drawing = entry.Drawing;
                    var bounds = drawing.Bounds;
                    LayoutRect? clip = null;
                    if (entry.Start < start || entry.End > end)
                    {
                        float padding = Math.Max(4, drawing.Stroke?.Width ?? 0);
                        clip = new LayoutRect(bounds.X - padding, targetTop, bounds.Width + 2 * padding, bottom - top);
                    }
                    results.Add((entry.Order, drawing with { Y1 = drawing.Y1 + offset, Y2 = drawing.Y2 + offset, Clip = clip }));
                }
                AddMatches(mid + 1, right);
            }
        }
    }

    private int Index(int first, int end)
    {
        if (first >= end) return 0;
        int mid = first + (end - first) / 2;
        return _maxEnds[mid] = Math.Max(_entries[mid].End, Math.Max(Index(first, mid), Index(mid + 1, end)));
    }

    private static float[] GetEdges(int count, Func<int, float> size)
    {
        var edges = new float[count + 1];
        for (int i = 0; i < count; i++) edges[i + 1] = edges[i] + size(i);
        return edges;
    }

    private static float Position(float[] edges, float coordinate)
    {
        if (!float.IsFinite(coordinate) || coordinate < 0 || coordinate > edges.Length - 1)
            throw new InvalidOperationException("A drawing point is outside its grid.");
        int index = (int)coordinate;
        return index == edges.Length - 1 ? edges[index] :
            edges[index] + (coordinate - index) * (edges[index + 1] - edges[index]);
    }
}
