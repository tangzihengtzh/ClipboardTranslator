namespace ClipboardTranslator.UI;

internal static class NoteTheme
{
    public static Color Header => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(38, 56, 77);
    public static Color HeaderText => SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(247, 250, 252);
    public static Color Paper => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(250, 250, 250);
    public static Color Background => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(232, 237, 242);
    public static Color Ink => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(28, 43, 58);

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
