using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Windows.Forms;
using ClipboardTranslator.Api;
using ClipboardTranslator.App;
using ClipboardTranslator.Clipboard;
using ClipboardTranslator.Diagnostics;
using ClipboardTranslator.History;
using ClipboardTranslator.Hotkeys;
using ClipboardTranslator.Resources;
using ClipboardTranslator.Settings;
using ClipboardTranslator.Translation;
using ClipboardTranslator.UI;

namespace ClipboardTranslator;

/// <summary>
/// 隐藏消息窗口：用于接收全局热键 WM_HOTKEY 消息。
/// </summary>
internal sealed class HiddenHotkeyWindow : Form
{
    public event EventHandler? HotkeyPressed;

    public HiddenHotkeyWindow()
    {
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.None;
        WindowState = FormWindowState.Minimized;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WM_HOTKEY)
        {
            HotkeyPressed?.Invoke(this, EventArgs.Empty);
            return;
        }
        base.WndProc(ref m);
    }
}

/// <summary>
/// 托盘 ApplicationContext：负责生命周期、托盘、热键和翻译流程。
/// </summary>
internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly AppSettings _settings;
    private readonly NotifyIcon _trayIcon;
    private readonly HiddenHotkeyWindow _hotkeyWindow;
    private readonly HotkeyService _hotkeyService;
    private readonly TranslationService _translationService;
    private readonly ClipboardService _clipboardService;
    private readonly HttpClient _httpClient;
    private readonly DiagnosticLog _log = DiagnosticLog.Default;

    private readonly ToolStripMenuItem _translateMenu;
    private readonly ToolStripMenuItem _settingsMenu;
    private readonly ToolStripMenuItem _pauseMenu;
    private readonly ToolStripMenuItem _autoCopyMenu;
    private readonly ToolStripMenuItem _startupMenu;
    private readonly ToolStripMenuItem _aboutMenu;
    private readonly ToolStripMenuItem _exitMenu;

    private bool _hotkeyPaused;
    private DateTime _lastTriggerUtc = DateTime.MinValue;
    private CancellationTokenSource? _activeCts;
    private TranslationNoteForm? _translationNote;
    private HistoryNotebookForm? _notebook;

    public TrayApplicationContext(AppSettings settings)
    {
        _settings = settings;
        _clipboardService = new ClipboardService();
        _httpClient = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan, // TranslationService applies the current setting per request.
        };
        _translationService = new TranslationService(settings, new DeepSeekClient(_httpClient), _log);

        _hotkeyWindow = new HiddenHotkeyWindow();
        _hotkeyWindow.HotkeyPressed += OnHotkeyPressed;

        _hotkeyService = new HotkeyService(_hotkeyWindow.Handle);

        _translateMenu = new ToolStripMenuItem("翻译当前剪贴板");
        _translateMenu.Click += (_, _) => TriggerTranslation();

        _settingsMenu = new ToolStripMenuItem("设置");
        _settingsMenu.Click += (_, _) => OpenSettings();

        _pauseMenu = new ToolStripMenuItem("暂停热键");
        _pauseMenu.Click += (_, _) => TogglePause();

        _autoCopyMenu = new ToolStripMenuItem("自动复制结果");
        _autoCopyMenu.CheckOnClick = true;
        _autoCopyMenu.Checked = settings.AutoCopyResult;
        _autoCopyMenu.CheckedChanged += (_, _) =>
        {
            _settings.AutoCopyResult = _autoCopyMenu.Checked;
            SettingsService.Save(_settings);
        };

        var noteMenu = new ToolStripMenuItem("显示翻译便签")
        {
            CheckOnClick = true,
            Checked = settings.ShowTranslationNote,
        };
        noteMenu.CheckedChanged += (_, _) =>
        {
            _settings.ShowTranslationNote = noteMenu.Checked;
            if (!noteMenu.Checked)
                CloseCurrentNote();
            SettingsService.Save(_settings);
        };

        _startupMenu = new ToolStripMenuItem("开机自启动");
        _startupMenu.Click += (_, _) => ToggleStartup();

        var historyMenu = new ToolStripMenuItem("打开翻译学习册");
        historyMenu.Click += (_, _) => OpenNotebook();

        var logMenu = new ToolStripMenuItem("打开日志目录");
        logMenu.Click += (_, _) => OpenLogDirectory();

        _aboutMenu = new ToolStripMenuItem("关于");
        _aboutMenu.Click += (_, _) => ShowAbout();

        _exitMenu = new ToolStripMenuItem("退出");
        _exitMenu.Click += (_, _) => ExitApplication();

        var menu = new ContextMenuStrip();
        menu.Items.Add(_translateMenu);
        menu.Items.Add(_settingsMenu);
        menu.Items.Add(_pauseMenu);
        menu.Items.Add(_autoCopyMenu);
        menu.Items.Add(noteMenu);
        menu.Items.Add(_startupMenu);
        menu.Items.Add(historyMenu);
        menu.Items.Add(logMenu);
        menu.Opening += (_, _) => RefreshStartupMenu();
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_aboutMenu);
        menu.Items.Add(_exitMenu);

        _trayIcon = new NotifyIcon
        {
            Icon = TrayIconFactory.Create(),
            Text = "剪贴板中英翻译助手",
            ContextMenuStrip = menu,
            Visible = true,
        };

        // 注册热键
        if (!_hotkeyService.TryRegister(settings.Hotkey, out string? error))
        {
            ShowBalloon("热键注册失败", error!, ToolTipIcon.Warning);
        }
    }

    private void OnHotkeyPressed(object? sender, EventArgs e)
    {
        if (_hotkeyPaused)
            return;

        // 防抖：300ms 内重复触发只处理一次
        var now = DateTime.UtcNow;
        if ((now - _lastTriggerUtc).TotalMilliseconds < _settings.DebounceMilliseconds)
            return;
        _lastTriggerUtc = now;

        TriggerTranslation();
    }

    private async void TriggerTranslation()
    {
        // 剪贴板读取必须在 UI 线程（STA + 消息泵），不可放入后台线程
        var (readResult, text) = _clipboardService.TryGetText();
        if (readResult != ClipboardService.ReadResult.Success)
        {
            _log.Write("clipboard.read_failed", LogLevel.Warning,
                new LogDetails(Failure: new DiagnosticFailure(readResult.ToString())));
        }
        switch (readResult)
        {
            case ClipboardService.ReadResult.Empty:
                ShowBalloon("翻译失败", "剪贴板中没有可翻译的文本。", ToolTipIcon.Warning);
                return;
            case ClipboardService.ReadResult.NotText:
                ShowBalloon("翻译失败", "当前剪贴板内容不是文本。", ToolTipIcon.Warning);
                return;
            case ClipboardService.ReadResult.Unavailable:
                ShowBalloon("翻译失败", "剪贴板暂时被其他程序占用，请稍后重试。", ToolTipIcon.Warning);
                return;
        }

        string source = text!.Trim();
        Screen screen = Screen.FromPoint(Cursor.Position);
        _activeCts?.Cancel();
        var cts = new CancellationTokenSource();
        _activeCts = cts;
        var token = cts.Token;

        try
        {
            var outcome = await _translationService.TranslateTextAsync(source, token);
            if (token.IsCancellationRequested || outcome.Cancelled)
                return;

            if (!outcome.Success)
            {
                ShowBalloon("翻译失败", outcome.ErrorMessage ?? "未知错误", ToolTipIcon.Error);
                return;
            }

            var direction = outcome.Direction!.Value;
            string result = outcome.ResultText!;
            bool historyFailed = false;
            if (_settings.HistoryEnabled)
            {
                string? directory = _settings.HistoryDirectory;
                try
                {
                    await Task.Run(() => TranslationHistory.Save(directory, source, direction, result, outcome.Terms));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                    ArgumentException or NotSupportedException or SecurityException)
                {
                    _log.Write("history.save_failed", LogLevel.Warning,
                        new LogDetails(Failure: DiagnosticFailure.FromException(ex, "write_failed")));
                    historyFailed = true;
                }
            }

            if (!token.IsCancellationRequested)
                ShowResult(screen, source, direction, result, outcome.Terms, historyFailed);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _log.Write("translation.display_failed", LogLevel.Error,
                new LogDetails(Failure: DiagnosticFailure.FromException(ex)));
            if (!token.IsCancellationRequested)
                ShowBalloon("翻译失败", "发生未知错误，请查看日志。", ToolTipIcon.Error);
        }
        finally
        {
            if (ReferenceEquals(_activeCts, cts))
                _activeCts = null;
            cts.Dispose();
        }
    }

    private void ShowResult(Screen screen, string source, TranslationDirection direction, string text,
        IReadOnlyList<TranslationTerm> terms, bool historyFailed)
    {
        bool copied = _settings.AutoCopyResult && _clipboardService.TrySetText(text);
        if (_settings.ShowTranslationNote)
        {
            CloseCurrentNote();
            var note = new TranslationNoteForm(source, text, direction, terms, copied, historyFailed, _clipboardService.TrySetText);
            _translationNote = note;
            note.FormClosed += OnNoteClosed;
            note.RestorePosition(screen, _settings.LastNotePosition);
            note.Show();
            return;
        }

        string preview = text.Length > 180 ? text[..180] + "…" : text;
        string copyStatus = copied ? "\n（已自动复制）" : "";
        string historyStatus = historyFailed ? "\n（历史未保存，请检查目录）" : "";
        ShowBalloon(NoteTheme.DirectionLabel(direction), preview + copyStatus + historyStatus, ToolTipIcon.Info);
    }

    private void OnNoteClosed(object? sender, FormClosedEventArgs e)
    {
        _translationNote = null;
        if (e.CloseReason != CloseReason.UserClosing || sender is not TranslationNoteForm note)
            return;

        var position = new TranslationNotePosition(note.Left, note.Top);
        if (position == _settings.LastNotePosition)
            return;

        _settings.LastNotePosition = position;
        try
        {
            SettingsService.Save(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException)
        {
            ShowBalloon("便签位置未写入配置", "本次运行仍会记住位置，请检查配置目录的访问权限。", ToolTipIcon.Warning);
        }
    }

    private void CloseCurrentNote()
    {
        if (_translationNote is not { } note)
            return;

        // 自动替换便签、关闭便签功能和退出应用时，保留上次主动关闭的位置。
        note.FormClosed -= OnNoteClosed;
        _translationNote = null;
        note.Close();
    }

    private void RefreshStartupMenu()
    {
        try
        {
            _startupMenu.Checked = StartupService.IsEnabled();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            _startupMenu.CheckState = CheckState.Indeterminate;
        }
    }

    private void ToggleStartup()
    {
        try
        {
            StartupService.SetEnabled(!StartupService.IsEnabled());
            RefreshStartupMenu();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException)
        {
            ShowBalloon("自启动设置失败", ex.Message, ToolTipIcon.Warning);
        }
    }

    private void OpenNotebook()
    {
        if (_notebook is not null)
        {
            if (_notebook.WindowState == FormWindowState.Minimized)
                _notebook.WindowState = FormWindowState.Normal;
            _notebook.Activate();
            return;
        }

        var notebook = new HistoryNotebookForm(() => _settings.HistoryDirectory);
        _notebook = notebook;
        notebook.FormClosed += (_, _) => _notebook = null;
        notebook.Show();
    }

    private void OpenLogDirectory()
    {
        try
        {
            Directory.CreateDirectory(_log.DirectoryPath);
            using var process = Process.Start(new ProcessStartInfo(_log.DirectoryPath) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or Win32Exception)
        {
            _log.Write("logs.open_failed", LogLevel.Warning, new LogDetails(Failure: DiagnosticFailure.FromException(ex)));
            ShowBalloon("无法打开日志目录", "请检查本地应用数据目录的访问权限。", ToolTipIcon.Warning);
        }
    }

    private void ShowBalloon(string title, string message, ToolTipIcon icon)
    {
        const int maxLength = 255;
        string body = message.Length > maxLength ? message[..maxLength] : message;
        _trayIcon.BalloonTipTitle = title;
        _trayIcon.BalloonTipText = body;
        _trayIcon.BalloonTipIcon = icon;
        _trayIcon.ShowBalloonTip(4000);
    }

    private void TogglePause()
    {
        _hotkeyPaused = !_hotkeyPaused;
        _pauseMenu.Text = _hotkeyPaused ? "恢复热键" : "暂停热键";
    }

    private HotkeyConfig? _hotkeyBeforeSettings;

    private void OpenSettings()
    {
        _hotkeyBeforeSettings = new HotkeyConfig
        {
            Ctrl = _settings.Hotkey.Ctrl,
            Alt = _settings.Hotkey.Alt,
            Shift = _settings.Hotkey.Shift,
            Key = _settings.Hotkey.Key,
        };
        var form = new UI.SettingsForm(_settings, OnSettingsSaved);
        form.Show();
    }

    /// <summary>
    /// 设置窗口点击保存时回调：热键变更先注销-注册-失败回滚，再持久化。
    /// </summary>
    private void OnSettingsSaved()
    {
        var oldHotkey = _hotkeyBeforeSettings ?? _settings.Hotkey;

        // 热键变更：先注销旧热键，尝试注册新热键，失败则回滚
        bool hotkeyChanged = !HotkeyEqual(oldHotkey, _settings.Hotkey);
        if (hotkeyChanged)
        {
            _hotkeyService.Unregister();
            if (_hotkeyService.TryRegister(_settings.Hotkey, out string? hotkeyError))
            {
                ShowBalloon("热键已更新", $"新热键：{_settings.Hotkey}", ToolTipIcon.Info);
            }
            else
            {
                // 注册失败：恢复旧热键
                _hotkeyService.TryRegister(oldHotkey, out _);
                _settings.Hotkey = oldHotkey;
                ShowBalloon("热键更新失败", hotkeyError!, ToolTipIcon.Warning);
            }
        }

        SettingsService.Save(_settings);
        _log.Write("settings.saved", details: new LogDetails(TimeoutSeconds: _settings.TimeoutSeconds,
            IncludeTerms: _settings.TermHighlightingEnabled, ThinkingLevel: _settings.ThinkingLevel));
    }

    private static bool HotkeyEqual(HotkeyConfig a, HotkeyConfig b)
    {
        return a.Ctrl == b.Ctrl && a.Alt == b.Alt && a.Shift == b.Shift && a.Key == b.Key;
    }

    private void ShowAbout()
    {
        MessageBox.Show(
            $"ClipboardTranslator V{Application.ProductVersion}\n\n" +
            "复制文本后按 Ctrl + Alt + Shift + T 即可翻译。\n" +
            "翻译内容将发送到您配置的 LLM 服务。",
            "关于",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private void ExitApplication()
    {
        _activeCts?.Cancel();
        CloseCurrentNote();
        _notebook?.Close();
        _hotkeyService.Unregister();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _httpClient.Dispose();
        _hotkeyWindow.Close();
        _hotkeyWindow.Dispose();
        ExitThread();
    }
}
