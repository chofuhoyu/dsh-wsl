using System.Windows.Forms;

namespace DshWslTray;

/// <summary>
/// Monitor helpers shared by the startup card and Edge placement handling.
/// The launcher never forces a DSH window onto a particular display: Edge's
/// own saved window placement is the source of truth for the next launch, and
/// the startup card follows the display on which that placement lives.
/// </summary>
internal static class DisplayLayout
{
    private const int MonitorDefaultToNearest = 2;

    /// <summary>Windows' default display when no previous placement exists.</summary>
    public static Screen PrimaryScreen() =>
        Screen.PrimaryScreen ?? Screen.AllScreens.First();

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

    public static float GetScaleForScreen(Screen screen) =>
        GetScaleForPoint(CenterOf(screen));

    /// <summary>
    /// Converts a monitor's physical work area into Chromium's logical
    /// virtual-desktop coordinates. Edge stores app_window_placement bounds
    /// in that coordinate space; reproducing it lets us find which connected
    /// monitor a saved placement belongs to without moving any window.
    /// </summary>
    public static Rectangle GetLogicalWorkArea(Screen screen)
    {
        var primaryScale = GetScaleForScreen(PrimaryScreen());
        var screenScale = GetScaleForScreen(screen);
        var work = screen.WorkingArea;
        var left = (int)Math.Round(work.Left / primaryScale, MidpointRounding.AwayFromZero);
        var top = (int)Math.Round(work.Top / primaryScale, MidpointRounding.AwayFromZero);
        var width = (int)Math.Round(work.Width / screenScale, MidpointRounding.AwayFromZero);
        var height = (int)Math.Round(work.Height / screenScale, MidpointRounding.AwayFromZero);
        return new Rectangle(left, top, width, height);
    }

    /// <summary>
    /// Returns the connected monitor whose work area overlaps a saved window
    /// placement, or null when that display is no longer part of the desktop
    /// (for example after unplugging a monitor or changing the layout).
    /// </summary>
    public static Screen? FindScreenForPlacement(EdgeWindowPlacement placement)
    {
        Screen? best = null;
        long bestOverlap = 0;
        foreach (var screen in Screen.AllScreens)
        {
            var intersection = Rectangle.Intersect(GetLogicalWorkArea(screen), placement.Bounds);
            if (intersection.Width <= 0 || intersection.Height <= 0)
            {
                continue;
            }
            var overlap = (long)intersection.Width * intersection.Height;
            if (overlap > bestOverlap)
            {
                bestOverlap = overlap;
                best = screen;
            }
        }
        if (best != null)
        {
            return best;
        }

        // Chromium lays monitors out as a tree relative to the primary display,
        // so the DIP origin of a display to the left/above the primary can
        // differ from the simple physical-origin scaling above. The saved
        // work-area size is still a per-monitor DIP size and lets us identify
        // the display when the window is on such a monitor (unless two
        // connected displays have identical work-area sizes).
        Screen? sizeMatch = null;
        foreach (var screen in Screen.AllScreens)
        {
            var work = GetLogicalWorkArea(screen);
            if (Math.Abs(work.Width - placement.WorkAreaWidth) <= 2 &&
                Math.Abs(work.Height - placement.WorkAreaHeight) <= 2)
            {
                if (sizeMatch != null)
                {
                    return null;
                }
                sizeMatch = screen;
            }
        }
        return sizeMatch;
    }
}
