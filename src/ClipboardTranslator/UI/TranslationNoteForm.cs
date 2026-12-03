using ClipboardTranslator.Settings;
using ClipboardTranslator.Translation;

namespace ClipboardTranslator.UI;

internal sealed class TranslationNoteForm : Form
{
    private Point _dragOrigin;
    private Point _windowOrigin;

    public TranslationNoteForm(string source, string target, TranslationDirection direction,
        IReadOnlyList<TranslationTerm> terms, bool copied, bool historyFailed, Func<string, bool> copy)
    {
        SuspendLayout();
        Text = "翻译便签";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        int textLength = Math.Max(source.Length, target.Length);
        int textHeight = textLength > 260 ? 310 : textLength > 100 ? 248 : 202;
        ClientSize = new Size(394, textHeight + (terms.Count > 0 ? 26 : 0) + (historyFailed ? 24 : 0));
        Padding = new Padding(1);
        BackColor = NoteTheme.Header;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = NoteTheme.Header, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 3, RowCount = 1,
            Margin = Padding.Empty, Padding = new Padding(9, 5, 5, 5),
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var title = new Label
        {
            Text = $"翻译便签  ·  {NoteTheme.DirectionLabel(direction)}",
            ForeColor = NoteTheme.HeaderText, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty, AutoEllipsis = true, UseMnemonic = false,
        };
        var copyButton = NoteTheme.Button(copied ? "已复制" : "复制译文", "复制完整译文", header: true);
        copyButton.Anchor = AnchorStyles.Left;
        copyButton.Click += (_, _) => copyButton.Text = copy(target) ? "已复制" : "复制失败";
        var close = NoteTheme.Button("×", "关闭翻译便签", header: true);
        close.Anchor = AnchorStyles.Left;
        close.Click += (_, _) => Close();
        header.Controls.Add(title, 0, 0);
        header.Controls.Add(copyButton, 1, 0);
        header.Controls.Add(close, 2, 0);
        MakeDraggable(title);
        MakeDraggable(header);
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(new BilingualTextPanel(source, target, terms, sideBySide: false), 0, 1);
        if (terms.Count > 0)
            layout.Controls.Add(NoteTheme.CreateTermLegend(), 0, 2);
        if (historyFailed)
        {
            var warning = new Label
            {
                Text = "历史未保存，请检查存储目录。",
                ForeColor = NoteTheme.Ink, BackColor = NoteTheme.Background,
                AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(9, 3, 9, 4),
            };
            layout.Controls.Add(warning, 0, 3);
        }
        Controls.Add(layout);
        CancelButton = close;
        ResumeLayout(performLayout: true);
    }

    protected override bool ShowWithoutActivation => true;

    public void RestorePosition(Screen fallbackScreen, TranslationNotePosition? savedPosition = null)
    {
        Point? savedPoint = savedPosition is null ? null : new Point(savedPosition.X, savedPosition.Y);
        Screen? savedScreen = savedPoint is Point point
            ? Screen.AllScreens.FirstOrDefault(screen => screen.Bounds.Contains(point))
            : null;
        Rectangle area = (savedScreen ?? fallbackScreen).WorkingArea;
        // 先选定显示器，再按 WinForms 实际测得的 DPI 计算位置。
        Location = area.Location;
        _ = Handle;
        int gap = Math.Max(8, LogicalToDeviceUnits(14));
        Size = new Size(Math.Min(Width, Math.Max(1, area.Width - 2 * gap)),
            Math.Min(Height, Math.Max(1, area.Height - 2 * gap)));
        Location = savedScreen is not null && savedPoint is Point restored
            ? FitInWorkingArea(restored, area)
            : new Point(Math.Max(area.Left, area.Right - Width - gap), Math.Max(area.Top, area.Bottom - Height - gap));
    }

    private Point FitInWorkingArea(Point location, Rectangle area) => new(
        Math.Clamp(location.X, area.Left, Math.Max(area.Left, area.Right - Width)),
        Math.Clamp(location.Y, area.Top, Math.Max(area.Top, area.Bottom - Height)));

    private void MakeDraggable(Control grip)
    {
        grip.Cursor = Cursors.SizeAll;
        grip.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left)
                return;
            _dragOrigin = Cursor.Position;
            _windowOrigin = Location;
            grip.Capture = true;
        };
        grip.MouseMove += (_, e) =>
        {
            if (grip.Capture && e.Button == MouseButtons.Left)
            {
                Point point = Cursor.Position;
                Location = new Point(_windowOrigin.X + point.X - _dragOrigin.X, _windowOrigin.Y + point.Y - _dragOrigin.Y);
            }
        };
        grip.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Left)
                return;
            grip.Capture = false;
            Location = FitInWorkingArea(Location, Screen.FromPoint(Cursor.Position).WorkingArea);
        };
    }
}
