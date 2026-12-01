using ClipboardTranslator.Translation;

namespace ClipboardTranslator.UI;

internal sealed class BilingualTextPanel : TableLayoutPanel
{
    private static readonly Color[] PairColors =
    {
        Color.FromArgb(199, 224, 255), Color.FromArgb(255, 223, 164),
        Color.FromArgb(183, 237, 211), Color.FromArgb(232, 212, 255),
        Color.FromArgb(255, 210, 219), Color.FromArgb(203, 236, 247),
        Color.FromArgb(242, 230, 170), Color.FromArgb(222, 225, 255),
    };

    private readonly RichTextBox _source;
    private readonly RichTextBox _target;

    public BilingualTextPanel(string source, string target, IReadOnlyList<TranslationTerm>? terms, bool sideBySide)
    {
        BackColor = NoteTheme.Paper;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        Padding = new Padding(3);
        ColumnCount = sideBySide ? 2 : 1;
        RowCount = sideBySide ? 1 : 2;
        for (int i = 0; i < ColumnCount; i++)
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / ColumnCount));
        for (int i = 0; i < RowCount; i++)
            RowStyles.Add(new RowStyle(SizeType.Percent, 100f / RowCount));

        _source = AddText("原文", source, 0, 0);
        _target = AddText("译文", target, sideBySide ? 1 : 0, sideBySide ? 0 : 1);
        var matches = TranslationTerm.Match(terms ?? Array.Empty<TranslationTerm>(), _source.Text, _target.Text);
        for (int i = 0; i < matches.Count; i++)
        {
            ApplyColor(_source, matches[i].Source, PairColors[i]);
            ApplyColor(_target, matches[i].Target, PairColors[i]);
        }
        _source.Select(0, 0);
        _target.Select(0, 0);
        _source.ReadOnly = true;
        _target.ReadOnly = true;
    }

    private RichTextBox AddText(string label, string content, int column, int row)
    {
        var pane = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Margin = new Padding(3), Padding = new Padding(7, 3, 7, 5),
            BackColor = SystemInformation.HighContrast ? SystemColors.Window : Color.White,
            ColumnCount = 1, RowCount = 2,
        };
        pane.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pane.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        pane.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        pane.Controls.Add(new Label
        {
            Text = label, AutoSize = true, ForeColor = NoteTheme.Ink, Margin = new Padding(0, 1, 0, 4),
        }, 0, 0);
        var text = new RichTextBox
        {
            // Rich Edit uses one character per line break for selection offsets.
            Text = content.ReplaceLineEndings("\n"), DetectUrls = false, AccessibleName = label,
            Dock = DockStyle.Fill, Margin = Padding.Empty, BorderStyle = BorderStyle.None,
            BackColor = pane.BackColor, ForeColor = NoteTheme.Ink,
            ScrollBars = RichTextBoxScrollBars.Vertical, WordWrap = true, HideSelection = false,
        };
        pane.Controls.Add(text, 0, 1);
        Controls.Add(pane, column, row);
        return text;
    }

    private static void ApplyColor(RichTextBox box, IEnumerable<Range> spans, Color color)
    {
        foreach (var span in spans)
        {
            box.Select(span.Start.Value, span.End.Value - span.Start.Value);
            box.SelectionBackColor = SystemInformation.HighContrast ? SystemColors.Highlight : color;
            box.SelectionColor = SystemInformation.HighContrast ? SystemColors.HighlightText : NoteTheme.Ink;
        }
    }
}
