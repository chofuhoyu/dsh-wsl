using System.Runtime.InteropServices;

namespace DshWslTray;

internal static class ShortcutHelper
{
    public const string ShortcutName = "DeepSeek Harness (WSL)";

    public static string DesktopShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), ShortcutName + ".lnk");

    public static string StartupShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), ShortcutName + ".lnk");

    public static bool StartupShortcutExists => File.Exists(StartupShortcutPath);

    public static string ExecutablePath
    {
        get
        {
            var processPath = Environment.ProcessPath;
            if (processPath != null && Path.GetFileName(processPath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            {
                var appHost = Path.Combine(AppContext.BaseDirectory, "DshWslTray.exe");
                if (File.Exists(appHost))
                {
                    return appHost;
                }
            }
            return processPath ?? Path.Combine(AppContext.BaseDirectory, "DshWslTray.exe");
        }
    }

    public static void CreateDesktopShortcut()
    {
        CreateShortcutFile(
            DesktopShortcutPath,
            arguments: "",
            description: "DeepSeek Harness（运行在 WSL2 中）");
    }

    public static void SetStartupShortcut(bool enabled)
    {
        if (!enabled)
        {
            if (File.Exists(StartupShortcutPath))
            {
                File.Delete(StartupShortcutPath);
            }
            return;
        }

        CreateShortcutFile(
            StartupShortcutPath,
            arguments: "--background",
            description: "DeepSeek Harness (WSL) 后台托盘");
    }

    private static void CreateShortcutFile(string path, string arguments, string description)
    {
        var exe = ExecutablePath;
        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("WScript.Shell 不可用");
        dynamic shell = Activator.CreateInstance(shellType)
            ?? throw new InvalidOperationException("无法创建 WScript.Shell");
        try
        {
            dynamic link = shell.CreateShortcut(path);
            try
            {
                link.TargetPath = exe;
                link.Arguments = arguments;
                link.WorkingDirectory = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory;
                link.IconLocation = exe + ",0";
                link.Description = description;
                link.WindowStyle = 1;
                link.Save();
            }
            finally
            {
                Marshal.FinalReleaseComObject(link);
            }
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }
}
