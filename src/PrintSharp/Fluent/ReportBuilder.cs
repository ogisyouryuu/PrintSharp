using PrintSharp.Documents;
using PrintSharp.Layout;

namespace PrintSharp.Fluent;

/// <summary>繰り返しページヘッダー、明細、繰り返しページフッターを定義します。</summary>
public sealed class ReportBuilder
{
    private readonly Page _page;
    private readonly Page _header;
    private readonly Page _body;
    private readonly Page _footer;
    private IReportBody? _dataBody;

    internal ReportBuilder(Page page)
    {
        _page = page;
        int? columns = page.Columns.Count == 0 ? null : page.Columns.Max(c => c.Index) + 1;
        _header = new Page { Settings = page.Settings, SubreportColumnCount = columns };
        _body = new Page { Settings = page.Settings, SubreportColumnCount = columns };
        _footer = new Page { Settings = page.Settings, SubreportColumnCount = columns };
    }

    /// <summary>各ページに繰り返すヘッダーを設定します。</summary>
    public ReportBuilder Header(Action<PageBuilder> configure) => Configure(_header, configure);

    /// <summary>明細のグリッドを設定します。</summary>
    public ReportBuilder Body(Action<PageBuilder> configure)
    {
        _dataBody = null;
        return Configure(_body, configure);
    }

    /// <summary>データ 1 件につき 1 行の明細を設定します。</summary>
    public ReportBuilder Body<T>(IEnumerable<T> items, float rowHeight, Action<RowBuilder, T> configureRow)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(configureRow);
        _dataBody = new DataReportBody<T>(_body.Settings, items, rowHeight, configureRow);
        return this;
    }

    /// <summary>入力順で連続するキーごとに明細をグループ化します。</summary>
    public ReportBuilder BodyGrouped<T>(IEnumerable<T> items, Action<GroupBuilder<T>> configure)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(configure);
        var group = new GroupBuilder<T>(items);
        configure(group);
        _dataBody = group;
        return this;
    }

    /// <summary>直前の型付き明細定義にデータ駆動の改ページ条件を追加します。</summary>
    public ReportBuilder BreakBefore<T>(Func<T, bool> predicate)
    {
        GetBody<T>().BreakBefore(predicate);
        return this;
    }

    /// <summary>直前の型付き明細定義で、親行の後に子レポートを配置します。</summary>
    public ReportBuilder BodySubreport<TParent, TChild>(
        Func<TParent, IEnumerable<TChild>> selectItems, Action<SubreportBuilder<TChild>> configure)
    {
        GetBody<TParent>().BodySubreport(selectItems, configure);
        return this;
    }

    /// <summary>各ページに繰り返すフッターを設定します。</summary>
    public ReportBuilder Footer(Action<PageBuilder> configure) => Configure(_footer, configure);

    private DataReportBody<T> GetBody<T>() => _dataBody as DataReportBody<T>
        ?? throw new InvalidOperationException("First configure a data body of the same item type.");

    private ReportBuilder Configure(Page section, Action<PageBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        section.Rows.Clear();
        section.Cells.Clear();
        section.PageBreaks.Clear();
        section.Bands.Clear();
        section.Drawings.Clear();
        configure(new PageBuilder(section));
        if (section.Settings != _page.Settings || section.Columns.Count != 0 || section.Pagination is not null)
            throw new InvalidOperationException("Configure paper, columns and pagination on the report page, not inside a report section.");
        return this;
    }

    internal void Build()
    {
        if (_page.Rows.Count != 0 || _page.Cells.Count != 0)
            throw new InvalidOperationException("Report must occupy an empty logical page; put existing rows in Header, Body or Footer.");
        if (_dataBody is not null)
        {
            _body.Rows.Clear();
            _body.Cells.Clear();
            _body.PageBreaks.Clear();
            _body.Bands.Clear();
            _body.Drawings.Clear();
            _dataBody.Build(new PageBuilder(_body));
        }
        if (_header.PageBreaks.Count != 0 || _footer.PageBreaks.Count != 0)
            throw new InvalidOperationException("Page breaks must be inside the report body.");
        var page = new PageBuilder(_page);
        page.Append(_header);
        int header = page.NextRow;
        page.Append(_body);
        int footerStart = page.NextRow;
        page.Append(_footer);
        _page.Pagination = new PaginationSettings
        {
            HeaderRowCount = header,
            FooterRowCount = page.NextRow - footerStart
        };
    }
}

internal interface IReportBody
{
    void Build(PageBuilder page);
}
