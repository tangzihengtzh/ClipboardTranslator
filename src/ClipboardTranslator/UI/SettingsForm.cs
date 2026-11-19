using System.Net.Http.Headers;
using System.Text.Json;
using ClipboardTranslator.Api;
using ClipboardTranslator.History;
using ClipboardTranslator.Settings;

namespace ClipboardTranslator.UI;

public sealed partial class SettingsForm : Form
{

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
        _settings.Hotkey = _hotkeyBox.Value;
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
            string baseUrl = _txtBaseUrl.Text.Trim();
            string apiKey = _txtApiKey.Text;
            string model = _txtModel.Text.Trim();
            int timeout = (int)_numTimeout.Value;

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(timeout) };
            var request = new ChatCompletionRequest
            {
                Model = model,
                Messages = new List<ChatMessage> { new ChatMessage { Role = "user", Content = "请回复 OK" } },
                Temperature = 0,
            };
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/chat/completions");
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            httpRequest.Content = new StringContent(JsonSerializer.Serialize(request), System.Text.Encoding.UTF8, "application/json");

            using var response = await http.SendAsync(httpRequest);
            int status = (int)response.StatusCode;

            if (status == 200)
            {
                _lblTestResult.Text = "连接成功";
                _lblTestResult.ForeColor = SuccessColor;
            }
            else
            {
                _lblTestResult.Text = status switch
                {
                    400 => "400：请求参数错误",
                    401 => "401：API Key 无效",
                    403 => "403：请求被拒绝",
                    429 => "429：请求过于频繁",
                    _ => $"HTTP {status}",
                };
                _lblTestResult.ForeColor = ErrorColor;
            }
        }
        catch (TaskCanceledException)
        {
            _lblTestResult.Text = "请求超时";
            _lblTestResult.ForeColor = ErrorColor;
        }
        catch (Exception)
        {
            _lblTestResult.Text = "连接失败";
            _lblTestResult.ForeColor = ErrorColor;
        }
        finally
        {
            _btnTest.Enabled = true;
        }
    }
}
