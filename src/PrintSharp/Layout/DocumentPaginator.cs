using PrintSharp.Cells;
using PrintSharp.Documents;
using PrintSharp.Grid;

namespace PrintSharp.Layout;

/// <summary>論理グリッドから物理ページを生成します。</summary>
public sealed class DocumentPaginator
{
    /// <summary>既定のページ分割器です。</summary>
    public static DocumentPaginator Instance { get; } = new();

    /// <summary>セル結合を保持し、出力可能な物理ページを生成します。</summary>
    public Document Paginate(Document document) => Paginate(document, usePointRowHeights: false);

    internal Document Paginate(Document document, bool usePointRowHeights)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Pages.All(p => p.Pagination is null && p.PageBreaks.Count == 0 && p.Cells.All(c => !IsDeferred(c.Value))))
            return document;

        var result = CreateDocument(document);
        var contexts = new List<(Page Target, PageContext Context, bool NumberPages)>();
        foreach (var source in document.Pages)
        {
            int rowCount = GetRowCount(source);
            ValidateBreakRows(source, rowCount);
            var pagination = GetPagination(source, rowCount);
            var grid = new PageGrid(source, usePointRowHeights);
            if (pagination is null)
            {
                var target = source.Cells.Any(c => IsDeferred(c.Value))
                    ? grid.CopyPage(Enumerable.Range(0, rowCount)) : source;
                Add(target, new BodySlice(0, rowCount, [], []), 0);
                continue;
            }

            int header = pagination.HeaderRowCount;
            int footer = pagination.FooterRowCount;
            int bodyEnd = GetBodyEnd(rowCount, pagination);
            ValidateBreakRegion(source, header, bodyEnd);
            var plan = CreatePlan(source, rowCount, header, bodyEnd, usePointRowHeights, out float availableWidth);
            foreach (var slice in plan.Split(header))
            {
                var rows = Enumerable.Range(0, header).Concat(slice.Repeated)
                    .Concat(Enumerable.Range(slice.Start, slice.End - slice.Start))
                    .Concat(Enumerable.Range(bodyEnd, footer));
                var target = grid.CopyPage(rows);
                var bounds = GridLayoutEngine.Instance.CalculatePage(target, usePointRowHeights);
                if (!float.IsFinite(bounds.ContentWidth) || bounds.ContentWidth > availableWidth + 0.001f)
                    throw new InvalidOperationException("Report columns exceed the printable page width.");
                Add(target, slice, header);
            }

            void Add(Page target, BodySlice slice, int header)
            {
                var context = new PageContext
                {
                    SourcePage = source, CurrentPageNumber = contexts.Count + 1, PageCount = 0,
                    BodyRowOffset = slice.Start - header, BodyRowCount = slice.End - slice.Start,
                    GroupRanges = grid.WithGroupDetails(slice.Groups),
                    RepeatedBodyHeaderRows = slice.Repeated.Length,
                    DetailRows = grid.GetDetails(slice.Start, slice.End, header + slice.Repeated.Length)
                };
                result.Pages.Add(target);
                contexts.Add((target, context, pagination is not null));
            }
        }

        foreach (var (target, pending, numberPages) in contexts)
        {
            var context = pending with { PageCount = contexts.Count };
            if (numberPages)
            {
                target.PageNumber = context.CurrentPageNumber;
                string suffix = $"-{target.PageNumber}";
                string name = context.SourcePage.Name ?? string.Empty;
                target.Name = name[..Math.Min(name.Length, 31 - suffix.Length)] + suffix;
            }
            if (!ReferenceEquals(context.SourcePage, target))
            {
                target.Context = context;
                ResolveCells(target, context);
            }
        }
        return result;
    }

    /// <summary>論理グリッドを維持し、遅延値を明細全体に対して評価します。</summary>
    public Document ResolveLogicalPages(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var result = CreateDocument(document);
        foreach (var source in document.Pages)
        {
            int rows = GetRowCount(source);
            ValidateBreakRows(source, rows);
            var pagination = GetPagination(source, rows);
            int header = pagination?.HeaderRowCount ?? 0;
            int end = GetBodyEnd(rows, pagination);
            ValidateBreakRegion(source, header, end);
            var grid = new PageGrid(source, usePointRowHeights: false);
            var target = grid.CopyPage(Enumerable.Range(0, rows));
            target.Pagination = pagination;

            if (source.PageBreaks.Any(row => header < row && row < end))
            {
                var plan = CreatePlan(source, rows, header, end, usePointRowHeights: false, out _);
                foreach (var slice in plan.Split(header).Skip(1)) target.PageBreaks.Add(slice.Start);
            }

            var context = new PageContext
            {
                SourcePage = source, CurrentPageNumber = 1, PageCount = 1, IsContinuous = true,
                BodyRowOffset = 0, BodyRowCount = end - header,
                GroupRanges = grid.WithGroupDetails(source.Bands.Where(b => b.IsGroup).Select(b =>
                    new PageGroupRange(b.Level, b.Index, b.HeaderEnd, b.FooterStart - b.HeaderEnd))),
                DetailRows = grid.GetDetails(header, end, header)
            };
            target.Context = context;
            ResolveCells(target, context);
            result.Pages.Add(target);
        }
        return result;
    }

    private static void ValidateBreakRows(Page source, int rows)
    {
        if (source.PageBreaks.Count > 0 && source.PageBreaks.Max > rows)
            throw new InvalidOperationException("A page break is outside the page's row range.");
    }

    private static PaginationSettings? GetPagination(Page source, int rows)
        => source.Pagination ?? (source.PageBreaks.Any(r => r > 0 && r < rows) ? new PaginationSettings() : null);

    private static int GetBodyEnd(int rows, PaginationSettings? pagination)
    {
        int header = pagination?.HeaderRowCount ?? 0, footer = pagination?.FooterRowCount ?? 0;
        if (header < 0 || footer < 0 || (long)header + footer > rows)
            throw new InvalidOperationException("Pagination header/footer row counts exceed the page's row range.");
        return rows - footer;
    }

    private static void ValidateBreakRegion(Page source, int header, int bodyEnd)
    {
        if (source.PageBreaks.Any(row => row < header || row > bodyEnd))
            throw new InvalidOperationException("Page breaks must be inside the report body.");
    }

    private static ReportPagePlan CreatePlan(Page source, int rowCount, int header, int bodyEnd,
        bool usePointRowHeights, out float availableWidth)
    {
        foreach (var cell in source.Cells)
        {
            long end = (long)cell.Row + cell.RowSpan;
            if ((cell.Row < header && end > header) || (cell.Row < bodyEnd && end > bodyEnd))
                throw new InvalidOperationException("A merged cell crosses a header/body/footer boundary.");
        }
        var heights = GetRowHeights(source, rowCount, usePointRowHeights || source.UsePointRowHeights);
        var (width, height) = source.Settings.GetPaperSize();
        if (source.Settings.PaperKind != PaperKind.Customer && source.Settings.Orientation == PageOrientation.Landscape)
            (width, height) = (height, width);
        var margins = source.Settings.Margins;
        if (!float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0 ||
            !float.IsFinite(margins.Left) || !float.IsFinite(margins.Right) ||
            !float.IsFinite(margins.Top) || !float.IsFinite(margins.Bottom) ||
            margins.Left < 0 || margins.Right < 0 || margins.Top < 0 || margins.Bottom < 0)
            throw new InvalidOperationException("Automatic pagination requires finite positive paper dimensions and finite nonnegative margins.");
        availableWidth = width - margins.Left - margins.Right;
        double fixedHeight = heights.Take(header).Sum(h => (double)h) + heights.Skip(bodyEnd).Sum(h => (double)h);
        double available = height - margins.Top - margins.Bottom - fixedHeight;
        if (available < 0)
            throw new InvalidOperationException("Repeated header and footer exceed the printable page height.");
        return new ReportPagePlan(source, header, bodyEnd, heights, available);
    }

    private static Document CreateDocument(Document source)
    {
        var result = new Document { Metadata = source.Metadata with { }, Culture = source.Culture };
        result.Pages.Clear();
        return result;
    }

    private static bool IsDeferred(object? value) => value is PageValue or FormulaValue { Value: PageValue } or GroupSum;

    private static void ResolveCells(Page target, PageContext context)
    {
        var groups = context.GroupRanges.ToDictionary(g => (g.Level, g.GroupIndex));
        for (int i = 0; i < target.Cells.Count; i++)
        {
            var cell = target.Cells[i];
            if (!IsDeferred(cell.Value)) continue;
            var type = cell.Type;
            object? value;
            switch (cell.Value)
            {
                case PageValue deferred:
                    value = context.IsContinuous && deferred.ExcelFooterText is not null ? null : deferred.Resolve(context);
                    break;
                case FormulaValue { Value: PageValue deferred } formula:
                    value = formula with { Value = deferred.Resolve(context) };
                    break;
                case GroupSum sum:
                    if (sum.Level == 0)
                        throw new InvalidOperationException("SumGroupColumn requires a group footer.");
                    value = sum.Value is PageValue cached ? cached.Resolve(context) : sum.Value;
                    if (groups.TryGetValue((sum.Level, sum.Index), out var range) && range.RowCount == sum.FullRowCount)
                    {
                        int first = range.StartRow - context.BodyRowOffset + context.RepeatedBodyHeaderRows;
                        value = CreateSumValue(sum.Column, context.DetailRows, first, first + range.RowCount, value);
                    }
                    else
                    {
                        type = CellType.Text;
                    }
                    break;
                default:
                    continue;
            }
            if (value is CachedSum cachedSum)
            {
                value = cachedSum.Value;
                type = CellType.Text;
            }
            target.Cells[i] = new Cell(cell.Row, cell.Column, value, cell.RowSpan, cell.ColumnSpan, type, cell.Style);
        }
    }

    private sealed record CachedSum(object? Value);

    internal static object CreateSumValue(int column, IReadOnlyList<(int Start, int End)>? detailRows,
        int first, int end, object? cache)
    {
        string? formula = BuildSumFormula(column, detailRows, first, end);
        return formula is null ? new CachedSum(cache) : new FormulaValue(formula, cache);
    }

    private static string? BuildSumFormula(int column, IReadOnlyList<(int Start, int End)>? detailRows, int first, int end)
    {
        string letter = CellReference.ToColumnLetter(column);
        string Range(int start, int last) => $"{letter}{start + 1}:{letter}{last}";
        if (first == end) return "=0";
        if (detailRows is null) return $"=SUM({Range(first, end)})";
        var ranges = new List<string>();
        int low = 0, high = detailRows.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (detailRows[mid].End <= first) low = mid + 1;
            else high = mid;
        }
        int rangeLength = 0;
        for (int i = low; i < detailRows.Count && detailRows[i].Start < end; i++)
        {
            var range = detailRows[i];
            string reference = Range(Math.Max(first, range.Start), Math.Min(end, range.End));
            rangeLength += reference.Length + 1;
            if (rangeLength > 8192) return null;
            ranges.Add(reference);
        }
        if (ranges.Count == 0) return "=0";
        string formula = "=" + string.Join("+", ranges.Chunk(255).Select(chunk => $"SUM({string.Join(",", chunk)})"));
        return formula.Length <= 8192 ? formula : null;
    }

    internal static int GetRowCount(Page page) => Math.Max(
        page.Rows.Count == 0 ? 0 : page.Rows.Max(r => checked(r.Index + 1)),
        page.Cells.Count == 0 ? 0 : page.Cells.Max(c => checked(c.Row + c.RowSpan)));

    private static float[] GetRowHeights(Page page, int count, bool usePointRowHeights)
    {
        var lookup = page.Rows.ToDictionary(r => r.Index);
        var heights = new float[count];
        for (int r = 0; r < count; r++)
        {
            heights[r] = lookup.TryGetValue(r, out var row)
                ? row.GetLayoutHeight(usePointRowHeights) : page.Settings.DefaultRowHeight;
            if (!float.IsFinite(heights[r]) || heights[r] < 0)
                throw new InvalidOperationException("Pagination requires finite nonnegative row heights.");
        }
        return heights;
    }

    private sealed class PageGrid
    {
        private readonly Page _source;
        private readonly ILookup<int, Row> _rows;
        private readonly ILookup<int, Cell> _cells;
        private readonly bool[]? _detail;
        private readonly DrawingProjection? _projection;

        internal PageGrid(Page source, bool usePointRowHeights)
        {
            _source = source;
            if (source.Drawings.Count != 0)
                _projection = new DrawingProjection(source, usePointRowHeights || source.UsePointRowHeights);
            _rows = source.Rows.ToLookup(r => r.Index);
            _cells = source.Cells.ToLookup(c => c.Row);
            if (source.Bands.Any(b => b.IsGroup))
            {
                var events = new int[GetRowCount(source) + 1];
                foreach (var band in source.Bands.Where(b => b.IsGroup))
                {
                    events[band.Start]++;
                    events[band.HeaderEnd]--;
                    events[band.FooterStart]++;
                    events[band.End]--;
                }
                _detail = new bool[events.Length - 1];
                int excluded = 0;
                for (int i = 0; i < _detail.Length; i++) _detail[i] = (excluded += events[i]) == 0;
            }
        }

        internal IReadOnlyList<PageGroupRange> WithGroupDetails(IEnumerable<PageGroupRange> groups)
            => groups.Select(group => group with
            {
                DetailRanges = GetDetails(group.StartRow, group.StartRow + group.RowCount, group.StartRow)!
                    .Select(r => new PageRowRange(r.Start, r.End - r.Start)).ToArray()
            }).ToArray();

        internal IReadOnlyList<(int Start, int End)>? GetDetails(int start, int end, int targetStart)
        {
            if (_detail is null) return null;
            var ranges = new List<(int, int)>();
            int offset = targetStart - start;
            for (int i = start; i < end;)
            {
                if (!_detail[i]) { i++; continue; }
                int first = i++;
                while (i < end && _detail[i]) i++;
                ranges.Add((first + offset, i + offset));
            }
            return ranges;
        }

        internal Page CopyPage(IEnumerable<int> rows)
        {
            var target = new Page(_source.Name, _source.PageNumber)
            {
                Settings = _source.Settings, UsePointRowHeights = _source.UsePointRowHeights,
                ProjectedDrawings = _projection?.Project(rows) ?? _source.ProjectedDrawings
            };
            foreach (var col in _source.Columns)
                target.Columns.Add(new Column(col.Index, col.Width, col.DefaultStyle) { IsHidden = col.IsHidden });
            int index = 0;
            foreach (int original in rows)
            {
                foreach (var row in _rows[original])
                    target.Rows.Add(new Row(index, row.Height, row.DefaultStyle)
                    {
                        IsHidden = row.IsHidden,
                        PointHeightScale = row.PointHeightScale
                    });
                foreach (var cell in _cells[original])
                    target.Cells.Add(new Cell(index, cell.Column, cell.Value, cell.RowSpan, cell.ColumnSpan, cell.Type, cell.Style));
                index++;
            }
            return target;
        }
    }
}
