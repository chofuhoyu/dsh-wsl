using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace DshWslTray;

internal sealed class EdgeApp
{
    private const string AppWindowClass = "Chrome_WidgetWin_1";
    private const string WindowTitlePrefix = "DeepSeek Harness";
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int VkF5 = 0x74;
    private const int DefaultWindowWidth = 1320;
    private const int DefaultWindowHeight = 880;
    private static readonly TimeSpan WindowAppearTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan PageReadyTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ReloadRecoveryTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan PreviousBrowserExitTimeout = TimeSpan.FromSeconds(2);
    private readonly string _userDataDirectory;
    private string? _edgePath;
    private string? _lastUrl;
    private int _windowProcessId;
    private IntPtr _appWindow;

    public EdgeApp()
    {
        _userDataDirectory = Path.Combine(Settings.DataDirectory, "edge-profile");
    }

    public string UserDataDirectory => _userDataDirectory;

    public string? EdgePath => _edgePath ??= FindEdge();

    public bool HasAppWindow => FindWindows().Count > 0;

    /// <summary>
    /// Picks the monitor where the next DSH window will open: a live window's
    /// monitor first, otherwise the monitor of Edge's own last saved placement,
    /// otherwise Windows' primary display (where a window with no saved
    /// placement normally opens).
    /// </summary>
    public Screen GetOpenTargetScreen()
    {
        try
        {
            var existing = FindWindows();
            if (existing.Count > 0 &&
                NativeMethods.GetWindowRect(existing[0], out var rect))
            {
                return Screen.FromRectangle(Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom));
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Unable to determine the existing DSH window's display: " + ex.Message);
        }

        var placement = ReadSavedPlacement();
        if (placement != null)
        {
            var screen = DisplayLayout.FindScreenForPlacement(placement);
            if (screen != null)
            {
                return screen;
            }
        }
        return DisplayLayout.PrimaryScreen();
    }

    public bool Open(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new InvalidOperationException("DSH 地址为空，无法打开窗口。");
        }

        var edge = _edgePath ??= FindEdge()
            ?? throw new FileNotFoundException("未找到 Microsoft Edge（msedge.exe）。");

        var existing = FindWindows();
        if (_lastUrl == url && existing.Count > 0)
        {
            RememberWindowProcess(existing[0]);
            if (FocusWindow(existing[0]) && EnsurePageReady(existing[0]))
            {
                return true;
            }
            Log.Warn("Existing DSH window could not be confirmed ready; recreating it");
            existing = FindWindows();
        }

        // A different URL means a new DSH process/token (or an unknown leftover
        // window): close our old app windows so only one clean window remains.
        if (existing.Count > 0)
        {
            CloseAppWindows();
        }
        else
        {
            // The user closed the Edge window from its title bar. Edge's
            // browser process can outlive the window briefly; launching a new
            // instance during that shutdown can leave a window stuck on the
            // boot screen. Wait for our previous browser process to finish,
            // then start Edge from a clean state.
            _lastUrl = null;
            WaitForPreviousBrowserExit();
        }
        Directory.CreateDirectory(_userDataDirectory);
        DisableTranslateOffer();
        var savedPlacement = ReadSavedPlacement();
        var savedScreen = savedPlacement == null
            ? null
            : DisplayLayout.FindScreenForPlacement(savedPlacement);
        var restoreSavedPlacement = savedPlacement != null && savedScreen != null;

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
        if (restoreSavedPlacement)
        {
            // Edge saves the app window's last position and size in its profile
            // but a fresh --app process does not restore it by itself. Pass
            // those exact values at launch so the window is born at the user's
            // last chosen position instead of appearing on one display and
            // being moved to another. This is Edge's own saved placement, not
            // a hard-coded monitor preference.
            startInfo.ArgumentList.Add($"--window-position={savedPlacement!.Left},{savedPlacement.Top}");
            startInfo.ArgumentList.Add($"--window-size={savedPlacement.Width},{savedPlacement.Height}");
            Log.Info($"Opening DSH window at Edge's saved placement on {savedScreen!.DeviceName}: " +
                     $"{savedPlacement.Left},{savedPlacement.Top} ({savedPlacement.Width}x{savedPlacement.Height})");
        }
        else
        {
            // No saved placement on a connected display: keep a sensible
            // initial size and let Windows/Edge decide where to put it.
            startInfo.ArgumentList.Add($"--window-size={DefaultWindowWidth},{DefaultWindowHeight}");
            Log.Info("No saved DSH window placement on a connected display; letting Edge choose its initial position");
        }

        var windowsBeforeLaunch = SnapshotMsEdgeWindows();
        Process.Start(startInfo);
        _lastUrl = url;

        // Edge can need several seconds to create its window after the previous
        // instance has exited. Wait for the real window and bring it to the
        // foreground. Without that last step the new window can stay behind
        // another app while its web page still looks like it is loading
        // forever. Placement is deliberately left to Edge/Windows.
        var window = WaitForNewWindow(windowsBeforeLaunch, WindowAppearTimeout);
        if (window == IntPtr.Zero)
        {
            Log.Error($"Edge app window did not appear within {WindowAppearTimeout.TotalSeconds:0} seconds");
            return false;
        }
        RememberWindowProcess(window);
        if (!FocusWindow(window))
        {
            Log.Warn("Edge app window was created but Windows did not confirm it as the foreground window");
        }
        if (!EnsurePageReady(window))
        {
            Log.Error("Edge app window stayed at its loading title even after reloading; DSH page did not open");
            return false;
        }
        return true;
    }

    private IntPtr WaitForNewWindow(HashSet<IntPtr> windowsBeforeLaunch, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            var found = IntPtr.Zero;
            NativeMethods.EnumWindows((window, _) =>
            {
                if (window != IntPtr.Zero &&
                    !windowsBeforeLaunch.Contains(window) &&
                    IsVisibleEdgeAppWindow(window))
                {
                    found = window;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            if (found != IntPtr.Zero)
            {
                return found;
            }
            Thread.Sleep(25);
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// Edge occasionally creates its app window before the navigation has
    /// committed: the title stays at the 127.0.0.1 URL with the loading
    /// spinner even though the DSH server is healthy. A refresh recovers it
    /// immediately. Detect that state and send F5 to our own window; retry a
    /// couple of times before reporting failure.
    /// </summary>
    private bool EnsurePageReady(IntPtr window)
    {
        if (WaitForLoadedTitle(window, PageReadyTimeout))
        {
            return true;
        }
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            if (!NativeMethods.IsWindow(window))
            {
                return false;
            }
            Log.Warn($"Edge DSH window is still loading with title '{ReadWindowTitle(window)}'; reloading it (attempt {attempt})");
            FocusWindow(window);
            ReloadWindow(window);
            if (WaitForLoadedTitle(window, ReloadRecoveryTimeout))
            {
                Log.Info($"Reloading the Edge DSH window recovered the page (attempt {attempt})");
                return true;
            }
        }
        return IsLoadedTitle(window);
    }

    private static bool WaitForLoadedTitle(IntPtr window, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        do
        {
            if (!NativeMethods.IsWindow(window))
            {
                return false;
            }
            if (IsLoadedTitle(window))
            {
                return true;
            }
            Thread.Sleep(50);
        } while (stopwatch.Elapsed < timeout);
        return IsLoadedTitle(window);
    }

    private static bool IsLoadedTitle(IntPtr window)
    {
        var title = ReadWindowTitle(window);
        // A normal Edge tab/window ends with "Microsoft Edge"; the app-mode
        // window does not, so its loaded title stays just "DeepSeek Harness".
        return title.StartsWith(WindowTitlePrefix, StringComparison.OrdinalIgnoreCase) &&
               !title.Contains("Microsoft Edge", StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadWindowTitle(IntPtr window)
    {
        var title = new StringBuilder(512);
        NativeMethods.GetWindowText(window, title, title.Capacity);
        return title.ToString();
    }

    private static void ReloadWindow(IntPtr window)
    {
        // The window was just focused by FocusWindow. Post the refresh to that
        // exact window rather than injecting input into whatever has focus.
        NativeMethods.PostMessage(window, WmKeyDown, new IntPtr(VkF5), IntPtr.Zero);
        Thread.Sleep(30);
        NativeMethods.PostMessage(window, WmKeyUp, new IntPtr(VkF5), IntPtr.Zero);
    }

    private void RememberWindowProcess(IntPtr window)
    {
        if (NativeMethods.GetWindowThreadProcessId(window, out var processId) != 0 && processId != 0)
        {
            _windowProcessId = (int)processId;
            _appWindow = window;
        }
    }

    private void WaitForPreviousBrowserExit()
    {
        var processId = Interlocked.Exchange(ref _windowProcessId, 0);
        _appWindow = IntPtr.Zero;
        if (processId == 0)
        {
            return;
        }
        try
        {
            using var process = Process.GetProcessById(processId);
            if (!process.ProcessName.Equals("msedge", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            if (!process.HasExited)
            {
                var waited = Stopwatch.StartNew();
                if (!process.WaitForExit((int)PreviousBrowserExitTimeout.TotalMilliseconds))
                {
                    Log.Warn($"Previous Edge process {processId} was still exiting after {waited.ElapsedMilliseconds} ms");
                }
            }
        }
        catch (ArgumentException)
        {
            // Already exited; this is the normal fast path.
        }
        catch (InvalidOperationException)
        {
            // Exited while its state was being read.
        }
    }

    public void CloseAppWindows()
    {
        var windows = FindWindows();
        if (windows.Count == 0)
        {
            _appWindow = IntPtr.Zero;
            _lastUrl = null;
            return;
        }

        var processIds = new HashSet<int>();
        foreach (var window in windows)
        {
            if (NativeMethods.GetWindowThreadProcessId(window, out var processId) != 0 && processId != 0)
            {
                processIds.Add((int)processId);
            }
            NativeMethods.PostMessage(window, NativeMethods.WmClose, IntPtr.Zero, IntPtr.Zero);
        }
        for (var i = 0; i < 50; i++)
        {
            if (FindWindows().Count == 0 && ProcessesExited(processIds))
            {
                break;
            }
            Thread.Sleep(100);
        }

        var remaining = FindWindows().Count;
        if (remaining > 0)
        {
            Log.Warn($"Edge app window did not close within 5 seconds ({remaining} remaining)");
        }
        else if (!ProcessesExited(processIds))
        {
            Log.Warn("Edge process is still exiting after its app window closed");
        }
        _appWindow = IntPtr.Zero;
        _windowProcessId = 0;
        _lastUrl = null;
    }

    private static bool ProcessesExited(IEnumerable<int> processIds)
    {
        foreach (var processId in processIds)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                if (!process.HasExited)
                {
                    return false;
                }
            }
            catch (ArgumentException)
            {
                // The process is already gone.
            }
            catch (InvalidOperationException)
            {
                // The process exited while its state was being read.
            }
        }
        return true;
    }

    /// <summary>
    /// Reads the last app-window placement Edge saved in its dedicated profile.
    /// Edge writes browser.app_window_placement when the app window closes;
    /// this is the user's actual last position and size, not a preferred
    /// monitor. Returns null when there is no usable placement yet.
    /// </summary>
    private EdgeWindowPlacement? ReadSavedPlacement()
    {
        try
        {
            var preferencesPath = Path.Combine(_userDataDirectory, "Default", "Preferences");
            if (!File.Exists(preferencesPath))
            {
                return null;
            }
            var preferences = JsonNode.Parse(File.ReadAllText(preferencesPath, Encoding.UTF8)) as JsonObject;
            var placement = FindPlacement(preferences?["browser"]?["app_window_placement"]);
            return placement is { IsUsable: true } ? placement : null;
        }
        catch (Exception ex)
        {
            Log.Warn("Unable to read Edge's saved window placement: " + ex.Message);
            return null;
        }
    }

    private static EdgeWindowPlacement? FindPlacement(JsonNode? node)
    {
        if (node is not JsonObject obj)
        {
            return null;
        }

        if (TryReadInt(obj, "left", out var left) &&
            TryReadInt(obj, "top", out var top) &&
            TryReadInt(obj, "right", out var right) &&
            TryReadInt(obj, "bottom", out var bottom) &&
            TryReadInt(obj, "work_area_left", out var workAreaLeft) &&
            TryReadInt(obj, "work_area_top", out var workAreaTop) &&
            TryReadInt(obj, "work_area_right", out var workAreaRight) &&
            TryReadInt(obj, "work_area_bottom", out var workAreaBottom))
        {
            var placement = new EdgeWindowPlacement(
                left, top, right, bottom,
                workAreaLeft, workAreaTop, workAreaRight, workAreaBottom);
            if (placement.IsUsable)
            {
                return placement;
            }
        }

        foreach (var property in obj)
        {
            var found = FindPlacement(property.Value);
            if (found != null)
            {
                return found;
            }
        }
        return null;
    }

    private static bool TryReadInt(JsonObject obj, string key, out int value)
    {
        value = 0;
        if (obj[key] is not JsonValue jsonValue)
        {
            return false;
        }
        if (jsonValue.TryGetValue<int>(out value))
        {
            return true;
        }
        if (jsonValue.TryGetValue<long>(out var longValue) &&
            longValue >= int.MinValue &&
            longValue <= int.MaxValue)
        {
            value = (int)longValue;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Edge offers to translate pages whose language differs from the browser UI
    /// language (for example DSH's English page on a Chinese Windows). The dedicated
    /// app profile is ours, so turn that offer off in its Preferences before every
    /// launch. The command-line Translate switches do not stop the bubble.
    /// </summary>
    private void DisableTranslateOffer()
    {
        try
        {
            var profileDirectory = Path.Combine(_userDataDirectory, "Default");
            Directory.CreateDirectory(profileDirectory);
            var preferencesPath = Path.Combine(profileDirectory, "Preferences");

            JsonObject preferences;
            if (File.Exists(preferencesPath))
            {
                var raw = File.ReadAllText(preferencesPath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(raw))
                {
                    preferences = new JsonObject();
                }
                else
                {
                    preferences = JsonNode.Parse(raw) as JsonObject
                        ?? throw new InvalidDataException("Edge Preferences root is not an object");
                }
            }
            else
            {
                preferences = new JsonObject();
            }

            if (preferences["translate"] is not JsonObject translate)
            {
                translate = new JsonObject();
                preferences["translate"] = translate;
            }

            if (translate["enabled"] is JsonValue enabledValue
                && enabledValue.TryGetValue<bool>(out var enabled)
                && !enabled)
            {
                return;
            }

            translate["enabled"] = false;
            var json = preferences.ToJsonString(new JsonSerializerOptions
            {
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
            var tempPath = preferencesPath + ".dsh-wsl.tmp";
            try
            {
                File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(tempPath, preferencesPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
        }
        catch (Exception ex)
        {
            // Never block opening DSH because the profile preference could not be
            // updated; the window still opens, at worst with Edge's translate offer.
            Log.Warn("Unable to disable Edge's translate offer: " + ex.Message);
        }
    }

    private List<IntPtr> FindWindows()
    {
        var result = new List<IntPtr>();
        if (_appWindow != IntPtr.Zero && !NativeMethods.IsWindow(_appWindow))
        {
            _appWindow = IntPtr.Zero;
        }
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

    private static bool IsVisibleEdgeAppWindow(IntPtr window)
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

        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        if (processId == 0)
        {
            return false;
        }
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

    private static HashSet<IntPtr> SnapshotMsEdgeWindows()
    {
        var result = new HashSet<IntPtr>();
        NativeMethods.EnumWindows((window, _) =>
        {
            if (IsVisibleEdgeAppWindow(window))
            {
                result.Add(window);
            }
            return true;
        }, IntPtr.Zero);
        return result;
    }

    private bool IsOurWindow(IntPtr window)
    {
        if (!IsVisibleEdgeAppWindow(window))
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        // A window we just launched may still have the URL as its title while
        // the page is loading. Track it by handle + browser pid until the real
        // title arrives, otherwise the launcher cannot see or recover it.
        if (window == _appWindow && (int)processId == _windowProcessId)
        {
            return true;
        }
        return IsLoadedTitle(window);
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

        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (NativeMethods.GetForegroundWindow() == window)
            {
                return true;
            }
            if (TrySetForeground(window))
            {
                return true;
            }
            Thread.Sleep(50);
        }
        return NativeMethods.GetForegroundWindow() == window;
    }

    private static bool TrySetForeground(IntPtr window)
    {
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
        if (NativeMethods.GetForegroundWindow() == window)
        {
            return true;
        }

        // Windows' foreground lock can reject SetForegroundWindow when the
        // request comes from the tray after the user double-clicked a shortcut
        // (a short-lived second instance, not the tray, owns foreground
        // permission). A synthetic Alt key press releases that lock; only do
        // this when the normal request was refused, and only as part of an
        // explicit "open DSH" action.
        NativeMethods.keybd_event(NativeMethods.VkMenu, 0, 0, UIntPtr.Zero);
        try
        {
            NativeMethods.BringWindowToTop(window);
            NativeMethods.SetForegroundWindow(window);
        }
        finally
        {
            NativeMethods.keybd_event(NativeMethods.VkMenu, 0, NativeMethods.KeyEventKeyUp, UIntPtr.Zero);
        }
        if (NativeMethods.GetForegroundWindow() == window)
        {
            return true;
        }
        NativeMethods.SwitchToThisWindow(window, true);
        return NativeMethods.GetForegroundWindow() == window;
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
