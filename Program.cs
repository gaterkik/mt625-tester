using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Mt625Tester;

internal static class Program
{
    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            SetProcessDPIAware();
        }
        catch
        {
            // Старые ОС / окружение без user32 DPI API
        }

        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
        {
            AppLogger.Error("UnhandledException", Convert.ToString(e.ExceptionObject) ?? "unknown");
        };

        if (args != null && args.Length > 0)
            return CliRunner.Run(args);

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (s, e) =>
        {
            AppLogger.Error("ThreadException", e.Exception.ToString());
            MessageBox.Show(e.Exception.Message + "\n\nПодробности в логе: " + AppLogger.LogPath,
                "Ошибка Mt625Tester", MessageBoxButtons.OK, MessageBoxIcon.Error);
        };

        try
        {
            Application.Run(new MainForm());
            return 0;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Startup", ex.ToString());
            MessageBox.Show(ex.Message + "\n\nПодробности в логе: " + AppLogger.LogPath,
                "Ошибка запуска Mt625Tester", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
