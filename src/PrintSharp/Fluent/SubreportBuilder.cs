using PrintSharp.Documents;
using PrintSharp.Layout;

namespace PrintSharp.Fluent;

/// <summary>親ページの列グリッドに配置する子レポートを定義します。</summary>
public sealed class SubreportBuilder<T>
{
    private Action<PageBuilder>? _header;
    private Action<PageBuilder>? _footer;
    private Action<PageBuilder, T>? _body;
    private readonly List<Action<PageBuilder, T, int?>> _children = [];
    private int _startColumn;
    private int? _columnCount;
    private SubreportEmptyBehavior _whenEmpty;
    private bool _repeatHeader;
    private bool _keepTogether;
    private bool _keepWithParent;

    /// <summary>ローカル列 0 の配置先と、使用できる列数を指定します。</summary>
    public SubreportBuilder<T> Columns(int startColumn, int columnCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(startColumn);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columnCount);
        (_startColumn, _columnCount) = (startColumn, columnCount);
        return this;
    }

    /// <summary>子レポートの見出しを定義します。</summary>
    public SubreportBuilder<T> Header(Action<PageBuilder> configure) { _header = configure; return this; }

    /// <summary>子データ 1 件につき 1 行の明細を定義します。</summary>
    public SubreportBuilder<T> Body(float height, Action<RowBuilder, T> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        _body = (page, item) => page.AppendRow(height, row => configure(row, item));
        _bodyIsBlock = false;
        return this;
    }

    /// <summary>子データ 1 件につき複数行の明細を定義します。</summary>
    public SubreportBuilder<T> Body(Action<PageBuilder, T> configure)
    {
        _body = configure;
        _bodyIsBlock = true;
        return this;
    }

    private bool _bodyIsBlock;

    /// <summary>子レポート末尾の行を定義します。</summary>
    public SubreportBuilder<T> Footer(Action<PageBuilder> configure) { _footer = configure; return this; }

    /// <summary>子データが空の場合の表示を指定します。</summary>
    public SubreportBuilder<T> WhenEmpty(SubreportEmptyBehavior behavior)
    {
        if (!Enum.IsDefined(behavior)) throw new ArgumentOutOfRangeException(nameof(behavior));
        _whenEmpty = behavior;
        return this;
    }

    /// <summary>子レポートの見出しを継続ページでも表示します。</summary>
    public SubreportBuilder<T> RepeatHeaderOnNextPage(bool enabled = true) { _repeatHeader = enabled; return this; }

    /// <summary>子レポートが 1 ページに収まる場合は分割しません。</summary>
    public SubreportBuilder<T> KeepTogether(bool enabled = true) { _keepTogether = enabled; return this; }

    /// <summary>親明細行と子レポートの先頭を同じページに配置します。</summary>
    public SubreportBuilder<T> KeepWithParent(bool enabled = true) { _keepWithParent = enabled; return this; }

    /// <summary>各子明細の後に、さらに子レポートを展開します。</summary>
    public SubreportBuilder<T> BodySubreport<TChild>(
        Func<T, IEnumerable<TChild>> selectItems, Action<SubreportBuilder<TChild>> configure)
    {
        ArgumentNullException.ThrowIfNull(selectItems);
        ArgumentNullException.ThrowIfNull(configure);
        var child = new SubreportBuilder<TChild>();
        configure(child);
        _children.Add((page, item, parentRow) => child.Append(page, selectItems(item), parentRow));
        return this;
    }

    internal void Append(PageBuilder parent, IEnumerable<T> items, int? parentRow)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (parent.Page.SubreportDepth >= 8)
            throw new InvalidOperationException("Subreports support at most eight levels.");
        using var enumerator = items.GetEnumerator();
        bool hasItems = enumerator.MoveNext();
        if (!hasItems && _whenEmpty == SubreportEmptyBehavior.Hide) return;

        int? available = parent.Page.SubreportColumnCount;
        if (available is null && parent.Page.Columns.Count > 0)
            available = parent.Page.Columns.Max(c => c.Index) + 1;
        int? width = _columnCount ?? (available - _startColumn);
        if (available is { } max && (width <= 0 || (long)_startColumn + width > max))
            throw new InvalidOperationException("The subreport exceeds its parent grid.");

        var block = new Page
        {
            Settings = parent.Page.Settings, SubreportDepth = parent.Page.SubreportDepth + 1,
            SubreportColumnCount = width
        };
        var page = new PageBuilder(block);
        if (_header is not null) page.AppendBand(_header);
        int headerEnd = page.NextRow;
        if (hasItems)
        {
            if (_body is null) throw new InvalidOperationException("A subreport with data requires a body.");
            do
            {
                T item = enumerator.Current;
                int row = page.NextRow;
                if (_bodyIsBlock) page.AppendBand(b => _body(b, item));
                else _body(page, item);
                foreach (var child in _children) child(page, item, row < page.NextRow ? row : null);
            } while (enumerator.MoveNext());
        }
        int footerStart = page.NextRow;
        if (_footer is not null) page.AppendBand(_footer);
        int end = page.EndRow;
        if (end == 0) return;
        if (width is { } limit && (block.Cells.Any(c => (long)c.Column + c.ColumnSpan > limit) ||
            block.Drawings.Any(d => d.From.Column < 0 || d.To.Column < 0 || d.From.Column > limit || d.To.Column > limit)))
            throw new InvalidOperationException("A subreport cell exceeds its declared column span.");

        block.Bands.Add(new RowBand(0, headerEnd, footerStart, end, _repeatHeader, _keepTogether, true, false));
        int start = parent.NextRow;
        parent.Append(block, _startColumn);
        if (_keepWithParent && parentRow is { } first)
        {
            int keepEnd = start + Math.Min(end, headerEnd + 1);
            parent.Page.Bands.Add(new RowBand(first, keepEnd, keepEnd, keepEnd, false, false, true, false));
        }
    }
}

/// <summary>子データが空の場合の表示方法です。</summary>
public enum SubreportEmptyBehavior
{
    /// <summary>子レポートを省略します。</summary>
    Hide,
    /// <summary>見出しと末尾の行を表示します。</summary>
    Reserve
}
