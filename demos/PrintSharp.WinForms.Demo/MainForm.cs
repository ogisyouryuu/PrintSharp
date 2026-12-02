using PrintSharp.Documents;
using PrintSharp.Excel;
using PrintSharp.Html;
using PrintSharp.Image;
using PrintSharp.Pdf;
using PrintSharp.Windows;
using PrintSharp.Word;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Printing;

namespace PrintSharp.WinForms.Demo;

public sealed class MainForm : Form
{
    private readonly BindingSource _source = new();
    private readonly DataGridView _grid = new() { Dock = DockStyle.Fill, AutoGenerateColumns = false, AllowUserToAddRows = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
    private readonly PrintPreviewControl _preview = new() { Dock = DockStyle.Fill, AutoZoom = true, UseAntiAlias = true };
    private readonly ComboBox _report = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly TextBox _serviceAddress = new() { Text = MicroserviceDemoClient.DefaultEndpoint, Width = 300 };
    private readonly Label _status = new() { AutoSize = true, Padding = new Padding(8) };
    private readonly NumericUpDown _page = new() { Minimum = 1, Maximum = 1, Width = 60 };
    private PrintDocument? _printDocument;

    public MainForm()
    {
        Text = "PrintSharp · WinForms Demo";
        Width = 1450;
        Height = 950;
        MinimumSize = new Size(1000, 650);
        Font = new Font("Microsoft YaHei UI", 9);
        var tools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8), WrapContents = true };
        _report.Items.AddRange(["1. 代码生成宿泊列表", "2. Excel 模板套用列表", "3. 日本酒店领收书（模板）", "4. 日本酒店请求书（模板）", "5. DataSet 数据绑定", "6. 自动分页报表（不同明细行高）", "7. 混合语言备注（中日韩阿拉伯文）", "8. 按住宿晚数分组与小计", "9. 子报表（住宿收费明细）"]);
        _report.SelectedIndex = 0;
        tools.Controls.Add(_report);
        AddButton(tools, "导出 Excel", () => Export("xlsx", "Excel 工作簿", (document, path) => document.SaveAsExcel(path)));
        AddButton(tools, "导出 PDF", () => Export("pdf", "PDF 文件", (document, path) => document.SaveAsPdf(path)));
        AddButton(tools, "导出 HTML", () => Export("html", "HTML 文件", (document, path) => document.SaveAsHtml(path)));
        AddButton(tools, "导出 PNG", () => ExportImages("png", "PNG 图片"));
        AddButton(tools, "导出 WebP", () => ExportImages("webp", "WebP 图片"));
        AddButton(tools, "导出 Word", () => Export("docx", "Word 文档", (document, path) => document.SaveAsDocx(path)));
        AddButton(tools, "打印（生成预览）", GeneratePreview);
        AddButton(tools, "重置 100 行", ResetData);
        AddButton(tools, "打开模板目录", () => { TemplateFactory.EnsureTemplates(); Process.Start(new ProcessStartInfo(TemplateFactory.DirectoryPath) { UseShellExecute = true }); });
        tools.Controls.Add(new Label { Text = "API 地址", AutoSize = true, Padding = new Padding(4, 7, 0, 0) });
        tools.Controls.Add(_serviceAddress);
        AddAsyncButton(tools, "微服务生成 PDF", () => GenerateFromMicroservice(true));
        AddAsyncButton(tools, "微服务生成 Excel", () => GenerateFromMicroservice(false));
        tools.Controls.Add(new Label { Text = "预览页", AutoSize = true, Padding = new Padding(0, 7, 0, 0) });
        tools.Controls.Add(_page);
        _page.ValueChanged += (_, _) => _preview.StartPage = (int)_page.Value - 1;
        _report.SelectedIndexChanged += (_, _) => { UpdateReportColumns(); ClearPreview(); };
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, Size = new Size(1400, 800), SplitterDistance = 650 };
        split.Panel1.Controls.Add(_grid);
        split.Panel2.Controls.Add(_preview);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        footer.Controls.Add(_status);
        Controls.Add(split);
        Controls.Add(footer);
        Controls.Add(tools);
        AddColumn(nameof(StayRecord.Number), "编号");
        AddColumn(nameof(StayRecord.Guest), "宿泊者");
        AddColumn(nameof(StayRecord.Room), "客室");
        AddColumn(nameof(StayRecord.Date), "宿泊日", "yyyy/MM/dd");
        AddColumn(nameof(StayRecord.Nights), "泊数");
        AddColumn(nameof(StayRecord.UnitPrice), "单价", "N0");
        AddColumn(nameof(StayRecord.Amount), "金额", "N0", true);
        AddColumn(nameof(StayRecord.Memo), "备注 Memo");
        _grid.Columns[^1].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        _grid.Columns[^1].FillWeight = 400;
        UpdateReportColumns();
        _grid.DataSource = _source;
        _grid.DataError += (_, e) => { e.ThrowException = false; _status.Text = "输入格式不正确，请检查日期或数值。"; };
        _grid.CellValueChanged += (_, _) => { _grid.Invalidate(); ClearPreview(); };
        ResetData();
    }

    private void AddColumn(string property, string title, string? format = null, bool readOnly = false)
    {
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            DataPropertyName = property,
            HeaderText = title,
            ReadOnly = readOnly,
            DefaultCellStyle = new DataGridViewCellStyle { Format = format ?? "" }
        });
    }

    private void UpdateReportColumns()
    {
        bool multilingual = (ReportKind)_report.SelectedIndex == ReportKind.Multilingual;
        foreach (DataGridViewColumn column in _grid.Columns)
        {
            column.Visible = column.DataPropertyName switch
            {
                nameof(StayRecord.Memo) => multilingual,
                nameof(StayRecord.Date) or nameof(StayRecord.Nights) or nameof(StayRecord.UnitPrice) or nameof(StayRecord.Amount) => !multilingual,
                _ => true
            };
        }
        _grid.AutoSizeRowsMode = multilingual ? DataGridViewAutoSizeRowsMode.DisplayedCells : DataGridViewAutoSizeRowsMode.None;
    }

    private void AddButton(FlowLayoutPanel panel, string text, Action action)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += (_, _) =>
        {
            try { action(); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "操作失败", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        };
        panel.Controls.Add(button);
    }

    private void AddAsyncButton(FlowLayoutPanel panel, string text, Func<Task> action)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += async (_, _) =>
        {
            button.Enabled = false;
            try { await action(); }
            catch (Exception ex)
            {
                _status.Text = "微服务调用失败。";
                MessageBox.Show(this, ex.Message, "微服务调用失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { button.Enabled = true; }
        };
        panel.Controls.Add(button);
    }

    private void ResetData()
    {
        _source.DataSource = new BindingList<StayRecord>(StayRecord.CreateSamples());
        ClearPreview();
    }

    private Document BuildDocument()
    {
        return ReportService.Build((ReportKind)_report.SelectedIndex, GetRecords());
    }

    private StayRecord[] GetRecords()
    {
        if (!_grid.EndEdit()) throw new InvalidOperationException("请先修正表格中的输入。");
        _source.EndEdit();
        var records = _grid.Rows.Cast<DataGridViewRow>().Where(r => !r.IsNewRow).Select(r => (StayRecord)r.DataBoundItem!).ToArray();
        if (records.Any(x => x.Nights <= 0 || x.UnitPrice < 0 || string.IsNullOrWhiteSpace(x.Guest)))
            throw new InvalidOperationException("宿泊者不能为空，泊数须大于 0，单价不能为负数。");
        if (records.Length == 0) throw new InvalidOperationException("请先输入至少一行数据。");
        return records;
    }

    private async Task GenerateFromMicroservice(bool pdf)
    {
        var records = GetRecords();
        using var dialog = new SaveFileDialog
        {
            Filter = pdf ? "PDF 文件|*.pdf" : "Excel 工作簿|*.xlsx",
            FileName = $"PrintSharp-Microservice-{DateTime.Now:yyyyMMdd-HHmmss}.{(pdf ? "pdf" : "xlsx")}",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        _status.Text = $"正在调用 {_serviceAddress.Text.Trim()} …";
        byte[] result = await MicroserviceDemoClient.GenerateAsync(_serviceAddress.Text, records, pdf);
        await File.WriteAllBytesAsync(dialog.FileName, result);
        _status.Text = $"微服务已生成文件：{dialog.FileName}";
    }

    private void Export(string extension, string fileType, Action<Document, string> save)
    {
        var document = BuildDocument();
        using var dialog = new SaveFileDialog
        {
            Filter = $"{fileType}|*.{extension}",
            FileName = $"{(ReportKind)_report.SelectedIndex}-{DateTime.Now:yyyyMMdd-HHmmss}.{extension}"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        save(document, dialog.FileName);
        _status.Text = $"已导出 {PrintSharp.Layout.GridLayoutEngine.Instance.CalculateDocument(document).PageCount} 页：{dialog.FileName}";
    }

    private void ExportImages(string extension, string fileType)
    {
        var document = BuildDocument();
        using var dialog = new FolderBrowserDialog { Description = $"选择 {fileType} 的保存目录", UseDescriptionForTitle = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string fileName = $"{(ReportKind)_report.SelectedIndex}-{Guid.NewGuid():N}.{extension}";
        var paths = document.SavePageImages(Path.Combine(dialog.SelectedPath, fileName));
        _status.Text = paths.Count > 0 ? $"已导出 {paths.Count} 页，第一页：{paths[0]}" : "没有可导出的页面。";
    }

    private void GeneratePreview()
    {
        var document = BuildDocument();
        var next = document.ToPrintDocument();
        if (!next.PrinterSettings.IsValid)
        {
            next.Dispose();
            throw new InvalidOperationException("Windows 打印预览需要可用的打印机驱动，请安装或启用 Microsoft Print to PDF。");
        }
        next.DefaultPageSettings.PaperSize = new PaperSize("A4", 827, 1169);
        next.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);
        ClearPreview();
        _printDocument = next;
        _preview.Document = next;
        int pageCount = PrintSharp.Layout.GridLayoutEngine.Instance.CalculateDocument(document).PageCount;
        _page.Maximum = pageCount;
        _page.Value = 1;
        _preview.InvalidatePreview();
        _status.Text = $"已生成 {pageCount} 页预览；打印按钮仅预览。";
    }

    private void ClearPreview()
    {
        _preview.Document = null;
        _printDocument?.Dispose();
        _printDocument = null;
        _page.Value = 1;
        _page.Maximum = 1;
        _status.Text = (ReportKind)_report.SelectedIndex == ReportKind.Multilingual
            ? "可编辑左侧备注；同一 Memo 支持中日韩阿拉伯文混排，导出完整 100 行。右侧为 Windows 原生打印预览。"
            : "可编辑左侧 100 行数据，选择示例后导出或生成右侧预览。";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _preview.Document = null;
            _printDocument?.Dispose();
            _source.Dispose();
        }
        base.Dispose(disposing);
    }
}

