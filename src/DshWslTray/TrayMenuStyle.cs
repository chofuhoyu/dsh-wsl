using System.Drawing.Drawing2D;

namespace DshWslTray;

internal readonly record struct TrayStatusColors(Color Background, Color Foreground, Color Dot);

internal static class TrayMenuColors
{
    public static Color Hex(string value) => ColorTranslator.FromHtml(value);

    public static Color Blend(Color from, Color to, float amount)
    {
        amount = Math.Clamp(amount, 0f, 1f);
        return Color.FromArgb(
            from.A + (int)Math.Round((to.A - from.A) * amount),
            from.R + (int)Math.Round((to.R - from.R) * amount),
            from.G + (int)Math.Round((to.G - from.G) * amount),
            from.B + (int)Math.Round((to.B - from.B) * amount));
    }
}

internal sealed class TrayMenuPalette
{
    public bool IsDark { get; init; }
    public Color BackgroundTop { get; init; }
    public Color BackgroundBottom { get; init; }
    public Color Border { get; init; }
    public Color TextPrimary { get; init; }
    public Color TextSecondary { get; init; }
    public Color TextMuted { get; init; }
    public Color TextDisabled { get; init; }
    public Color Accent { get; init; }
    public Color PrimaryTop { get; init; }
    public Color PrimaryBottom { get; init; }
    public Color PrimaryHoverTop { get; init; }
    public Color PrimaryHoverBottom { get; init; }
    public Color PrimaryPressedTop { get; init; }
    public Color PrimaryPressedBottom { get; init; }
    public Color PrimaryBorder { get; init; }
    public Color PrimaryText { get; init; }
    public Color QuickBackground { get; init; }
    public Color QuickHover { get; init; }
    public Color QuickPressed { get; init; }
    public Color QuickBorder { get; init; }
    public Color QuickHoverBorder { get; init; }
    public Color RowHover { get; init; }
    public Color GhostHover { get; init; }
    public Color SwitchOn { get; init; }
    public Color SwitchOff { get; init; }
    public Color SwitchKnob { get; init; }
    public Color SwitchDisabledOn { get; init; }
    public Color SwitchDisabledOff { get; init; }
    public Color FocusRing { get; init; }
    public Color Divider { get; init; }
    public Color SecondaryBackground { get; init; }
    public Color SecondaryHover { get; init; }
    public Color SecondaryPressed { get; init; }
    public Color SecondaryBorder { get; init; }
    public Color SecondaryText { get; init; }
    public Color DangerBackground { get; init; }
    public Color DangerHover { get; init; }
    public Color DangerPressed { get; init; }
    public Color DangerBorder { get; init; }
    public Color DangerBorderHover { get; init; }
    public Color DangerText { get; init; }

    private Color StatusSuccessBackground { get; init; }
    private Color StatusSuccessForeground { get; init; }
    private Color StatusSuccessDot { get; init; }
    private Color StatusNeutralBackground { get; init; }
    private Color StatusNeutralForeground { get; init; }
    private Color StatusNeutralDot { get; init; }
    private Color StatusBusyBackground { get; init; }
    private Color StatusBusyForeground { get; init; }
    private Color StatusBusyDot { get; init; }
    private Color StatusErrorBackground { get; init; }
    private Color StatusErrorForeground { get; init; }
    private Color StatusErrorDot { get; init; }

    public TrayStatusColors GetStatusColors(ServiceState state) => state switch
    {
        ServiceState.Running => new(StatusSuccessBackground, StatusSuccessForeground, StatusSuccessDot),
        ServiceState.Preparing or ServiceState.Starting or ServiceState.Stopping =>
            new(StatusBusyBackground, StatusBusyForeground, StatusBusyDot),
        ServiceState.Error => new(StatusErrorBackground, StatusErrorForeground, StatusErrorDot),
        _ => new(StatusNeutralBackground, StatusNeutralForeground, StatusNeutralDot),
    };

    public static TrayMenuPalette Light { get; } = new()
    {
        IsDark = false,
        BackgroundTop = TrayMenuColors.Hex("#FCFDFF"),
        BackgroundBottom = TrayMenuColors.Hex("#F5F8FD"),
        Border = TrayMenuColors.Hex("#D7DEEA"),
        TextPrimary = TrayMenuColors.Hex("#182234"),
        TextSecondary = TrayMenuColors.Hex("#536078"),
        TextMuted = TrayMenuColors.Hex("#68758A"),
        TextDisabled = TrayMenuColors.Hex("#A6B1C2"),
        Accent = TrayMenuColors.Hex("#3F5CE8"),
        PrimaryTop = TrayMenuColors.Hex("#4B66F4"),
        PrimaryBottom = TrayMenuColors.Hex("#3D56E6"),
        PrimaryHoverTop = TrayMenuColors.Hex("#4D67F2"),
        PrimaryHoverBottom = TrayMenuColors.Hex("#425CEB"),
        PrimaryPressedTop = TrayMenuColors.Hex("#3950D5"),
        PrimaryPressedBottom = TrayMenuColors.Hex("#3347C3"),
        PrimaryBorder = TrayMenuColors.Hex("#8FA4FF"),
        PrimaryText = TrayMenuColors.Hex("#FFFFFF"),
        QuickBackground = TrayMenuColors.Hex("#FFFFFF"),
        QuickHover = TrayMenuColors.Hex("#F0F5FF"),
        QuickPressed = TrayMenuColors.Hex("#E5EDFF"),
        QuickBorder = TrayMenuColors.Hex("#E2E8F1"),
        QuickHoverBorder = TrayMenuColors.Hex("#B9C8FF"),
        RowHover = TrayMenuColors.Hex("#EEF3FB"),
        GhostHover = TrayMenuColors.Hex("#EEF3FA"),
        SwitchOn = TrayMenuColors.Hex("#3F5CE8"),
        SwitchOff = TrayMenuColors.Hex("#C5CEDB"),
        SwitchKnob = TrayMenuColors.Hex("#FFFFFF"),
        SwitchDisabledOn = TrayMenuColors.Hex("#B8C5E9"),
        SwitchDisabledOff = TrayMenuColors.Hex("#DCE2EB"),
        FocusRing = TrayMenuColors.Hex("#5069F5"),
        Divider = TrayMenuColors.Hex("#E3E9F1"),
        SecondaryBackground = TrayMenuColors.Hex("#FFFFFF"),
        SecondaryHover = TrayMenuColors.Hex("#F1F5FB"),
        SecondaryPressed = TrayMenuColors.Hex("#E7EDF6"),
        SecondaryBorder = TrayMenuColors.Hex("#DDE4EF"),
        SecondaryText = TrayMenuColors.Hex("#29344A"),
        DangerBackground = TrayMenuColors.Hex("#FFF5F4"),
        DangerHover = TrayMenuColors.Hex("#FFE9E7"),
        DangerPressed = TrayMenuColors.Hex("#FFDCD8"),
        DangerBorder = TrayMenuColors.Hex("#F4D5D2"),
        DangerBorderHover = TrayMenuColors.Hex("#E7AAA4"),
        DangerText = TrayMenuColors.Hex("#B42318"),
        StatusSuccessBackground = TrayMenuColors.Hex("#E4F5EC"),
        StatusSuccessForeground = TrayMenuColors.Hex("#116A40"),
        StatusSuccessDot = TrayMenuColors.Hex("#1FAD65"),
        StatusNeutralBackground = TrayMenuColors.Hex("#EBEFF5"),
        StatusNeutralForeground = TrayMenuColors.Hex("#4F5D73"),
        StatusNeutralDot = TrayMenuColors.Hex("#8592A7"),
        StatusBusyBackground = TrayMenuColors.Hex("#FFF2D6"),
        StatusBusyForeground = TrayMenuColors.Hex("#855000"),
        StatusBusyDot = TrayMenuColors.Hex("#E79609"),
        StatusErrorBackground = TrayMenuColors.Hex("#FDE7E7"),
        StatusErrorForeground = TrayMenuColors.Hex("#AA221A"),
        StatusErrorDot = TrayMenuColors.Hex("#DF4242"),
    };

    public static TrayMenuPalette Dark { get; } = new()
    {
        IsDark = true,
        BackgroundTop = TrayMenuColors.Hex("#232630"),
        BackgroundBottom = TrayMenuColors.Hex("#1C1F28"),
        Border = TrayMenuColors.Hex("#3B4253"),
        TextPrimary = TrayMenuColors.Hex("#F2F5FA"),
        TextSecondary = TrayMenuColors.Hex("#B0BACD"),
        TextMuted = TrayMenuColors.Hex("#8C98AE"),
        TextDisabled = TrayMenuColors.Hex("#5E697E"),
        Accent = TrayMenuColors.Hex("#97ACFF"),
        PrimaryTop = TrayMenuColors.Hex("#4D66EB"),
        PrimaryBottom = TrayMenuColors.Hex("#3F56DA"),
        PrimaryHoverTop = TrayMenuColors.Hex("#4F68EE"),
        PrimaryHoverBottom = TrayMenuColors.Hex("#455EE3"),
        PrimaryPressedTop = TrayMenuColors.Hex("#394FCF"),
        PrimaryPressedBottom = TrayMenuColors.Hex("#3448BB"),
        PrimaryBorder = TrayMenuColors.Hex("#7B91FF"),
        PrimaryText = TrayMenuColors.Hex("#FFFFFF"),
        QuickBackground = TrayMenuColors.Hex("#292D38"),
        QuickHover = TrayMenuColors.Hex("#303646"),
        QuickPressed = TrayMenuColors.Hex("#262B37"),
        QuickBorder = TrayMenuColors.Hex("#383F50"),
        QuickHoverBorder = TrayMenuColors.Hex("#56678F"),
        RowHover = TrayMenuColors.Hex("#2A303D"),
        GhostHover = TrayMenuColors.Hex("#2B303D"),
        SwitchOn = TrayMenuColors.Hex("#5873F5"),
        SwitchOff = TrayMenuColors.Hex("#454D5F"),
        SwitchKnob = TrayMenuColors.Hex("#F4F7FB"),
        SwitchDisabledOn = TrayMenuColors.Hex("#3E4C7D"),
        SwitchDisabledOff = TrayMenuColors.Hex("#363D4C"),
        FocusRing = TrayMenuColors.Hex("#92A7FF"),
        Divider = TrayMenuColors.Hex("#353C4C"),
        SecondaryBackground = TrayMenuColors.Hex("#292D38"),
        SecondaryHover = TrayMenuColors.Hex("#313747"),
        SecondaryPressed = TrayMenuColors.Hex("#242934"),
        SecondaryBorder = TrayMenuColors.Hex("#3A4152"),
        SecondaryText = TrayMenuColors.Hex("#E7ECF5"),
        DangerBackground = TrayMenuColors.Hex("#33262B"),
        DangerHover = TrayMenuColors.Hex("#422C33"),
        DangerPressed = TrayMenuColors.Hex("#3A242B"),
        DangerBorder = TrayMenuColors.Hex("#5D3741"),
        DangerBorderHover = TrayMenuColors.Hex("#9E5662"),
        DangerText = TrayMenuColors.Hex("#FFA1A1"),
        StatusSuccessBackground = TrayMenuColors.Hex("#18382B"),
        StatusSuccessForeground = TrayMenuColors.Hex("#73DDAF"),
        StatusSuccessDot = TrayMenuColors.Hex("#40D58B"),
        StatusNeutralBackground = TrayMenuColors.Hex("#2A303C"),
        StatusNeutralForeground = TrayMenuColors.Hex("#BDC8DA"),
        StatusNeutralDot = TrayMenuColors.Hex("#8997AF"),
        StatusBusyBackground = TrayMenuColors.Hex("#3A2F1D"),
        StatusBusyForeground = TrayMenuColors.Hex("#FFD181"),
        StatusBusyDot = TrayMenuColors.Hex("#F4B447"),
        StatusErrorBackground = TrayMenuColors.Hex("#3B2328"),
        StatusErrorForeground = TrayMenuColors.Hex("#FFA3A3"),
        StatusErrorDot = TrayMenuColors.Hex("#FF6B6B"),
    };
}

internal enum TrayMenuIcon
{
    Open,
    Restart,
    Stop,
    Update,
    Sliders,
    ChevronDown,
    ChevronUp,
    Document,
    Terminal,
    Folder,
    Shortcut,
    Power,
}

internal static class TrayMenuIcons
{
    public static void Draw(Graphics g, TrayMenuIcon icon, RectangleF bounds, Color color, float strokeWidth)
    {
        var state = g.Save();
        try
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            var unit = Math.Min(bounds.Width, bounds.Height) / 24f;
            var originX = bounds.X + (bounds.Width - 24f * unit) / 2f;
            var originY = bounds.Y + (bounds.Height - 24f * unit) / 2f;

            PointF P(float x, float y) => new(originX + x * unit, originY + y * unit);
            RectangleF R(float x, float y, float width, float height) =>
                new(originX + x * unit, originY + y * unit, width * unit, height * unit);

            using var pen = new Pen(color, strokeWidth)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
            using var solid = new SolidBrush(color);

            switch (icon)
            {
                case TrayMenuIcon.Open:
                case TrayMenuIcon.Shortcut:
                    g.DrawLine(pen, P(7.2f, 16.8f), P(16.8f, 7.2f));
                    g.DrawLines(pen, new[] { P(8.2f, 7.2f), P(16.8f, 7.2f), P(16.8f, 15.8f) });
                    break;

                case TrayMenuIcon.Restart:
                {
                    const float startAngle = -55f;
                    const float sweep = 295f;
                    var arcRect = R(4.1f, 4.1f, 15.8f, 15.8f);
                    g.DrawArc(pen, arcRect, startAngle, sweep);
                    var endAngle = startAngle + sweep;
                    var radians = (float)(endAngle * Math.PI / 180.0);
                    var tip = P(12f + 7.9f * MathF.Cos(radians), 12f + 7.9f * MathF.Sin(radians));
                    var tangent = endAngle + 90f;
                    DrawArrowHead(g, pen, tip, tangent, 4.2f * unit);
                    break;
                }

                case TrayMenuIcon.Stop:
                    using (var square = RoundedRectangle(R(6f, 6f, 12f, 12f), 2.2f * unit))
                    {
                        g.DrawPath(pen, square);
                    }
                    break;

                case TrayMenuIcon.Update:
                    g.DrawLine(pen, P(12f, 3.8f), P(12f, 15.2f));
                    g.DrawLines(pen, new[] { P(7.5f, 10.9f), P(12f, 15.4f), P(16.5f, 10.9f) });
                    g.DrawLines(pen, new[] { P(4.2f, 16.6f), P(4.2f, 19.6f), P(19.8f, 19.6f), P(19.8f, 16.6f) });
                    break;

                case TrayMenuIcon.Sliders:
                    DrawSlider(g, pen, solid, P, 9.2f, 7.1f, 6.5f, 12f, 5f, 20f);
                    DrawSlider(g, pen, solid, P, 15.2f, 12.1f, 12.6f, 17.8f, 5f, 20f);
                    DrawSlider(g, pen, solid, P, 8.6f, 17.1f, 6.2f, 11f, 5f, 20f);
                    break;

                case TrayMenuIcon.ChevronDown:
                    g.DrawLines(pen, new[] { P(6.5f, 9.2f), P(12f, 14.7f), P(17.5f, 9.2f) });
                    break;

                case TrayMenuIcon.ChevronUp:
                    g.DrawLines(pen, new[] { P(6.5f, 14.8f), P(12f, 9.3f), P(17.5f, 14.8f) });
                    break;

                case TrayMenuIcon.Document:
                    g.DrawLines(pen, new[]
                    {
                        P(13.8f, 3.6f), P(6.3f, 3.6f), P(6.3f, 20.4f), P(17.7f, 20.4f),
                        P(17.7f, 7.7f), P(13.8f, 3.6f),
                    });
                    g.DrawLines(pen, new[] { P(13.6f, 3.8f), P(13.6f, 8f), P(17.5f, 8f) });
                    g.DrawLine(pen, P(9.1f, 12.5f), P(15f, 12.5f));
                    g.DrawLine(pen, P(9.1f, 16.1f), P(13.8f, 16.1f));
                    break;

                case TrayMenuIcon.Terminal:
                    using (var window = RoundedRectangle(R(3.4f, 4.8f, 17.2f, 14.4f), 2.5f * unit))
                    {
                        g.DrawPath(pen, window);
                    }
                    g.DrawLines(pen, new[] { P(7.4f, 9.5f), P(10.1f, 12f), P(7.4f, 14.5f) });
                    g.DrawLine(pen, P(12.3f, 14.7f), P(16.6f, 14.7f));
                    break;

                case TrayMenuIcon.Folder:
                    using (var folder = new GraphicsPath())
                    {
                        folder.AddLines(new[]
                        {
                            P(3.6f, 19f), P(3.6f, 7.1f), P(9.2f, 7.1f), P(11.5f, 9.6f),
                            P(20.4f, 9.6f), P(20.4f, 19f),
                        });
                        folder.CloseFigure();
                        g.DrawPath(pen, folder);
                    }
                    break;

                case TrayMenuIcon.Power:
                    g.DrawArc(pen, R(4.5f, 5.1f, 15f, 15f), -54f, 288f);
                    g.DrawLine(pen, P(12f, 3.6f), P(12f, 11.6f));
                    break;
            }
        }
        finally
        {
            g.Restore(state);
        }
    }

    private static void DrawSlider(
        Graphics g,
        Pen pen,
        Brush brush,
        Func<float, float, PointF> point,
        float knobX,
        float y,
        float leftEnd,
        float rightStart,
        float rowStart,
        float rowEnd)
    {
        g.DrawLine(pen, point(rowStart, y), point(leftEnd, y));
        g.DrawLine(pen, point(rightStart, y), point(rowEnd, y));
        var center = point(knobX, y);
        var unit = Math.Abs(point(1f, 0f).X - point(0f, 0f).X);
        var radius = 2.15f * unit;
        g.FillEllipse(brush, center.X - radius, center.Y - radius, radius * 2f, radius * 2f);
    }

    private static void DrawArrowHead(Graphics g, Pen pen, PointF tip, float directionDegrees, float length)
    {
        for (var side = -1; side <= 1; side += 2)
        {
            var angle = (directionDegrees + 180f + side * 31f) * MathF.PI / 180f;
            var end = new PointF(tip.X + MathF.Cos(angle) * length, tip.Y + MathF.Sin(angle) * length);
            g.DrawLine(pen, tip, end);
        }
    }

    internal static GraphicsPath RoundedRectangle(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        if (diameter <= 0.01f)
        {
            path.AddRectangle(rect);
            return path;
        }
        var arc = new RectangleF(rect.X, rect.Y, diameter, diameter);
        path.AddArc(arc, 180f, 90f);
        arc.X = rect.Right - diameter;
        path.AddArc(arc, 270f, 90f);
        arc.Y = rect.Bottom - diameter;
        path.AddArc(arc, 0f, 90f);
        arc.X = rect.X;
        path.AddArc(arc, 90f, 90f);
        path.CloseFigure();
        return path;
    }
}
