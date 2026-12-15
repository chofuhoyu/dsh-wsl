using System.Windows.Forms;

namespace DshWslTray;

/// <summary>
/// Shared monitor choice for launcher-owned surfaces. The startup card and a
/// newly opened DSH window use the same target so the user never sees the card
/// on one display and the actual window on another.
/// </summary>
internal static class DisplayLayout
{
    private const int MonitorDefaultToNearest = 2;

    /// <summary>
    /// Prefer the largest secondary display (the 2K screen on the author's
    /// setup); fall back to the primary display only when there is no secondary.
    /// </summary>
    public static Screen PreferredScreen()
    {
        Screen? best = null;
        foreach (Screen screen in Screen.AllScreens)
        {
            if (screen.Primary)
            {
                continue;
            }
            if (best == null ||
                (long)screen.Bounds.Width * screen.Bounds.Height >
                (long)best.Bounds.Width * best.Bounds.Height)
            {
                best = screen;
            }
        }
        return best ?? Screen.PrimaryScreen ?? Screen.AllScreens.First();
    }

    public static Point CenterOf(Screen screen)
    {
        var bounds = screen.Bounds;
        return new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
    }

    /// <summary>Per-monitor DPI scale for the monitor containing a screen pixel.</summary>
    public static float GetScaleForPoint(Point point)
    {
        uint dpi = 0;
        try
        {
            var monitor = NativeMethods.MonitorFromPoint(
                new NativeMethods.NativePoint { X = point.X, Y = point.Y },
                MonitorDefaultToNearest);
            if (monitor != IntPtr.Zero &&
                NativeMethods.GetDpiForMonitor(monitor, 0, out var dpiX, out _) == 0 &&
                dpiX > 0)
            {
                dpi = dpiX;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Fall back to the primary display density below.
        }
        if (dpi == 0)
        {
            dpi = 96;
        }
        return Math.Clamp(dpi / 96f, 1f, 4f);
    }
}
