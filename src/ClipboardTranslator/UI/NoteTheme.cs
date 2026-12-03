using ClipboardTranslator.Translation;

namespace ClipboardTranslator.UI;

internal static class NoteTheme
{
    private static readonly Color[] VerbShades =
    [
        Color.FromArgb(196, 222, 255), Color.FromArgb(173, 201, 250), Color.FromArgb(217, 231, 255),
        Color.FromArgb(185, 219, 246), Color.FromArgb(205, 214, 253), Color.FromArgb(176, 205, 233),
    ];
    private static readonly Color[] NounShades =
    [
        Color.FromArgb(255, 224, 173), Color.FromArgb(250, 198, 168), Color.FromArgb(255, 239, 204),
        Color.FromArgb(244, 205, 147), Color.FromArgb(255, 218, 200), Color.FromArgb(248, 206, 181),
    ];
    private static readonly Color[] AdjectiveShades =
    [
        Color.FromArgb(203, 236, 193), Color.FromArgb(172, 220, 192), Color.FromArgb(225, 240, 197),
        Color.FromArgb(187, 219, 167), Color.FromArgb(206, 239, 218), Color.FromArgb(185, 225, 204),
    ];
    private static readonly Color[] OtherShades =
    [
        Color.FromArgb(229, 232, 237), Color.FromArgb(210, 216, 226), Color.FromArgb(239, 235, 240),
        Color.FromArgb(216, 216, 222),
    ];

    public static Color Header => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(38, 56, 77);
    public static Color HeaderText => SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(247, 250, 252);
    public static Color Paper => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(250, 250, 250);
    public static Color Background => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(232, 237, 242);
    public static Color Ink => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(28, 43, 58);
    public static Color TermInk => SystemInformation.HighContrast ? SystemColors.HighlightText : Ink;

    public static Color TermBackground(TermPartOfSpeech partOfSpeech, int shadeIndex)
    {
        if (SystemInformation.HighContrast)
            return SystemColors.Highlight;
        var shades = partOfSpeech switch
        {
            TermPartOfSpeech.Verb => VerbShades,
            TermPartOfSpeech.Noun => NounShades,
            TermPartOfSpeech.Adjective => AdjectiveShades,
            _ => OtherShades,
        };
        return shades[shadeIndex % shades.Length];
    }

    public static Control CreateTermLegend(bool onHeader = false)
    {
        var legend = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = onHeader ? DockStyle.None : DockStyle.Fill,
            Anchor = onHeader ? AnchorStyles.Left : AnchorStyles.None,
            WrapContents = !onHeader, Margin = Padding.Empty,
            Padding = onHeader ? new Padding(0, 2, 0, 0) : new Padding(10, 3, 5, 5),
            BackColor = onHeader ? Header : Paper,
            AccessibleName = "词性配色图例",
        };
        foreach (var (partOfSpeech, label) in new[]
        {
            (TermPartOfSpeech.Verb, "动词"),
            (TermPartOfSpeech.Noun, "名词"),
            (TermPartOfSpeech.Adjective, "形容词"),
            (TermPartOfSpeech.Other, "其他"),
        })
        {
            legend.Controls.Add(new Label
            {
                Text = label, AutoSize = true, Padding = new Padding(5, 0, 5, 1),
                Margin = new Padding(0, 0, 5, 2),
                BackColor = TermBackground(partOfSpeech, 0), ForeColor = TermInk,
            });
        }
        return legend;
    }

    public static Button Button(string text, string? accessibleName = null, bool header = false)
    {
        var button = new Button
        {
            Text = text,
            AccessibleName = accessibleName ?? text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(4, 0, 0, 0),
            Padding = new Padding(7, 1, 7, 1),
        };
        if (!SystemInformation.HighContrast)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderColor = header ? Color.FromArgb(92, 112, 134) : Color.FromArgb(175, 190, 205);
            button.BackColor = header ? Header : Paper;
            button.ForeColor = header ? HeaderText : Ink;
        }
        return button;
    }

    public static string DirectionLabel(Translation.TranslationDirection direction) =>
        direction == Translation.TranslationDirection.ChineseToEnglish ? "中 → 英" : "英 → 中";
}
