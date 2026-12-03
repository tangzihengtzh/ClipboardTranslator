using System.Windows.Forms;
using ClipboardTranslator.App;
using ClipboardTranslator.Diagnostics;
using ClipboardTranslator.Settings;

namespace ClipboardTranslator;

static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        var log = DiagnosticLog.Default;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            log.Write("app.ui_error", LogLevel.Error, new LogDetails(Failure: DiagnosticFailure.FromException(e.Exception)));
            MessageBox.Show($"发生未处理的异常，程序继续运行。\n{e.Exception.Message}", "ClipboardTranslator",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                log.Write("app.unhandled_error", LogLevel.Error, new LogDetails(Failure: DiagnosticFailure.FromException(ex)));
                MessageBox.Show($"发生严重异常：\n{ex.Message}", "ClipboardTranslator",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };

        using var singleInstance = new SingleInstanceManager();
        if (!singleInstance.IsFirstInstance)
        {
            singleInstance.ActivateExisting();
            return;
        }

        log.Write("app.started", details: new LogDetails(AppVersion: Application.ProductVersion));
        try
        {
            var settings = SettingsService.Load();
            Application.Run(new TrayApplicationContext(settings));
        }
        finally
        {
            log.Write("app.stopped");
        }
    }
}
