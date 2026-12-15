using System.Windows.Forms;

namespace DshWslTray;

internal static class Program
{
    public const string Version = "0.1.0";

    [STAThread]
    private static int Main(string[] args)
    {
        var background = args.Any(arg =>
            arg.Equals("--background", StringComparison.OrdinalIgnoreCase) ||
            arg.Equals("--no-open", StringComparison.OrdinalIgnoreCase));
        var showHelp = args.Any(arg => arg is "--help" or "-h" or "/?");
        string? command = null;
        foreach (var arg in args)
        {
            switch (arg.ToLowerInvariant())
            {
                case "--show":
                    command = "show";
                    break;
                case "--stop":
                    command = "stop";
                    break;
                case "--restart":
                    command = "restart";
                    break;
                case "--update":
                    command = "update";
                    break;
                case "--exit":
                    command = "exit";
                    break;
            }
        }

        try
        {
            Log.Initialize(Settings.DataDirectory);
        }
        catch
        {
            // Logging is optional at this point; continue starting.
        }

        if (showHelp)
        {
            MessageBox.Show(
                "DeepSeek Harness (WSL)\n\n" +
                "用法：DshWslTray.exe [--background] [--show|--stop|--restart|--update|--exit]\n\n" +
                "--background  只启动托盘，不自动启动 DSH 或打开窗口。\n" +
                "--show        打开或重新聚焦 DSH 窗口（默认）。\n" +
                "--stop        停止 WSL 中的 DSH（托盘继续运行）。\n" +
                "--restart     重启 WSL 中的 DSH。\n" +
                "--update      检查并更新 DSH（托盘需已在运行）。\n" +
                "--exit        停止 DSH 并退出托盘。\n\n" +
                "配置文件：" + Settings.DefaultPath + "\n" +
                "日志：" + Log.LogFile,
                "DeepSeek Harness (WSL)",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return 0;
        }

        using var mutex = new Mutex(true, SingleInstance.MutexName, out var createdNew);
        if (!createdNew)
        {
            var message = command ?? (background ? null : "show");
            if (message != null && !SingleInstance.Send(message))
            {
                Log.Warn($"Unable to send '{message}' to the running tray instance");
                return 1;
            }
            return 0;
        }

        if (command != null && command != "show")
        {
            // The tray is not running, so there is nothing to control.
            Log.Info($"Control command '{command}' ignored because the tray is not running");
            return 1;
        }

        var settings = Settings.Load();
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, eventArgs) =>
            Log.Error("UI thread exception: " + eventArgs.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
            Log.Error("Unhandled exception: " + eventArgs.ExceptionObject);

        using var context = new TrayAppContext(settings, background);
        Application.Run(context);
        return 0;
    }
}
