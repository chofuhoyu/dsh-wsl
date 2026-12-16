namespace DshWslTray;

/// <summary>
/// The last position Edge saved for its DSH app window. Coordinates are in
/// Chromium's virtual-desktop DIP space (the same units Edge accepts for
/// --window-position and --window-size), not physical screen pixels.
/// </summary>
internal sealed record EdgeWindowPlacement(
    int Left,
    int Top,
    int Right,
    int Bottom,
    int WorkAreaLeft,
    int WorkAreaTop,
    int WorkAreaRight,
    int WorkAreaBottom)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;

    public Rectangle Bounds => Rectangle.FromLTRB(Left, Top, Right, Bottom);

    public Rectangle WorkArea => Rectangle.FromLTRB(
        WorkAreaLeft, WorkAreaTop, WorkAreaRight, WorkAreaBottom);

    public int WorkAreaWidth => WorkAreaRight - WorkAreaLeft;

    public int WorkAreaHeight => WorkAreaBottom - WorkAreaTop;

    public bool IsUsable =>
        Width >= 320 &&
        Height >= 240 &&
        Width <= 16384 &&
        Height <= 16384;
}
