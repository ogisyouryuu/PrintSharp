using ClosedXML.Excel;
using PrintSharp.Cells;
using PrintSharp.Documents;
using PrintSharp.Grid;
using PrintSharp.Styles;
using System.Text.RegularExpressions;

namespace PrintSharp.Excel;

/// <summary>
/// Excel 模板解析与数据填充引擎。
/// 支持将现有 Excel 模板读取为 PrintSharp 网格文档，并支持基于占位符（{{Property}}）的数据绑定与行展开。
/// </summary>
public sealed partial class ExcelTemplateParser
{
    private static readonly Regex PlaceholderRegex = CreatePlaceholderRegex();
    private readonly ITemplateValueResolver _valueResolver;

    [GeneratedRegex(@"\{\{([^}]+)\}\}")]
    private static partial Regex CreatePlaceholderRegex();

    /// <summary>
    /// 获取全局默认模板解析器单例。
    /// </summary>
    public static ExcelTemplateParser Instance { get; } = new();

    /// <summary>
    /// 指定した値 Resolver を使用する Excel テンプレート解析器を作成します。
    /// </summary>
    /// <param name="valueResolver">テンプレート データのアクセスに使用する Resolver。<see langword="null"/> の場合は既定の POCO / Dictionary Resolver を使用します。</param>
    public ExcelTemplateParser(ITemplateValueResolver? valueResolver = null)
    {
        _valueResolver = new CompositeTemplateValueResolver(valueResolver ?? new DefaultTemplateValueResolver());
    }

    /// <summary>
    /// 解析 Excel 模板文件为 PrintSharp <see cref="Document"/> 网格模型。
    /// </summary>
    /// <param name="filePath">Excel 文件绝对或相对路径。</param>
    /// <param name="options">渲染与尺寸转换选项（可选）。</param>
    /// <returns>解析后的通用网格文档。</returns>
    public Document Parse(string filePath, ExcelRenderOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        using var workbook = new XLWorkbook(filePath);
        return ParseWorkbook(workbook, options);
    }

    /// <summary>
    /// 从数据流中解析 Excel 模板为 PrintSharp <see cref="Document"/> 网格模型。
    /// </summary>
    /// <param name="stream">包含 Excel 数据的输入流。</param>
    /// <param name="options">渲染与尺寸转换选项（可选）。</param>
    /// <returns>解析后的通用网格文档。</returns>
    public Document Parse(Stream stream, ExcelRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var workbook = new XLWorkbook(stream);
        return ParseWorkbook(workbook, options);
    }

    /// <summary>
    /// 将 ClosedXML <see cref="XLWorkbook"/> 转换为 PrintSharp <see cref="Document"/>。
    /// </summary>
    public Document ParseWorkbook(XLWorkbook workbook, ExcelRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        options ??= ExcelRenderOptions.Default;

        var document = new Document();
        document.Pages.Clear(); // 清空默认初始页

        // 读取文档元数据
        document.Metadata = new DocumentMetadata
        {
            Title = workbook.Properties.Title,
            Author = workbook.Properties.Author,
            Subject = workbook.Properties.Subject,
            Keywords = workbook.Properties.Keywords
        };

        int pageNumber = 1;
        foreach (var ws in workbook.Worksheets)
        {
            var page = ParseWorksheet(ws, pageNumber++, options);
            document.Pages.Add(page);
        }

        if (document.Pages.Count == 0)
        {
            document.AddPage("Sheet1");
        }

        return document;
    }

    /// <summary>
    /// 解析单个工作表为 PrintSharp <see cref="Page"/>。
    /// </summary>
    public Page ParseWorksheet(IXLWorksheet ws, int pageNumber = 1, ExcelRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(ws);
        options ??= ExcelRenderOptions.Default;

        var page = new Page(ws.Name, pageNumber)
        {
            Settings = new PageSettings
            {
                Orientation = ws.PageSetup.PageOrientation == XLPageOrientation.Landscape
                    ? PageOrientation.Landscape
                    : PageOrientation.Portrait
            }
        };

        var rangeUsed = ws.RangeUsed();
        if (rangeUsed is null)
        {
            return page;
        }

        int firstCol = rangeUsed.FirstColumn().ColumnNumber();
        int lastCol = rangeUsed.LastColumn().ColumnNumber();
        int firstRow = rangeUsed.FirstRow().RowNumber();
        int lastRow = rangeUsed.LastRow().RowNumber();

        // 1. 读取列定义（列宽）
        for (int c = firstCol; c <= lastCol; c++)
        {
            var xlCol = ws.Column(c);
            float width = (float)(xlCol.Width / options.ColumnWidthScale);
            page.Columns.Add(new Column(c - 1, width) { IsHidden = xlCol.IsHidden });
        }

        // 2. 读取行定义（行高）
        for (int r = firstRow; r <= lastRow; r++)
        {
            var xlRow = ws.Row(r);
            float height = (float)(xlRow.Height / options.RowHeightScale);
            page.Rows.Add(new Row(r - 1, height) { IsHidden = xlRow.IsHidden, PointHeightScale = options.RowHeightScale });
        }

        // 3. 构建合并单元格映射表
        // key: (startRow, startCol), value: (rowSpan, colSpan)
        var mergedOrigins = new Dictionary<(int Row, int Col), (int RowSpan, int ColSpan)>();
        var mergedSecondaryCells = new HashSet<(int Row, int Col)>();

        foreach (var mRange in ws.MergedRanges)
        {
            int startR = mRange.RangeAddress.FirstAddress.RowNumber - 1;
            int startC = mRange.RangeAddress.FirstAddress.ColumnNumber - 1;
            int endR = mRange.RangeAddress.LastAddress.RowNumber - 1;
            int endC = mRange.RangeAddress.LastAddress.ColumnNumber - 1;

            int rowSpan = endR - startR + 1;
            int colSpan = endC - startC + 1;

            mergedOrigins[(startR, startC)] = (rowSpan, colSpan);

            for (int r = startR; r <= endR; r++)
            {
                for (int c = startC; c <= endC; c++)
                {
                    if (r != startR || c != startC)
                    {
                        mergedSecondaryCells.Add((r, c));
                    }
                }
            }
        }

        // 4. 读取单元格内容与样式
        for (int r = firstRow; r <= lastRow; r++)
        {
            for (int c = firstCol; c <= lastCol; c++)
            {
                int rIdx = r - 1;
                int cIdx = c - 1;

                // 跳过合并区域中的从属非左上角单元格
                if (mergedSecondaryCells.Contains((rIdx, cIdx)))
                {
                    continue;
                }

                var xlCell = ws.Cell(r, c);
                int rowSpan = 1;
                int colSpan = 1;

                if (mergedOrigins.TryGetValue((rIdx, cIdx), out var span))
                {
                    rowSpan = span.RowSpan;
                    colSpan = span.ColSpan;
                }

                var (value, cellType) = ExtractCellValue(xlCell);
                var style = ExtractCellStyle(xlCell, ws.Workbook.Theme);

                var cell = new Cell(rIdx, cIdx, value, rowSpan, colSpan, cellType, style);
                page.SetCell(cell);
            }
        }

        return page;
    }

    /// <summary>
    /// 读取 Excel 模板文件，填充数据模型后生成新的 PrintSharp <see cref="Document"/>。
    /// </summary>
    /// <param name="templatePath">模板文件路径。</param>
    /// <param name="data">数据源对象（支持 POCO、Dictionary、匿名对象等）。</param>
    /// <param name="options">渲染选项（可选）。</param>
    /// <returns>填充数据后的网格文档。</returns>
    public Document Render(string templatePath, object? data, ExcelRenderOptions? options = null)
    {
        using var stream = File.OpenRead(templatePath);
        return Render(stream, data, options);
    }

    /// <summary>
    /// 读取 Excel 模板流，填充数据模型后生成新的 PrintSharp <see cref="Document"/>。
    /// 支持单个占位符（例如 {{Customer.Name}}）及集合重复行展开（例如 {{#Items}} 或 {{Items.Prop}}）。
    /// </summary>
    /// <param name="templateStream">模板输入流。</param>
    /// <param name="data">数据源对象。</param>
    /// <param name="options">渲染选项（可选）。</param>
    /// <returns>填充数据后的网格文档。</returns>
    public Document Render(Stream templateStream, object? data, ExcelRenderOptions? options = null)
    {
        var compiledTemplate = CompileTemplate(templateStream, options);
        return Render(compiledTemplate, data, options);
    }

    internal CompiledTemplate CompileTemplate(Stream templateStream, ExcelRenderOptions? options = null)
    {
        return CompileTemplate(Parse(templateStream, options));
    }

    internal Document Render(CompiledTemplate compiledTemplate, object? data, ExcelRenderOptions? options = null,
        TemplateHooks? hooks = null)
    {
        if (data is null) return compiledTemplate.Document;

        var renderedDoc = new Document
        {
            Metadata = compiledTemplate.Document.Metadata
        };
        renderedDoc.Pages.Clear();

        foreach (var compiledPage in compiledTemplate.Pages)
        {
            var renderedPage = RenderPageData(compiledPage, data, hooks);
            renderedDoc.Pages.Add(renderedPage);
        }

        return renderedDoc;
    }

    /// <summary>
    /// 绑定完整数据集合并启用自动报表分页。每个工作表须包含一行集合明细，之前/之后的行分别作为重复页头/页尾。
    /// </summary>
    public Document RenderReport(string templatePath, object data, PageSettings settings,
        string collectionName, ExcelRenderOptions? options)
        => RenderReport(templatePath, data, settings, collectionName, options, hooks: null);

    /// <summary>明細を展開し、行フックを適用してから自動ページ分割を設定します。</summary>
    public Document RenderReport(string templatePath, object data, PageSettings settings,
        string collectionName = "Items", ExcelRenderOptions? options = null, Action<TemplateHooks>? hooks = null)
    {
        TemplateHooks? configuredHooks = null;
        if (hooks is not null)
        {
            configuredHooks = new TemplateHooks();
            hooks(configuredHooks);
        }
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(collectionName);
        var compiled = CompileTemplate(Parse(templatePath, options));
        var definitions = new List<PaginationSettings>();
        foreach (var page in compiled.Pages)
        {
            var collections = page.Rows.Select(r => (Row: r.Key, Collection: FindCollectionReference(r.Value, data)))
                .Where(r => r.Collection is not null).ToArray();
            var repeated = collections.Where(r => r.Collection!.Value.CollectionName == collectionName).ToArray();
            if (repeated.Length != 1 || collections.Any(r => r.Collection!.Value.CollectionName != collectionName &&
                r.Collection.Value.Items.Take(2).Count() != 1))
                throw new InvalidOperationException("A report template must contain exactly one repeating row for the specified collection per worksheet.");
            int row = repeated[0].Row;
            if (page.Page.Cells.Any(c => c.Row <= row && c.Row + c.RowSpan > row && c.RowSpan > 1))
                throw new InvalidOperationException("A report template's repeating row cannot participate in a vertical merged cell.");
            definitions.Add(new PaginationSettings
            {
                HeaderRowCount = row - page.Rows.Count(r => r.Key < row && IsPageBreakRow(r.Value)),
                FooterRowCount = page.MaxRow - row - page.Rows.Count(r => r.Key > row && IsPageBreakRow(r.Value))
            });
        }
        var document = Render(compiled, data, options, configuredHooks);
        for (int i = 0; i < document.Pages.Count; i++)
        {
            document.Pages[i].Settings = settings;
            document.Pages[i].Pagination = definitions[i];
        }
        return document;
    }

    private static CompiledTemplate CompileTemplate(Document document)
    {
        var registry = new TemplateBindingRegistry();
        var pages = new List<CompiledPage>(document.Pages.Count);

        foreach (var page in document.Pages)
        {
            var rows = page.Cells
                .GroupBy(cell => cell.Row)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<CompiledCell>)group
                        .Select(cell => CompileCell(cell, registry))
                        .ToArray());
            pages.Add(new CompiledPage(page, rows));
        }

        return new CompiledTemplate(document, pages);
    }

    private static CompiledCell CompileCell(Cell cell, TemplateBindingRegistry registry)
    {
        if (cell.Value is not string text || !text.Contains("{{", StringComparison.Ordinal))
        {
            return new CompiledCell(cell, null, null, null, Array.Empty<CompiledTemplatePart>());
        }

        var trimmedText = text.Trim();
        var singleMatch = PlaceholderRegex.Match(trimmedText);
        TemplateBinding? singleBinding = null;
        if (singleMatch.Success && singleMatch.Value == trimmedText)
        {
            singleBinding = registry.GetOrAdd(singleMatch.Groups[1].Value.Trim());
        }

        TemplateBinding? singleCollectionRootBinding = null;
        TemplateBinding? singleItemBinding = null;
        if (singleBinding is { Segments.Length: > 1 })
        {
            singleCollectionRootBinding = registry.GetOrAdd(singleBinding.Segments[0]);
            singleItemBinding = registry.GetOrAdd(string.Join('.', singleBinding.Segments.Skip(1)));
        }

        var parts = new List<CompiledTemplatePart>();
        var matches = PlaceholderRegex.Matches(text);
        var currentIndex = 0;
        foreach (Match match in matches)
        {
            if (match.Index > currentIndex)
            {
                parts.Add(new CompiledTemplatePart(
                    text[currentIndex..match.Index], null, null, null));
            }

            var path = match.Groups[1].Value.Trim();
            var binding = registry.GetOrAdd(path);
            TemplateBinding? collectionRootBinding = null;
            TemplateBinding? itemBinding = null;
            if (binding.Segments.Length > 1)
            {
                collectionRootBinding = registry.GetOrAdd(binding.Segments[0]);
                itemBinding = registry.GetOrAdd(string.Join('.', binding.Segments.Skip(1)));
            }

            parts.Add(new CompiledTemplatePart(null, binding, collectionRootBinding, itemBinding));
            currentIndex = match.Index + match.Length;
        }

        if (currentIndex < text.Length)
        {
            parts.Add(new CompiledTemplatePart(text[currentIndex..], null, null, null));
        }

        return new CompiledCell(cell, singleBinding, singleCollectionRootBinding, singleItemBinding, parts);
    }

    private static bool IsPageBreakRow(IReadOnlyList<CompiledCell> cells)
        => cells.Any(c => c.Cell.Value is string text && text.Trim() == "{{#PageBreak}}");

    private Page RenderPageData(CompiledPage compiledPage, object data, TemplateHooks? hooks)
    {
        var templatePage = compiledPage.Page;
        var newPage = new Page(templatePage.Name, templatePage.PageNumber)
        {
            Settings = templatePage.Settings,
            UsePointRowHeights = hooks?.HasCallbacks == true || compiledPage.Rows.Values.Any(IsPageBreakRow)
        };

        // 复制列定义
        foreach (var col in templatePage.Columns)
        {
            newPage.Columns.Add(new Column(col.Index, col.Width, col.DefaultStyle) { IsHidden = col.IsHidden });
        }

        // 分组单元格按行处理
        var rowLookup = templatePage.Rows.ToDictionary(r => r.Index);

        int targetRow = 0;
        int maxTemplateRow = compiledPage.MaxRow;

        for (int r = 0; r <= maxTemplateRow; r++)
        {
            var templateRow = rowLookup.GetValueOrDefault(r);
            if (!compiledPage.Rows.TryGetValue(r, out var cellsInRow) || cellsInRow.Count == 0)
            {
                if (templateRow is not null)
                {
                    newPage.Rows.Add(new Row(targetRow, templateRow.Height, templateRow.DefaultStyle)
                    {
                        PointHeightScale = templateRow.PointHeightScale
                    });
                }
                targetRow++;
                continue;
            }

            if (IsPageBreakRow(cellsInRow))
            {
                if (cellsInRow.Any(c => c.Cell.Value is not (null or "") &&
                    (c.Cell.Value is not string text || text.Trim() != "{{#PageBreak}}")) ||
                    HasVerticalMerge(r))
                    throw new InvalidOperationException("A page break marker occupies a row without other content or vertical merges.");
                newPage.PageBreaks.Add(targetRow);
                continue;
            }

            float rowHeight = templateRow?.Height ?? templatePage.Settings.DefaultRowHeight;
            float pointHeightScale = templateRow?.PointHeightScale ?? 1f;
            // 检查该行是否包含集合重复占位符（例如包含 "Items.Name" 且 data 中具有 Items 集合）
            var collectionRef = FindCollectionReference(cellsInRow, data);
            if (collectionRef is not null)
            {
                var (collectionName, items) = collectionRef.Value;
                if (hooks?.HasCallbacks == true)
                {
                    var entries = items.ToArray();
                    for (int index = 0; index < entries.Length; index++)
                    {
                        var item = entries[index];
                        var cells = cellsInRow.Select(c => BindCellWithItemContext(c, targetRow, item, collectionName, data)).ToArray();
                        var row = new TemplateRowContext(templatePage.Name, collectionName, index, entries.Length, cellsInRow, cells);
                        hooks.Apply(row, item);
                        if (row.IsHidden)
                        {
                            if (HasVerticalMerge(r))
                                throw new InvalidOperationException($"Cannot hide a vertically merged row in worksheet '{templatePage.Name}', collection '{collectionName}', item index {index}.");
                            continue;
                        }
                        newPage.Rows.Add(new Row(targetRow++, rowHeight) { PointHeightScale = pointHeightScale });
                        foreach (var cell in row.Cells) newPage.Cells.Add(cell);
                    }
                }
                else
                {
                    foreach (var item in items)
                    {
                        newPage.Rows.Add(new Row(targetRow, rowHeight) { PointHeightScale = pointHeightScale });
                        foreach (var compiledCell in cellsInRow)
                            newPage.Cells.Add(BindCellWithItemContext(compiledCell, targetRow, item, collectionName, data));
                        targetRow++;
                    }
                }
            }
            else
            {
                // 普通行，替换普通占位符
                newPage.Rows.Add(new Row(targetRow, rowHeight) { PointHeightScale = pointHeightScale });

                foreach (var compiledCell in cellsInRow)
                {
                    var boundCell = BindCellGeneral(compiledCell, targetRow, data);
                    newPage.Cells.Add(boundCell);
                }
                targetRow++;
            }
        }

        return newPage;

        bool HasVerticalMerge(int row) => templatePage.Cells.Any(c =>
            c.RowSpan > 1 && c.Row <= row && row < c.Row + c.RowSpan);
    }

    private (string CollectionName, IEnumerable<object> Items)? FindCollectionReference(
        IReadOnlyList<CompiledCell> cells, object rootData)
    {
        foreach (var compiledCell in cells)
        {
            foreach (var part in compiledCell.Parts)
            {
                if (part.Binding is null || part.CollectionRootBinding is null)
                {
                    continue;
                }

                if (TryResolveCollection(rootData, part.CollectionRootBinding, out var items))
                {
                    return (part.CollectionRootBinding.Path, items);
                }
            }
        }
        return null;
    }

    private Cell BindCellWithItemContext(
        CompiledCell compiledCell, int targetRow, object item, string collectionName, object rootData)
    {
        var cell = compiledCell.Cell;
        object? val = cell.Value;
        if (cell.Value is string && compiledCell.HasPlaceholders)
        {
            if (compiledCell.SingleBinding is not null)
            {
                var binding = compiledCell.SingleBinding;
                var useItemBinding = binding.Segments.Length > 1 &&
                    string.Equals(compiledCell.SingleCollectionRootBinding?.Path, collectionName, StringComparison.Ordinal);
                val = ResolveBinding(useItemBinding ? item : rootData,
                    useItemBinding ? compiledCell.SingleItemBinding! : binding);
            }
            else
            {
                var values = new List<object?>();
                foreach (var part in compiledCell.Parts)
                {
                    if (part.Literal is not null)
                    {
                        values.Add(part.Literal);
                        continue;
                    }

                    if (part.Binding is null)
                    {
                        continue;
                    }

                    var useItemBinding = part.Binding.Segments.Length > 1 &&
                        string.Equals(part.CollectionRootBinding?.Path, collectionName, StringComparison.Ordinal);
                    var binding = useItemBinding ? part.ItemBinding! : part.Binding;
                    var value = ResolveBinding(useItemBinding ? item : rootData, binding);
                    values.Add(value);
                }

                val = ComposeValues(values);
            }
        }

        return new Cell(targetRow, cell.Column, val, cell.RowSpan, cell.ColumnSpan, cell.Type, cell.Style);
    }

    private Cell BindCellGeneral(CompiledCell compiledCell, int targetRow, object rootData)
    {
        var cell = compiledCell.Cell;
        object? val = cell.Value;
        if (cell.Value is string && compiledCell.HasPlaceholders)
        {
            // 如果整个单元格仅为一个占位符如 "{{Total}}"，保留其原始数据类型（如数字、日期等）
            if (compiledCell.SingleBinding is not null)
            {
                val = ResolveBinding(rootData, compiledCell.SingleBinding);
            }
            else
            {
                var values = new List<object?>();
                foreach (var part in compiledCell.Parts)
                {
                    if (part.Literal is not null)
                    {
                        values.Add(part.Literal);
                    }
                    else if (part.Binding is not null)
                    {
                        values.Add(ResolveBinding(rootData, part.Binding));
                    }
                }

                val = ComposeValues(values);
            }
        }

        return new Cell(targetRow, cell.Column, val, cell.RowSpan, cell.ColumnSpan, cell.Type, cell.Style);
    }

    private static object ComposeValues(IReadOnlyList<object?> values)
    {
        if (values.Any(v => v is PageValue))
            return new PageValue(context => string.Concat(values.Select(v =>
                (v is PageValue pageValue ? pageValue.Resolve(context) : v)?.ToString() ?? string.Empty)));
        return string.Concat(values.Select(v => v?.ToString() ?? string.Empty));
    }

    private object? ResolveBinding(object? data, TemplateBinding binding)
    {
        return ((ICompiledTemplateValueResolver)_valueResolver).Resolve(data, binding);
    }

    private bool TryResolveCollection(object? data, TemplateBinding binding, out IEnumerable<object> items)
    {
        return ((ICompiledTemplateValueResolver)_valueResolver).TryResolveCollection(data, binding, out items);
    }

    private static (object? Value, CellType Type) ExtractCellValue(IXLCell xlCell)
    {
        if (xlCell.HasFormula)
        {
            return (xlCell.FormulaA1, CellType.Formula);
        }

        if (xlCell.IsEmpty())
        {
            return (null, CellType.Blank);
        }

        return xlCell.DataType switch
        {
            XLDataType.Boolean => (xlCell.GetBoolean(), CellType.Text),
            XLDataType.Number => (xlCell.GetDouble(), CellType.Text),
            XLDataType.DateTime => (xlCell.GetDateTime(), CellType.Text),
            XLDataType.TimeSpan => (xlCell.GetTimeSpan(), CellType.Text),
            _ => (xlCell.GetString(), CellType.Text)
        };
    }

    private static CellStyle ExtractCellStyle(IXLCell xlCell, IXLTheme theme)
    {
        var xlStyle = xlCell.Style;

        // 字体
        var font = new FontSpec(
            family: xlStyle.Font.FontName,
            size: (float)xlStyle.Font.FontSize,
            bold: xlStyle.Font.Bold,
            italic: xlStyle.Font.Italic,
            underline: xlStyle.Font.Underline != XLFontUnderlineValues.None,
            strikeThrough: xlStyle.Font.Strikethrough);

        // 前景色
        ColorSpec? foreColor = null;
        if (xlStyle.Font.FontColor.ColorType == XLColorType.Color)
        {
            var c = xlStyle.Font.FontColor.Color;
            foreColor = ColorSpec.FromRgba(c.R, c.G, c.B, c.A);
        }

        // 背景色
        ColorSpec? backColor = null;
        if (xlStyle.Fill.PatternType != XLFillPatternValues.None)
        {
            var foreground = ConvertColor(xlStyle.Fill.PatternColor, theme);
            var background = ConvertColor(xlStyle.Fill.BackgroundColor, theme);
            backColor = xlStyle.Fill.PatternType == XLFillPatternValues.Solid
                ? foreground ?? background
                : background ?? foreground;
        }

        // 对齐
        var hAlign = xlStyle.Alignment.Horizontal switch
        {
            XLAlignmentHorizontalValues.Left => HorizontalAlignment.Left,
            XLAlignmentHorizontalValues.Center => HorizontalAlignment.Center,
            XLAlignmentHorizontalValues.Right => HorizontalAlignment.Right,
            XLAlignmentHorizontalValues.Justify => HorizontalAlignment.Justify,
            _ => HorizontalAlignment.General
        };

        var vAlign = xlStyle.Alignment.Vertical switch
        {
            XLAlignmentVerticalValues.Top => VerticalAlignment.Top,
            XLAlignmentVerticalValues.Center => VerticalAlignment.Middle,
            XLAlignmentVerticalValues.Bottom => VerticalAlignment.Bottom,
            _ => VerticalAlignment.Middle
        };

        // 边框
        var border = new BorderSpec(
            top: ConvertBorder(xlStyle.Border.TopBorder, xlStyle.Border.TopBorderColor),
            bottom: ConvertBorder(xlStyle.Border.BottomBorder, xlStyle.Border.BottomBorderColor),
            left: ConvertBorder(xlStyle.Border.LeftBorder, xlStyle.Border.LeftBorderColor),
            right: ConvertBorder(xlStyle.Border.RightBorder, xlStyle.Border.RightBorderColor));

        return new CellStyle
        {
            Font = font,
            ForeColor = foreColor,
            BackColor = backColor,
            HorizontalAlignment = hAlign,
            VerticalAlignment = vAlign,
            WrapText = xlStyle.Alignment.WrapText,
            Format = string.IsNullOrEmpty(xlStyle.NumberFormat.Format) ? null : xlStyle.NumberFormat.Format,
            Border = border
        };
    }

    private static ColorSpec? ConvertColor(XLColor color, IXLTheme theme)
    {
        if (!color.HasValue)
        {
            return null;
        }

        System.Drawing.Color value;
        switch (color.ColorType)
        {
            case XLColorType.Color:
                value = color.Color;
                break;
            case XLColorType.Theme:
                value = ApplyTint(theme.ResolveThemeColor(color.ThemeColor).Color, color.ThemeTint);
                break;
            case XLColorType.Indexed:
                if (!XLColor.IndexedColors.TryGetValue(color.Indexed, out var indexedColor))
                {
                    return null;
                }
                value = indexedColor.Color;
                break;
            default:
                return null;
        }

        return value.A > 0
            ? ColorSpec.FromRgba(value.R, value.G, value.B, value.A)
            : null;
    }

    private static System.Drawing.Color ApplyTint(System.Drawing.Color color, double tint)
    {
        if (tint == 0)
        {
            return color;
        }

        static int Adjust(byte component, double amount) =>
            (int)Math.Round(amount < 0
                ? component * (1 + amount)
                : component * (1 - amount) + 255 * amount,
                MidpointRounding.AwayFromZero);

        return System.Drawing.Color.FromArgb(
            color.A,
            Adjust(color.R, tint),
            Adjust(color.G, tint),
            Adjust(color.B, tint));
    }

    private static BorderLine? ConvertBorder(XLBorderStyleValues style, XLColor color)
    {
        if (style == XLBorderStyleValues.None) return null;

        var bStyle = style switch
        {
            XLBorderStyleValues.Thin => BorderStyle.Thin,
            XLBorderStyleValues.Medium => BorderStyle.Medium,
            XLBorderStyleValues.Dashed => BorderStyle.Dashed,
            XLBorderStyleValues.Dotted => BorderStyle.Dotted,
            XLBorderStyleValues.Thick => BorderStyle.Thick,
            XLBorderStyleValues.Double => BorderStyle.Double,
            XLBorderStyleValues.Hair => BorderStyle.Hair,
            _ => BorderStyle.Thin
        };

        ColorSpec? cSpec = null;
        if (color.ColorType == XLColorType.Color)
        {
            var c = color.Color;
            cSpec = ColorSpec.FromRgba(c.R, c.G, c.B, c.A);
        }

        return new BorderLine(bStyle, cSpec);
    }
}
