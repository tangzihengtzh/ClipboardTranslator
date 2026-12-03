using ClipboardTranslator.Api;
using ClipboardTranslator.Diagnostics;
using ClipboardTranslator.History;
using ClipboardTranslator.Settings;
using ClipboardTranslator.Translation;

namespace ClipboardTranslator.UI;

public sealed partial class SettingsForm : Form
{
    private DeepSeekThinkingLevel SelectedThinkingLevel => _thinkingLevel.SelectedItem is ThinkingLevelOption option
        ? option.Level
        : DeepSeekThinkingLevel.ServerDefault;

    private void BrowseHistoryDirectory()
    {
        using var picker = new FolderBrowserDialog
        {
            Description = "选择翻译历史的存储目录",
            UseDescriptionForTitle = true,
        };

        if (Directory.Exists(_txtHistoryDirectory.Text))
            picker.SelectedPath = _txtHistoryDirectory.Text;

        if (picker.ShowDialog(this) == DialogResult.OK)
            _txtHistoryDirectory.Text = picker.SelectedPath;
    }

    private void OnSave()
    {
        if (string.IsNullOrWhiteSpace(_txtBaseUrl.Text))
        {
            MessageBox.Show("请填写 LLM 服务地址。", "ClipboardTranslator", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(_txtModel.Text))
        {
            MessageBox.Show("请填写模型名称。", "ClipboardTranslator", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (_hotkeyBox.Value.Ctrl == false && _hotkeyBox.Value.Alt == false && _hotkeyBox.Value.Shift == false)
        {
            MessageBox.Show("热键至少需要一个修饰键（Ctrl/Alt/Shift）。", "ClipboardTranslator", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string? historyDirectory = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(_txtHistoryDirectory.Text))
                historyDirectory = TranslationHistory.ResolveDirectory(_txtHistoryDirectory.Text);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            MessageBox.Show(this, "请选择有效的绝对路径作为历史记录目录。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _txtHistoryDirectory.Focus();
            return;
        }

        _settings.BaseUrl = _txtBaseUrl.Text.Trim();
        _settings.ApiKey = _txtApiKey.Text; // 明文仅在进程内，落盘时加密
        _settings.Model = _txtModel.Text.Trim();
        _settings.ThinkingLevel = SelectedThinkingLevel;
        _settings.Hotkey = _hotkeyBox.Value;
        _settings.TermHighlightingEnabled = _translationMode.SelectedIndex == AdvancedModeIndex;
        _settings.TermHighlightLevel = _termHighlightLevel.SelectedItem is HighlightLevelOption highlightOption
            ? highlightOption.Level
            : TermHighlightLevel.MiddleSchool;
        _settings.TimeoutSeconds = (int)_numTimeout.Value;
        _settings.MaxCharacters = (int)_numMaxChars.Value;
        _settings.ChineseDetectionThreshold = (double)_numThreshold.Value / 100.0;
        _settings.HistoryEnabled = _chkHistory.Checked;
        _settings.HistoryDirectory = historyDirectory;

        _saveCallback();
        _txtHistoryDirectory.Text = historyDirectory ?? TranslationHistory.DefaultDirectory;

        _lblSaveStatus.Text = $"已保存：{DateTime.Now:HH:mm:ss}";
        _lblSaveStatus.ForeColor = SuccessColor;
    }

    private async Task TestConnectionAsync()
    {
        _btnTest.Enabled = false;
        _lblTestResult.Text = "测试中…";
        _lblTestResult.ForeColor = SecondaryTextColor;

        try
        {
            var testSettings = new AppSettings
            {
                BaseUrl = _txtBaseUrl.Text.Trim(),
                ApiKey = _txtApiKey.Text,
                Model = _txtModel.Text.Trim(),
                ThinkingLevel = SelectedThinkingLevel,
                TimeoutSeconds = (int)_numTimeout.Value,
            };
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            var result = await ApiConnectionTest.RunAsync(testSettings, new DeepSeekClient(http), DiagnosticLog.Default);
            if (IsDisposed)
                return;
            _lblTestResult.Text = result.Message;
            _lblTestResult.ForeColor = result.Success ? SuccessColor : ErrorColor;
        }
        finally
        {
            if (!IsDisposed)
                _btnTest.Enabled = true;
        }
    }
}
