using PrintSharp.Cells;
using PrintSharp.Fluent;
using PrintSharp.Styles;

namespace PrintSharp.Excel;

/// <summary>テンプレートの繰り返し行に対するバインド後の処理を登録します。</summary>
public sealed class TemplateHooks
{
    private readonly List<Action<TemplateRowContext, object>> _callbacks = [];

    /// <summary>指定した型に代入できるアイテムの行に処理を登録します。</summary>
    public TemplateHooks Row<TItem>(Action<TemplateRowContext, TItem> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        _callbacks.Add((row, item) => { if (item is TItem typed) configure(row, typed); });
        return this;
    }

    internal bool HasCallbacks => _callbacks.Count != 0;

    internal void Apply(TemplateRowContext row, object item)
    {
        try
        {
            foreach (var callback in _callbacks) callback(row, item);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Template row hook failed in worksheet '{row.WorksheetName}', collection '{row.CollectionName}', item index {row.Index}.", ex);
        }
    }
}

/// <summary>繰り返し行の値とスタイルを編集します。インデックスは展開元コレクション内の 0 基準です。</summary>
public sealed class TemplateRowContext
{
    private readonly TemplateCellContext[] _cells;
    private readonly IReadOnlyList<CompiledCell> _definitions;
    private readonly int _count;

    internal TemplateRowContext(string worksheetName, string collectionName, int index, int count,
        IReadOnlyList<CompiledCell> definitions, Cell[] cells)
    {
        WorksheetName = worksheetName;
        CollectionName = collectionName;
        Index = index;
        _count = count;
        _definitions = definitions;
        _cells = cells.Select(cell => new TemplateCellContext(cell)).ToArray();
    }

    /// <summary>テンプレートのシート名です。</summary>
    public string WorksheetName { get; }
    /// <summary>展開元コレクションのパスです。</summary>
    public string CollectionName { get; }
    /// <summary>展開元の行番号です。</summary>
    public int Index { get; }
    /// <summary>展開元コレクションの先頭行の場合は true です。</summary>
    public bool IsFirst => Index == 0;
    /// <summary>展開元コレクションの最終行の場合は true です。</summary>
    public bool IsLast => Index == _count - 1;

    /// <summary>この行を出力グリッドと集計範囲から除外します。</summary>
    public void Hide() => IsHidden = true;

    /// <summary>指定した 0 基準の列にあるセルを取得します。</summary>
    public TemplateCellContext Cell(int column)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(column);
        return _cells.FirstOrDefault(c => c.BoundCell.Column == column)
            ?? throw new InvalidOperationException($"Column {column} has no template cell.");
    }

    /// <summary>プレースホルダー名で一意に特定できるセルを取得します。</summary>
    public TemplateCellContext Cell(string placeholder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(placeholder);
        TemplateCellContext? found = null;
        for (int i = 0; i < _definitions.Count; i++)
        {
            if (!_definitions[i].Parts.Any(p => p.Binding?.Path == placeholder ||
                (p.CollectionRootBinding?.Path == CollectionName && p.ItemBinding?.Path == placeholder)))
                continue;
            if (found is not null)
                throw new InvalidOperationException($"Placeholder '{placeholder}' matches multiple cells.");
            found = _cells[i];
        }
        return found ?? throw new InvalidOperationException($"Placeholder '{placeholder}' has no template cell.");
    }

    /// <summary>行内のすべてのテンプレートセルにスタイルを適用します。</summary>
    public TemplateRowContext Style(Action<StyleBuilder> configure)
    {
        foreach (var cell in _cells) cell.Style(configure);
        return this;
    }

    internal bool IsHidden { get; private set; }
    internal IEnumerable<Cell> Cells => _cells.Select(c => c.BoundCell);
}

/// <summary>テンプレートセルの値とスタイルを編集します。</summary>
public sealed class TemplateCellContext
{
    internal TemplateCellContext(Cell cell) => BoundCell = cell;
    internal Cell BoundCell { get; private set; }

    /// <summary>バインド後の値を取得します。</summary>
    public object? CurrentValue => BoundCell.Value;

    /// <summary>セルを指定した値に置き換えます。</summary>
    public TemplateCellContext Value(object? value)
    {
        var cell = BoundCell;
        BoundCell = new Cell(cell.Row, cell.Column, value, cell.RowSpan, cell.ColumnSpan, CellType.Text, cell.Style);
        return this;
    }

    /// <summary>セルを指定した文字列に置き換えます。</summary>
    public TemplateCellContext Text(string? text) => Value(text);

    /// <summary>テンプレートのスタイルに変更を重ねます。</summary>
    public TemplateCellContext Style(Action<StyleBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var cell = BoundCell;
        var previous = cell.Style ?? CellStyle.Default;
        var builder = new StyleBuilder { BaseFont = previous.Font };
        configure(builder);
        BoundCell = new Cell(cell.Row, cell.Column, cell.Value, cell.RowSpan, cell.ColumnSpan,
            cell.Type, previous.MergeWith(builder.Build()));
        return this;
    }
}
