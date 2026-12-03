using ClipboardTranslator.Api;
using ClipboardTranslator.History;
using ClipboardTranslator.Settings;
using ClipboardTranslator.Translation;

namespace ClipboardTranslator.UI;

public sealed partial class SettingsForm
{
    private const int FastModeIndex = 0;
    private const int AdvancedModeIndex = 1;

    private sealed record ThinkingLevelOption(DeepSeekThinkingLevel Level, string Label);
    private sealed record HighlightLevelOption(TermHighlightLevel Level, string Label);

    private static readonly ThinkingLevelOption[] ThinkingLevelOptions =
    [
        new(DeepSeekThinkingLevel.ServerDefault, "服务默认"),
        new(DeepSeekThinkingLevel.Disabled, "关闭"),
        new(DeepSeekThinkingLevel.Low, "低（low）"),
        new(DeepSeekThinkingLevel.High, "高（high）"),
        new(DeepSeekThinkingLevel.Max, "最高（max）"),
    ];

    private static readonly HighlightLevelOption[] HighlightLevelOptions =
    [
        new(TermHighlightLevel.PrimarySchool, "小学 · 基础实词"),
        new(TermHighlightLevel.MiddleSchool, "中学 · 生词和词组"),
        new(TermHighlightLevel.University, "大学 · 低频和学术词汇"),
        new(TermHighlightLevel.Professional, "专业领域 · 学科和行业术语"),
        new(TermHighlightLevel.AllAligned, "全部配对"),
    ];

    private static Color PageColor => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(242, 246, 245);
    private static Color SurfaceColor => SystemInformation.HighContrast ? SystemColors.Window : Color.White;
    private static Color TextColor => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(29, 47, 45);
    private static Color SecondaryTextColor => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(77, 96, 93);
    private static Color BorderColor => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(211, 224, 219);
    private static Color AccentColor => Color.FromArgb(13, 103, 90);
    private static Color SuccessColor => SystemInformation.HighContrast ? SystemColors.WindowText : AccentColor;
    private static Color ErrorColor => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(154, 47, 41);

    private readonly AppSettings _settings;
    private readonly Action _saveCallback;
    private readonly TextBox _txtBaseUrl;
    private readonly TextBox _txtApiKey;
    private readonly TextBox _txtModel;
    private readonly ComboBox _thinkingLevel;
    private readonly HotkeyTextBox _hotkeyBox;
    private readonly ComboBox _translationMode;
    private readonly ComboBox _termHighlightLevel;
    private readonly NumericUpDown _numTimeout;
    private readonly NumericUpDown _numMaxChars;
    private readonly NumericUpDown _numThreshold;
    private readonly CheckBox _chkHistory;
    private readonly TextBox _txtHistoryDirectory;
    private readonly Button _btnTest;
    private readonly Label _lblTestResult;
    private readonly Label _lblSaveStatus;

    public SettingsForm(AppSettings settings, Action saveCallback)
    {
        _settings = settings;
        _saveCallback = saveCallback;
        SuspendLayout();

        Text = "ClipboardTranslator 设置";
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        SizeGripStyle = SizeGripStyle.Show;
        Font = new Font("Microsoft YaHei UI", 10f);
        BackColor = PageColor;
        ForeColor = TextColor;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(540, 390);
        ClientSize = new Size(660, 728);

        var shell = CreateTable(StretchColumn());
        shell.AutoSize = false;
        var header = CreateTable(StretchColumn());
        header.Padding = new Padding(24, 15, 24, 13);
        AddRow(header, CreateLabel("翻译设置", size: 18f, bold: true));
        AddRow(shell, header);

        var body = new Panel { Name = "SettingsBody", Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
        var sections = CreateTable(StretchColumn());
        sections.Dock = DockStyle.Top;
        sections.Padding = new Padding(20, 0, 20, 16);

        var service = CreateSection("连接服务");
        _txtBaseUrl = CreateTextBox("LLM 服务地址", settings.BaseUrl);
        _txtApiKey = CreateTextBox("API Key", settings.ApiKey ?? string.Empty);
        _txtApiKey.UseSystemPasswordChar = true;
        _txtModel = CreateTextBox("模型名称", settings.Model);
        _thinkingLevel = new ComboBox
        {
            AutoSize = true,
            DropDownStyle = ComboBoxStyle.DropDownList,
            DisplayMember = nameof(ThinkingLevelOption.Label),
            AccessibleName = "思考程度",
            AccessibleDescription = "DeepSeek 模型的思考档位。选择服务默认时由接口决定。",
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(0, 3, 0, 3),
        };
        _thinkingLevel.Items.AddRange(ThinkingLevelOptions);
        int thinkingLevelIndex = Array.FindIndex(ThinkingLevelOptions, option => option.Level == settings.ThinkingLevel);
        _thinkingLevel.SelectedIndex = Math.Max(0, thinkingLevelIndex);
        var showKey = CreateCheckBox("显示", false);
        showKey.AccessibleName = "显示 API Key";
        showKey.CheckedChanged += (_, _) => _txtApiKey.UseSystemPasswordChar = !showKey.Checked;
        var serviceFields = CreateTable(new ColumnStyle(SizeType.AutoSize), StretchColumn());
        AddRow(serviceFields, CreateCaption("LLM 服务地址"), _txtBaseUrl);
        AddRow(serviceFields, CreateCaption("API Key"), WithAction(_txtApiKey, showKey));
        AddRow(serviceFields, CreateCaption("模型名称"), _txtModel);
        AddRow(serviceFields, CreateCaption("思考程度"), _thinkingLevel);
        AddRow(service, serviceFields);

        _btnTest = CreateButton("测试连接");
        _btnTest.Click += (_, _) => _ = TestConnectionAsync();
        _lblTestResult = CreateLabel(string.Empty, muted: true);
        _lblTestResult.AccessibleName = "连接状态";
        _lblTestResult.Margin = new Padding(12, 0, 0, 0);
        var testRow = CreateTable(new ColumnStyle(SizeType.AutoSize), StretchColumn());
        testRow.Margin = new Padding(0, 8, 0, 0);
        AddRow(testRow, _btnTest, _lblTestResult);
        AddRow(service, testRow);
        AddRow(sections, service);

        var behavior = CreateSection("翻译行为");
        _translationMode = new ComboBox
        {
            AutoSize = true,
            DropDownStyle = ComboBoxStyle.DropDownList,
            AccessibleName = "翻译模式",
            AccessibleDescription = "快速模式只请求译文。高级模式还请求用于标色的词性配对。",
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(0, 3, 0, 3),
        };
        _translationMode.Items.AddRange(["快速模式 · 仅译文", "高级模式 · 词性标色"]);
        _translationMode.SelectedIndex = settings.TermHighlightingEnabled ? AdvancedModeIndex : FastModeIndex;
        _termHighlightLevel = new ComboBox
        {
            AutoSize = true,
            DropDownStyle = ComboBoxStyle.DropDownList,
            DisplayMember = nameof(HighlightLevelOption.Label),
            AccessibleName = "标色词汇水平",
            AccessibleDescription = "高级模式下按英文词汇难度选择要标色的词和词组。",
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(0, 3, 0, 3),
            Enabled = settings.TermHighlightingEnabled,
        };
        _termHighlightLevel.Items.AddRange(HighlightLevelOptions);
        _termHighlightLevel.SelectedItem = HighlightLevelOptions.FirstOrDefault(option => option.Level == settings.TermHighlightLevel)
            ?? HighlightLevelOptions.First(option => option.Level == TermHighlightLevel.MiddleSchool);
        _translationMode.SelectedIndexChanged += (_, _) =>
            _termHighlightLevel.Enabled = _translationMode.SelectedIndex == AdvancedModeIndex;
        var behaviorFields = CreateTable(new ColumnStyle(SizeType.AutoSize), StretchColumn());
        AddRow(behaviorFields, CreateCaption("翻译模式"), _translationMode);
        AddRow(behaviorFields, CreateCaption("标色词汇水平"), _termHighlightLevel);

        _hotkeyBox = new HotkeyTextBox
        {
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            AccessibleName = "翻译热键",
            AccessibleDescription = "聚焦后按下组合键。至少使用 Ctrl、Alt 或 Shift 中的一种。",
            TextAlign = HorizontalAlignment.Left,
            Margin = new Padding(0, 3, 0, 3),
        };
        _hotkeyBox.SetValue(settings.Hotkey);
        AddRow(behaviorFields, CreateCaption("翻译热键"), _hotkeyBox);
        AddRow(behavior, behaviorFields);
        var hotkeyHint = CreateLabel("按下组合键，至少包含 Ctrl、Alt 或 Shift。", muted: true);
        hotkeyHint.Margin = new Padding(0, 3, 0, 10);
        AddRow(behavior, hotkeyHint);

        _numTimeout = CreateNumber("请求超时（秒）", 1, 120, settings.TimeoutSeconds);
        _numMaxChars = CreateNumber("字符上限", 1000, 20000, settings.MaxCharacters, 500);
        _numThreshold = CreateNumber("中文阈值（%）", 1, 100, (decimal)Math.Clamp(settings.ChineseDetectionThreshold * 100, 1, 100));
        var numbers = CreateTable(StretchColumn(1), StretchColumn(1), StretchColumn(1));
        AddRow(numbers, CreateNumberField(_numTimeout, gap: 12), CreateNumberField(_numMaxChars, gap: 12), CreateNumberField(_numThreshold));
        AddRow(behavior, numbers);
        AddRow(sections, behavior);

        var history = CreateSection("历史记录");
        _chkHistory = CreateCheckBox("保存翻译历史", settings.HistoryEnabled);
        AddRow(history, _chkHistory);
        var historyHint = CreateLabel("成功翻译的原文和译文保存为本地 JSON。", muted: true);
        historyHint.Margin = new Padding(0, 2, 0, 8);
        AddRow(history, historyHint);
        _txtHistoryDirectory = CreateTextBox("历史记录目录", settings.HistoryDirectory ?? TranslationHistory.DefaultDirectory);
        var browse = CreateButton("浏览…");
        browse.AccessibleName = "浏览历史记录目录";
        browse.Click += (_, _) => BrowseHistoryDirectory();
        var historyPath = CreateTable(new ColumnStyle(SizeType.AutoSize), StretchColumn());
        AddRow(historyPath, CreateCaption("存储目录"), WithAction(_txtHistoryDirectory, browse));
        AddRow(history, historyPath);
        history.Margin = Padding.Empty;
        AddRow(sections, history);

        body.Controls.Add(sections);
        shell.Controls.Add(body, 0, shell.RowCount++);
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var footer = CreateTable(StretchColumn(), new ColumnStyle(SizeType.AutoSize), new ColumnStyle(SizeType.AutoSize));
        footer.BackColor = SurfaceColor;
        footer.Padding = new Padding(20, 10, 20, 10);
        _lblSaveStatus = CreateLabel(string.Empty, muted: true);
        _lblSaveStatus.AccessibleName = "保存状态";
        var close = CreateButton("关闭");
        close.Margin = new Padding(8, 0, 0, 0);
        close.Click += (_, _) => Close();
        var save = CreateButton("保存设置", primary: true);
        save.Margin = new Padding(8, 0, 0, 0);
        save.Click += (_, _) => OnSave();
        AddRow(footer, _lblSaveStatus, close, save);
        AddRow(shell, footer);

        Controls.Add(shell);
        AcceptButton = save;
        CancelButton = close;
        ActiveControl = _txtBaseUrl;
        ResumeLayout(performLayout: true);
    }

    protected override void OnLoad(EventArgs e)
    {
        var area = Screen.FromControl(this).WorkingArea;
        MinimumSize = new Size(Math.Min(MinimumSize.Width, area.Width), Math.Min(MinimumSize.Height, area.Height));
        Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
        Location = new Point(
            Math.Clamp(Left, area.Left, area.Right - Width),
            Math.Clamp(Top, area.Top, area.Bottom - Height));
        base.OnLoad(e);
    }

    private TableLayoutPanel CreateSection(string title)
    {
        var section = CreateTable(StretchColumn());
        section.Margin = new Padding(0, 0, 0, 12);
        section.Padding = new Padding(16, 12, 16, 12);
        section.BackColor = SurfaceColor;
        section.Paint += (_, e) =>
        {
            using var border = new Pen(BorderColor);
            e.Graphics.DrawRectangle(border, 0, 0, section.ClientSize.Width - 1, section.ClientSize.Height - 1);
        };
        var heading = CreateLabel(title, size: 11.5f, bold: true);
        heading.Margin = new Padding(0, 0, 0, 8);
        AddRow(section, heading);
        return section;
    }

    private static TableLayoutPanel CreateTable(params ColumnStyle[] columns)
    {
        var table = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            ColumnCount = columns.Length,
            Margin = Padding.Empty,
        };
        foreach (var column in columns)
            table.ColumnStyles.Add(column);
        return table;
    }

    private static ColumnStyle StretchColumn(float weight = 100) => new(SizeType.Percent, weight);

    private static void AddRow(TableLayoutPanel table, params Control[] controls)
    {
        int row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        for (int i = 0; i < controls.Length; i++)
            table.Controls.Add(controls[i], i, row);
    }

    private static TableLayoutPanel WithAction(Control input, Control action)
    {
        var pair = CreateTable(StretchColumn(), new ColumnStyle(SizeType.AutoSize));
        action.Margin = new Padding(8, 3, 0, 3);
        AddRow(pair, input, action);
        return pair;
    }

    private TableLayoutPanel CreateNumberField(NumericUpDown input, int gap = 0)
    {
        var field = CreateTable(StretchColumn());
        field.Margin = new Padding(0, 0, gap, 0);
        AddRow(field, CreateLabel(input.AccessibleName!));
        AddRow(field, input);
        return field;
    }

    private Label CreateCaption(string text)
    {
        var caption = CreateLabel(text);
        caption.Margin = new Padding(0, 0, 14, 0);
        return caption;
    }

    private Label CreateLabel(string text, bool muted = false, float? size = null, bool bold = false)
    {
        var label = new Label
        {
            Text = text,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = Padding.Empty,
            ForeColor = muted ? SecondaryTextColor : TextColor,
            UseMnemonic = false,
        };
        if (size.HasValue)
            label.Font = new Font(Font.FontFamily, size.Value, bold ? FontStyle.Bold : FontStyle.Regular);
        return label;
    }

    private static TextBox CreateTextBox(string name, string text) => new()
    {
        AccessibleName = name,
        Text = text,
        Anchor = AnchorStyles.Left | AnchorStyles.Right,
        Margin = new Padding(0, 3, 0, 3),
    };

    private static NumericUpDown CreateNumber(string name, decimal min, decimal max, decimal value, decimal step = 1) => new()
    {
        AccessibleName = name,
        Minimum = min,
        Maximum = max,
        Increment = step,
        Value = Math.Clamp(value, min, max),
        Anchor = AnchorStyles.Left | AnchorStyles.Right,
        Margin = new Padding(0, 3, 0, 0),
    };

    private static CheckBox CreateCheckBox(string text, bool value) => new()
    {
        Text = text,
        AutoSize = true,
        Checked = value,
        Anchor = AnchorStyles.Left,
        Margin = Padding.Empty,
    };

    private static Button CreateButton(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(primary ? 104 : 80, 32),
            Anchor = AnchorStyles.Left,
            Margin = Padding.Empty,
            Padding = new Padding(10, 2, 10, 2),
        };
        if (!SystemInformation.HighContrast)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.UseVisualStyleBackColor = false;
            button.BackColor = primary ? AccentColor : SurfaceColor;
            button.ForeColor = primary ? Color.White : TextColor;
            button.FlatAppearance.BorderColor = primary ? AccentColor : BorderColor;
            button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(9, 83, 73) : PageColor;
            button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(7, 72, 62) : BorderColor;
        }
        return button;
    }
}
