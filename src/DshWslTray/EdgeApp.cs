using System.Diagnostics;
using System.Text;
using Microsoft.Win32;

namespace DshWslTray;

internal sealed class EdgeApp
{
    private const string AppWindowClass = "Chrome_WidgetWin_1";
    private const string WindowTitlePrefix = "DeepSeek Harness";
    private readonly string _userDataDirectory;
    private string? _edgePath;
    private string? _lastUrl;

    public EdgeApp()
    {
        _userDataDirectory = Path.Combine(Settings.DataDirectory, "edge-profile");
    }

    public string UserDataDirectory => _userDataDirectory;

    public string? EdgePath => _edgePath ??= FindEdge();

    public bool HasAppWindow => FindWindows().Count > 0;

    public void Open(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new InvalidOperationException("DSH 地址为空，无法打开窗口。");
        }

        var edge = _edgePath ??= FindEdge()
            ?? throw new FileNotFoundException("未找到 Microsoft Edge（msedge.exe）。");

        if (_lastUrl == url)
        {
            var existing = FindWindows();
            if (existing.Count > 0 && FocusWindow(existing[0]))
            {
                return;
            }
        }

        // A different URL means a new DSH process/token (or an unknown leftover
        // window): close our old app windows so only one clean window remains.
        CloseAppWindows();
        Directory.CreateDirectory(_userDataDirectory);

        var startInfo = new ProcessStartInfo
        {
            FileName = edge,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(edge) ?? AppContext.BaseDirectory,
        };
        startInfo.ArgumentList.Add("--app=" + url);
        startInfo.ArgumentList.Add("--user-data-dir=" + _userDataDirectory);
        startInfo.ArgumentList.Add("--no-first-run");
        startInfo.ArgumentList.Add("--no-default-browser-check");
        startInfo.ArgumentList.Add("--disable-background-mode");
        startInfo.ArgumentList.Add("--disable-sync");
        startInfo.ArgumentList.Add("--disable-features=msEdgeFirstRunExperience,msEdgeOnRampFRE");
        startInfo.ArgumentList.Add("--window-size=1320,880");

        Process.Start(startInfo);
        _lastUrl = url;

        // Let Edge create the app window before returning, so an immediate
        // second tray click focuses the existing window.
        for (var i = 0; i < 25; i++)
        {
            if (FindWindows().Count > 0)
            {
                break;
            }
            Thread.Sleep(100);
        }
    }

    public void CloseAppWindows()
    {
        var windows = FindWindows();
        if (windows.Count == 0)
        {
            _lastUrl = null;
            return;
        }

        foreach (var window in windows)
        {
            NativeMethods.PostMessage(window, NativeMethods.WmClose, IntPtr.Zero, IntPtr.Zero);
        }
        for (var i = 0; i < 30; i++)
        {
            if (FindWindows().Count == 0)
            {
                break;
            }
            Thread.Sleep(100);
        }

        var remaining = FindWindows().Count;
        if (remaining > 0)
        {
            Log.Warn($"Edge app window did not close within 3 seconds ({remaining} remaining)");
        }
        _lastUrl = null;
    }

    private static List<IntPtr> FindWindows()
    {
        var result = new List<IntPtr>();
        NativeMethods.EnumWindows((window, _) =>
        {
            if (IsOurWindow(window))
            {
                result.Add(window);
            }
            return true;
        }, IntPtr.Zero);
        return result;
    }

    private static bool IsOurWindow(IntPtr window)
    {
        if (!NativeMethods.IsWindowVisible(window))
        {
            return false;
        }

        var className = new StringBuilder(256);
        NativeMethods.GetClassName(window, className, className.Capacity);
        if (!className.ToString().Equals(AppWindowClass, StringComparison.Ordinal))
        {
            return false;
        }

        var titleBuilder = new StringBuilder(512);
        NativeMethods.GetWindowText(window, titleBuilder, titleBuilder.Capacity);
        var title = titleBuilder.ToString();
        if (!title.StartsWith(WindowTitlePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        // A normal Edge tab/window ends with "Microsoft Edge"; the app-mode
        // window does not, so its title stays just "DeepSeek Harness".
        if (title.Contains("Microsoft Edge", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName.Equals("msedge", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool FocusWindow(IntPtr window)
    {
        if (!NativeMethods.IsWindow(window))
        {
            return false;
        }

        if (NativeMethods.IsIconic(window))
        {
            NativeMethods.ShowWindowAsync(window, NativeMethods.SwRestore);
        }
        else
        {
            NativeMethods.ShowWindowAsync(window, NativeMethods.SwShow);
        }

        var foreground = NativeMethods.GetForegroundWindow();
        var foregroundThread = foreground == IntPtr.Zero
            ? 0
            : NativeMethods.GetWindowThreadProcessId(foreground, out _);
        var targetThread = NativeMethods.GetWindowThreadProcessId(window, out _);
        var currentThread = NativeMethods.GetCurrentThreadId();
        var attachedForeground = false;
        var attachedTarget = false;
        try
        {
            if (foregroundThread != 0 && foregroundThread != currentThread)
            {
                attachedForeground = NativeMethods.AttachThreadInput(currentThread, foregroundThread, true);
            }
            if (targetThread != 0 && targetThread != currentThread)
            {
                attachedTarget = NativeMethods.AttachThreadInput(currentThread, targetThread, true);
            }
            NativeMethods.BringWindowToTop(window);
            NativeMethods.SetForegroundWindow(window);
            return true;
        }
        finally
        {
            if (attachedTarget)
            {
                NativeMethods.AttachThreadInput(currentThread, targetThread, false);
            }
            if (attachedForeground)
            {
                NativeMethods.AttachThreadInput(currentThread, foregroundThread, false);
            }
        }
    }

    private static string? FindEdge()
    {
        var registryLocations = new (RegistryKey Hive, string SubKey)[]
        {
            (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe"),
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe"),
        };
        foreach (var (hive, subKey) in registryLocations)
        {
            try
            {
                using var key = hive.OpenSubKey(subKey);
                var value = key?.GetValue(null) as string;
                if (!string.IsNullOrWhiteSpace(value))
                {
                    value = value.Trim().Trim('"');
                    if (File.Exists(value))
                    {
                        return value;
                    }
                }
            }
            catch
            {
                // Try the next location.
            }
        }

        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        };
        foreach (var root in roots)
        {
            if (string.IsNullOrEmpty(root))
            {
                continue;
            }
            var candidate = Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }
}
