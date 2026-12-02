using PrintSharp.Cells;
using PrintSharp.Documents;

namespace PrintSharp.Fluent;

/// <summary>入力順を維持して、最大 3 階層の連続したグループを定義します。</summary>
public sealed class GroupBuilder<T> : IReportBody
{
    private readonly IEnumerable<T> _source;
    private readonly List<GroupLevelBuilder<T>> _levels = [];
    private readonly List<Action<PageBuilder, T, int>> _children = [];
    private Action<RowBuilder, T>? _body;
    private Func<T, bool>? _breakBefore;
    private float _height;

    internal GroupBuilder(IEnumerable<T> source) => _source = source;

    /// <summary>連続する同一キーを同じグループにまとめます。</summary>
    public GroupBuilder<T> Group<TKey>(Func<T, TKey> selectKey, Action<GroupLevelBuilder<T>> configure)
    {
        ArgumentNullException.ThrowIfNull(selectKey);
        ArgumentNullException.ThrowIfNull(configure);
        if (_levels.Count == 3) throw new InvalidOperationException("A report supports at most three grouping levels.");
        var comparer = EqualityComparer<TKey>.Default;
        var level = new GroupLevelBuilder<T>(item => selectKey(item),
            (left, right) => left is null || right is null ? left is null && right is null :
                comparer.Equals((TKey)left, (TKey)right));
        configure(level);
        _levels.Add(level);
        return this;
    }

    /// <summary>グループ内の明細を設定します。</summary>
    public GroupBuilder<T> Body(float height, Action<RowBuilder, T> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        _height = height;
        _body = configure;
        return this;
    }

    /// <summary>条件を満たす明細の前で改ページします。</summary>
    public GroupBuilder<T> BreakBefore(Func<T, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        _breakBefore = predicate;
        return this;
    }

    /// <summary>各明細の直後に子レポートを配置します。</summary>
    public GroupBuilder<T> BodySubreport<TChild>(
        Func<T, IEnumerable<TChild>> selectItems, Action<SubreportBuilder<TChild>> configure)
    {
        ArgumentNullException.ThrowIfNull(selectItems);
        ArgumentNullException.ThrowIfNull(configure);
        var child = new SubreportBuilder<TChild>();
        configure(child);
        _children.Add((page, item, parentRow) => child.Append(page, selectItems(item), parentRow));
        return this;
    }

    void IReportBody.Build(PageBuilder page)
    {
        var body = _body ?? throw new InvalidOperationException("Configure the report detail row with Body.");
        if (_levels.Count == 0)
        {
            foreach (var item in _source) AppendItem(page, body, item);
            return;
        }

        var items = _source.ToArray();
        var keys = _levels.Select(level => items.Select(level.SelectKey).ToArray()).ToArray();
        AppendGroups(page, body, items, keys, new int[_levels.Count], 0, 0, items.Length);
    }

    private void AppendGroups(PageBuilder page, Action<RowBuilder, T> body, T[] items,
        object?[][] keys, int[] groupIndices, int depth, int start, int end)
    {
        if (depth == _levels.Count)
        {
            for (int i = start; i < end; i++) AppendItem(page, body, items[i]);
            return;
        }

        var level = _levels[depth];
        for (int first = start; first < end;)
        {
            object? key = keys[depth][first];
            int last = first + 1;
            while (last < end && level.KeysEqual(key, keys[depth][last])) last++;

            int index = groupIndices[depth]++;
            var context = new GroupContext<T>(key, new ArraySegment<T>(items, first, last - first),
                new ArraySegment<T>(items, 0, first), depth + 1, index);
            int row = page.NextRow;
            if (level.Break && (depth == 0 || first > start)) page.PageBreak();
            if (level.HeaderBand is not null) page.AppendBand(b => level.HeaderBand(b, context));
            int headerEnd = page.NextRow;
            AppendGroups(page, body, items, keys, groupIndices, depth + 1, first, last);
            int footerStart = page.NextRow;
            if (level.FooterBand is not null)
            {
                int firstCell = page.Page.Cells.Count;
                page.AppendBand(b => level.FooterBand(b, context));
                for (int i = firstCell; i < page.Page.Cells.Count; i++)
                {
                    var cell = page.Page.Cells[i];
                    if (cell.Value is GroupSum sum && sum.Level == 0)
                        page.Page.Cells[i] = new Cell(cell.Row, cell.Column,
                            sum with { Level = depth + 1, Index = index, FullRowCount = footerStart - headerEnd },
                            cell.RowSpan, cell.ColumnSpan, cell.Type, cell.Style);
                }
            }
            page.Page.Bands.Add(new RowBand(row, headerEnd, footerStart, page.NextRow,
                level.Repeat, level.Keep, level.KeepHeader, level.KeepFooter, true, depth + 1, index));
            first = last;
        }
    }

    private void AppendItem(PageBuilder page, Action<RowBuilder, T> body, T item)
    {
        if (_breakBefore?.Invoke(item) == true) page.PageBreak();
        int row = page.NextRow;
        page.AppendRow(_height, r => body(r, item));
        foreach (var child in _children) child(page, item, row);
    }
}

/// <summary>グループのキーと入力データの範囲です。階層は 1 基準、番号は同じ階層内で 0 基準です。</summary>
public sealed record GroupContext<T>(
    object? Key, IReadOnlyList<T> Items, IReadOnlyList<T> ItemsBefore, int Level, int GroupIndex);

/// <summary>グループの見出し、末尾、改ページ規則を定義します。</summary>
public sealed class GroupLevelBuilder<T>
{
    internal GroupLevelBuilder(Func<T, object?> selectKey, Func<object?, object?, bool> keysEqual)
        => (SelectKey, KeysEqual) = (selectKey, keysEqual);

    internal Func<T, object?> SelectKey { get; }
    internal Func<object?, object?, bool> KeysEqual { get; }
    internal Action<PageBuilder, GroupContext<T>>? HeaderBand { get; private set; }
    internal Action<PageBuilder, GroupContext<T>>? FooterBand { get; private set; }
    internal bool Repeat { get; private set; }
    internal bool Keep { get; private set; }
    internal bool Break { get; private set; }
    internal bool KeepHeader { get; private set; }
    internal bool KeepFooter { get; private set; }

    /// <summary>見出しの複数行を設定します。</summary>
    public GroupLevelBuilder<T> Header(Action<PageBuilder, GroupContext<T>> configure) { HeaderBand = configure; return this; }

    /// <summary>見出しを 1 行設定します。</summary>
    public GroupLevelBuilder<T> Header(float height, Action<RowBuilder, GroupContext<T>> configure)
        => Header((page, group) => page.Row(height, row => configure(row, group)));

    /// <summary>末尾の複数行を設定します。</summary>
    public GroupLevelBuilder<T> Footer(Action<PageBuilder, GroupContext<T>> configure) { FooterBand = configure; return this; }

    /// <summary>末尾を 1 行設定します。</summary>
    public GroupLevelBuilder<T> Footer(float height, Action<RowBuilder, GroupContext<T>> configure)
        => Footer((page, group) => page.Row(height, row => configure(row, group)));

    /// <summary>グループの途中で改ページした場合に見出しを繰り返します。</summary>
    public GroupLevelBuilder<T> RepeatHeaderOnNextPage(bool enabled = true) { Repeat = enabled; return this; }

    /// <summary>グループの直前で改ページします。</summary>
    public GroupLevelBuilder<T> PageBreakBefore(bool enabled = true) { Break = enabled; return this; }

    /// <summary>グループが 1 ページに収まる場合は分割しません。</summary>
    public GroupLevelBuilder<T> KeepTogether(bool enabled = true) { Keep = enabled; return this; }

    /// <summary>見出しと先頭の明細を同じページに配置します。</summary>
    public GroupLevelBuilder<T> KeepHeaderWithDetail(bool enabled = true) { KeepHeader = enabled; return this; }

    /// <summary>末尾のバンドと直前の明細を同じページに配置します。</summary>
    public GroupLevelBuilder<T> KeepFooterWithDetail(bool enabled = true) { KeepFooter = enabled; return this; }
}
