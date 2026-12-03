using System.Security;
using ClipboardTranslator.History;

namespace ClipboardTranslator.UI;

internal sealed class HistoryNotebookForm : Form
{
    private readonly Func<string?> _getDirectory;
    private readonly Panel _pageArea;
    private readonly Label _pageNumber;
    private readonly Button _previous;
    private readonly Button _next;
    private readonly Button _refresh;
    private CancellationTokenSource? _loading;
    private HistorySnapshot? _snapshot;
    private int _pageSize = 1;
    private int _page;
    private int _firstVisibleIndex;

    public HistoryNotebookForm(Func<string?> getDirectory)
    {
        SuspendLayout();
        _getDirectory = getDirectory;
        Text = "翻译学习册";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(470, 340);
        ClientSize = new Size(780, 630);
        BackColor = NoteTheme.Background;
        ForeColor = NoteTheme.Ink;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var header = CreateStrip();
        header.BackColor = NoteTheme.Header;
        header.ColumnCount = 3;
        header.ColumnStyles[0].SizeType = SizeType.AutoSize;
        header.ColumnStyles.Insert(1, new ColumnStyle(SizeType.Percent, 100));
        header.Controls.Add(new Label
        {
            Text = "翻译学习册", ForeColor = NoteTheme.HeaderText, AutoSize = true, Anchor = AnchorStyles.Left,
            Margin = new Padding(1, 0, 12, 0),
        }, 0, 0);
        header.Controls.Add(NoteTheme.CreateTermLegend(onHeader: true), 1, 0);
        _refresh = NoteTheme.Button("刷新", header: true);
        _refresh.Anchor = AnchorStyles.Right;
        _refresh.Click += async (_, _) => await ReloadAsync();
        header.Controls.Add(_refresh, 2, 0);
        layout.Controls.Add(header, 0, 0);

        _pageArea = new Panel { Dock = DockStyle.Fill, Margin = new Padding(12, 10, 12, 10) };
        _pageArea.SizeChanged += (_, _) => ResizePage();
        layout.Controls.Add(_pageArea, 0, 1);

        var footer = CreateStrip();
        footer.ColumnCount = 3;
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.BackColor = NoteTheme.Paper;
        _pageNumber = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding.Empty };
        _previous = NoteTheme.Button("上一页");
        _next = NoteTheme.Button("下一页");
        _previous.Click += (_, _) => GoToPage(_page - 1);
        _next.Click += (_, _) => GoToPage(_page + 1);
        footer.Controls.Add(_pageNumber, 0, 0);
        footer.Controls.Add(_previous, 1, 0);
        footer.Controls.Add(_next, 2, 0);
        layout.Controls.Add(footer, 0, 2);
        Controls.Add(layout);

        ShowMessage("正在读取翻译历史…");
        Shown += async (_, _) => await ReloadAsync();
        FormClosed += (_, _) => _loading?.Cancel();
        ResumeLayout(performLayout: true);
    }

    protected override void OnLoad(EventArgs e)
    {
        Rectangle area = Screen.FromControl(this).WorkingArea;
        MinimumSize = new Size(Math.Min(MinimumSize.Width, area.Width), Math.Min(MinimumSize.Height, area.Height));
        Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
        Location = new Point(
            Math.Clamp(Left, area.Left, area.Right - Width),
            Math.Clamp(Top, area.Top, area.Bottom - Height));
        base.OnLoad(e);
    }

    private async Task ReloadAsync()
    {
        if (_loading is not null)
            return;
        using var cancellation = new CancellationTokenSource();
        _loading = cancellation;
        _refresh.Enabled = false;
        _snapshot = null;
        _firstVisibleIndex = 0;
        _page = 0;
        ShowMessage("正在读取翻译历史…");
        try
        {
            string? directory = _getDirectory();
            var snapshot = await Task.Run(() => TranslationHistory.Load(directory, cancellation.Token));
            if (!cancellation.IsCancellationRequested)
            {
                _snapshot = snapshot;
                _pageSize = CalculatePageSize();
                RenderPage();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or SecurityException)
        {
            if (!cancellation.IsCancellationRequested)
                ShowMessage("无法读取翻译历史，请检查设置中的目录和访问权限。");
        }
        finally
        {
            _loading = null;
            if (!IsDisposed)
                _refresh.Enabled = true;
        }
    }

    private int CalculatePageSize() => Math.Max(1, _pageArea.ClientSize.Height / LogicalToDeviceUnits(172));

    private void ResizePage()
    {
        int pageSize = CalculatePageSize();
        if (_snapshot is null || pageSize == _pageSize)
            return;
        _pageSize = pageSize;
        _page = _firstVisibleIndex / _pageSize;
        RenderPage();
    }

    private void GoToPage(int page)
    {
        if (_snapshot is null || page < 0 || page * _pageSize >= _snapshot.Entries.Count)
            return;
        _page = page;
        _firstVisibleIndex = page * _pageSize;
        RenderPage();
    }

    private void RenderPage()
    {
        var snapshot = _snapshot!;
        if (snapshot.Entries.Count == 0)
        {
            ShowMessage(snapshot.SkippedFiles > 0
                ? $"没有可读取的记录。已跳过 {snapshot.SkippedFiles} 个文件。"
                : "暂无翻译记录。开启「保存翻译历史」后，成功的翻译会出现在这里。");
            return;
        }

        int start = _page * _pageSize;
        int count = Math.Min(_pageSize, snapshot.Entries.Count - start);
        var entries = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = count, Margin = Padding.Empty };
        entries.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < count; i++)
        {
            entries.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / count));
            entries.Controls.Add(CreateEntry(snapshot.Entries[start + i]), 0, i);
        }
        ReplacePage(entries);
        int totalPages = (snapshot.Entries.Count - 1) / _pageSize + 1;
        string skipped = snapshot.SkippedFiles > 0 ? $"  ·  跳过 {snapshot.SkippedFiles} 个文件" : "";
        _pageNumber.Text = $"第 {_page + 1} / {totalPages} 页  ·  {snapshot.Entries.Count} 条{skipped}";
        _previous.Enabled = _page > 0;
        _next.Enabled = _page + 1 < totalPages;
    }

    private static Control CreateEntry(HistoryEntry entry)
    {
        var card = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = NoteTheme.Paper,
            ColumnCount = 1, RowCount = 2, Margin = new Padding(0, 0, 0, 6),
        };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.Controls.Add(new Label
        {
            Text = $"{entry.Timestamp.LocalDateTime:yyyy-MM-dd  HH:mm}  ·  {NoteTheme.DirectionLabel(entry.Direction)}",
            AutoSize = true, ForeColor = NoteTheme.HeaderText, BackColor = NoteTheme.Header,
            Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(9, 5, 9, 5),
        }, 0, 0);
        card.Controls.Add(new BilingualTextPanel(entry.SourceText, entry.TranslatedText, entry.Terms, sideBySide: true), 0, 1);
        return card;
    }

    private void ShowMessage(string message)
    {
        ReplacePage(new Label
        {
            Text = message, TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Fill, Padding = new Padding(14),
        });
        _pageNumber.Text = "";
        _previous.Enabled = _next.Enabled = false;
    }

    private void ReplacePage(Control content)
    {
        _pageArea.SuspendLayout();
        while (_pageArea.Controls.Count > 0)
            _pageArea.Controls[0].Dispose();
        _pageArea.Controls.Add(content);
        _pageArea.ResumeLayout();
    }

    private static TableLayoutPanel CreateStrip()
    {
        var strip = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
            Margin = Padding.Empty, Padding = new Padding(12, 7, 12, 7), ColumnCount = 2, RowCount = 1,
        };
        strip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        strip.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        strip.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        return strip;
    }
}
