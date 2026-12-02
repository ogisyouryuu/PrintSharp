using PrintSharp.Documents;

namespace PrintSharp.Layout;

internal sealed class ReportPagePlan
{
    private const double Tolerance = 0.001;
    private readonly int _bodyEnd;
    private readonly double _available;
    private readonly double[] _heights;
    private readonly double[] _repeatHeights;
    private readonly int[] _requiredEnds;
    private readonly ILookup<int, RowBand> _bandsAt;
    private readonly HashSet<int> _breaks;
    private readonly List<RowBand> _active = [];

    internal ReportPagePlan(Page source, int header, int bodyEnd, float[] heights, double available)
    {
        _bodyEnd = bodyEnd;
        _available = available;
        _heights = new double[heights.Length + 1];
        for (int i = 0; i < heights.Length; i++) _heights[i + 1] = _heights[i] + heights[i];

        _requiredEnds = Enumerable.Range(1, heights.Length).ToArray();
        int[] conflicts = new int[heights.Length];
        foreach (var cell in source.Cells)
        {
            int end = cell.Row + cell.RowSpan;
            _requiredEnds[cell.Row] = Math.Max(_requiredEnds[cell.Row], end);
            conflicts[cell.Row] = Math.Max(conflicts[cell.Row], end);
        }

        var mergedThrough = new int[heights.Length];
        int lastMergedRow = header;
        for (int row = header; row < bodyEnd; row++)
            mergedThrough[row] = lastMergedRow = Math.Max(lastMergedRow, conflicts[row]);

        var bands = source.Bands.Where(b => b.Start >= header && b.End <= bodyEnd).ToArray();
        _bandsAt = bands.GroupBy(b => b.Start)
            .SelectMany(group => group.OrderByDescending(b => b.End).ThenBy(b => b.Level))
            .ToLookup(b => b.Start);
        _repeatHeights = new double[heights.Length + 1];
        foreach (var band in bands)
        {
            if (band.KeepTogether) conflicts[band.Start] = Math.Max(conflicts[band.Start], band.End);
            if (band.KeepHeader)
                AddRequired(band.Start, Math.Min(band.End, band.HeaderEnd + 1));
            if (band.KeepFooter && band.FooterStart > band.Start && band.FooterStart < band.End)
                AddRequired(band.FooterStart - 1, band.End);
            if (band.RepeatHeader && band.HeaderEnd > band.Start)
            {
                AddRequired(band.Start, band.HeaderEnd);
                if (mergedThrough[band.HeaderEnd - 1] > band.HeaderEnd)
                    throw new InvalidOperationException("A merged cell crosses a repeating band header.");
                double height = Height(band.Start, band.HeaderEnd);
                _repeatHeights[band.HeaderEnd] += height;
                _repeatHeights[band.End] -= height;
            }
        }

        for (int row = header + 1; row < bodyEnd; row++)
            _repeatHeights[row] += _repeatHeights[row - 1];

        _breaks = source.PageBreaks.Where(r => header < r && r < bodyEnd).ToHashSet();
        int conflictEnd = header;
        for (int row = header; row < bodyEnd; row++)
        {
            if (_breaks.Contains(row) && row < conflictEnd)
                throw new InvalidOperationException($"The page break before row {row} splits a merged cell or a kept report band.");
            conflictEnd = Math.Max(conflictEnd, conflicts[row]);
        }

        void AddRequired(int start, int end)
        {
            _requiredEnds[start] = Math.Max(_requiredEnds[start], end);
            conflicts[start] = Math.Max(conflicts[start], end);
        }
    }

    internal IEnumerable<BodySlice> Split(int header)
    {
        int start = header;
        do
        {
            var repeated = _active.Where(b => b.RepeatHeader && b.Start < start &&
                b.HeaderEnd <= start && start < b.End)
                .SelectMany(b => Enumerable.Range(b.Start, b.HeaderEnd - b.Start)).Distinct().ToArray();
            double capacity = _available - repeated.Sum(r => Height(r, r + 1));
            int end = start;
            while (end < _bodyEnd && (end == start || !_breaks.Contains(end)))
            {
                int unitEnd = CloseRequired(end, end + 1);
                for (int row = end; row < unitEnd; row++)
                {
                    foreach (var band in _bandsAt[row])
                    {
                        if (!band.KeepTogether) continue;
                        int keptEnd = CloseRequired(end, Math.Max(unitEnd, band.End));
                        if (Height(end, keptEnd) <= _available - _repeatHeights[end] + Tolerance)
                            unitEnd = keptEnd;
                    }
                }
                double needed = Height(start, unitEnd);
                if (needed > capacity + Tolerance)
                {
                    if (end == start)
                        throw new InvalidOperationException($"Body row group starting at row {end} exceeds the printable page height.");
                    break;
                }
                end = unitEnd;
            }

            var groups = new List<PageGroupRange>();
            foreach (var band in _active) AddGroup(band);
            _active.RemoveAll(b => b.End <= end);
            for (int row = start; row < end; row++)
            {
                foreach (var band in _bandsAt[row])
                {
                    AddGroup(band);
                    if (band.End > end) _active.Add(band);
                }
            }

            yield return new BodySlice(start, end, repeated, groups);
            start = end;

            void AddGroup(RowBand band)
            {
                int first = Math.Max(start, band.HeaderEnd);
                int last = Math.Min(end, band.FooterStart);
                if (band.IsGroup && first < last)
                    groups.Add(new PageGroupRange(band.Level, band.Index, first, last - first));
            }
        } while (start < _bodyEnd);
    }

    private int CloseRequired(int start, int end)
    {
        for (int row = start; row < end; row++) end = Math.Max(end, _requiredEnds[row]);
        return end;
    }

    private double Height(int start, int end) => _heights[end] - _heights[start];
}

internal sealed record BodySlice(int Start, int End, int[] Repeated, IReadOnlyList<PageGroupRange> Groups);
