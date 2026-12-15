using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DshWslTray;

/// <summary>
/// A small, fully owner-drawn tray flyout. It replaces the legacy
/// ContextMenuStrip so the menu can follow the app's modern visual language:
/// rounded surfaces, clear hierarchy, vector icons and real switches.
/// Frames are composited offscreen and submitted atomically as a layered window.
/// </summary>
internal sealed class TrayMenuForm : Form
{
    private const float MenuWidth = 376f;
    private const float CardPadding = 16f;
    private const float CardRadius = 12f;
    private const float ControlRadius = 11f;
    private const float HeaderHeight = 44f;
    private const float PrimaryHeight = 54f;
    private const float QuickHeight = 64f;
    private const float ToggleRowHeight = 48f;
    private const float ToolItemHeight = 38f;
    private const float FooterHeight = 38f;
    // Window pixels outside the card hold our own antialiased shadow. Keeping
    // the margin equal to the shadow padding makes the whole layered window
    // stay inside the monitor's working area.
    private const float ShadowPaddingDip = 18f;
    private const float ShadowMarginDip = 18f;
    private const float AnchorGapDip = 10f;
    private const float AnchorShiftDip = 26f;

    private const int MonitorDefaultToNearest = 2;
    private const int UlwAlpha = 0x02;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const byte AcSrcOver = 0x00;
    private const byte AcSrcAlpha = 0x01;
    private const int WsExLayered = 0x00080000;
    private const int WsExNoActivate = 0x08000000;

    private static readonly Lazy<string> BodyFamilyName = new(() => FindFamily(
        "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI"));
    private static readonly Lazy<string> BrandFamilyName = new(() => FindFamily(
        "Segoe UI Semibold", "Segoe UI Variable Display", "Segoe UI"));

    private readonly Icon _appIcon;
    private readonly bool? _themeOverride;
    private readonly Dictionary<TrayMenuTarget, RectangleF> _hitAreas = new();
    private readonly List<TrayMenuTarget> _focusOrder = new();

    private TrayMenuSnapshot _snapshot = new();
    private TrayMenuPalette _palette = TrayMenuPalette.Dark;
    private Bitmap? _brandArtwork;
    private float _scale = 1f;
    private float _fontScale;
    private bool _toolsExpanded;
    private bool _growsUp;
    private Rectangle _workArea;
    private int _cardX;
    private int _cardY;
    private int _cardWidthPx;
    private int _cardHeightPx;
    private int _outerWidthPx;
    private int _outerHeightPx;
    private int _shadowPadPx;
    private int _frozenRight;
    private int _frozenBottom;
    private int _frozenTop;
    private RectangleF _headerRect;
    private RectangleF _sectionTitleRect;
    private RectangleF _dividerRect;
    private TrayMenuTarget? _hovered;
    private TrayMenuTarget? _pressed;
    private TrayMenuTarget? _keyboardFocus;

    // Reusable layered-window surfaces. The menu is rendered into a complete
    // frame first, then handed to UpdateLayeredWindow in one atomic call.
    private Bitmap? _cardSurface;
    private Graphics? _cardGraphics;
    private Bitmap? _frameBitmap;
    private byte[]? _roundedMask;
    private byte[]? _shadowPixels;
    private byte[]? _frameBuffer;
    private bool _layerResourcesValid;
    private bool _layerResourcesDark;
    private int _layerCardWidth;
    private int _layerCardHeight;
    private float _layerScale;

    private Font? _brandFont;
    private Font? _subtitleFont;
    private Font? _statusFont;
    private Font? _primaryFont;
    private Font? _tileFont;
    private Font? _sectionFont;
    private Font? _rowTitleFont;
    private Font? _rowDescriptionFont;
    private Font? _toolsFont;
    private Font? _toolItemFont;
    private Font? _footerFont;

    public event Action<TrayMenuAction>? ActionInvoked;

#if MENU_PREVIEW
    // The preview harness renders on a secondary display without activating
    // or taking focus away from whatever the user is doing.
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool PassiveMode { get; set; }
#endif

    public TrayMenuForm(Icon appIcon, bool? darkThemeOverride = null)
    {
        _appIcon = appIcon;
        _themeOverride = darkThemeOverride;

        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Selectable,
            true);
        UpdateStyles();

        AutoScaleMode = AutoScaleMode.None;
        BackColor = _palette.BackgroundBottom;
        ClientSize = new Size(376, 467);
        DoubleBuffered = true;
        FormBorderStyle = FormBorderStyle.None;
        KeyPreview = true;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        Text = "DeepSeek Harness (WSL) 托盘菜单";
        AccessibleName = "DeepSeek Harness (WSL) 托盘菜单";
        AccessibleDescription = "打开 DeepSeek Harness、管理 WSL 中的 DSH 服务、启动设置与日志。";
        AccessibleRole = AccessibleRole.MenuPopup;

        BuildLayout(toolsExpanded: false);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExLayered;
#if MENU_PREVIEW
            if (PassiveMode)
            {
                cp.ExStyle |= WsExNoActivate; // test renders only
            }
#endif
            return cp;
        }
    }

#if MENU_PREVIEW
    protected override bool ShowWithoutActivation => PassiveMode;
#endif

    public bool IsOpen => Visible;

    public void UpdateState(TrayMenuSnapshot snapshot)
    {
        _snapshot = snapshot;
        if (_keyboardFocus is TrayMenuTarget focused && !IsTargetEnabled(focused))
        {
            _keyboardFocus = null;
        }
        if (_hovered is TrayMenuTarget hovered && !IsTargetEnabled(hovered))
        {
            _hovered = null;
            Cursor = Cursors.Default;
        }
        if (_pressed is TrayMenuTarget pressed && !IsTargetEnabled(pressed))
        {
            _pressed = null;
            Capture = false;
        }
        if (Visible)
        {
            RenderLayered();
        }
    }

    /// <summary>
    /// Opens the flyout beside a screen-space anchor (normally the tray icon
    /// under the mouse cursor), clamped to that monitor's working area.
    /// </summary>
    public void ShowAt(Point screenAnchor)
    {
        if (IsDisposed)
        {
            return;
        }

        try
        {
            _palette = (_themeOverride ?? SystemPrefersDark()) ? TrayMenuPalette.Dark : TrayMenuPalette.Light;
            BackColor = _palette.BackgroundBottom;

            _scale = GetScaleForPoint(screenAnchor);
            EnsureResources(_scale);
            _toolsExpanded = false;
            _hovered = null;
            _pressed = null;
            _keyboardFocus = null;
            Capture = false;
            Cursor = Cursors.Default;

            var heightDip = BuildLayout(toolsExpanded: false);
            _cardWidthPx = Math.Max(1, (int)MathF.Round(MenuWidth * _scale));
            _cardHeightPx = Math.Max(1, (int)MathF.Round(heightDip * _scale));
            _shadowPadPx = Math.Max(1, (int)MathF.Round(ShadowPaddingDip * _scale));
            _outerWidthPx = _cardWidthPx + _shadowPadPx * 2;
            _outerHeightPx = _cardHeightPx + _shadowPadPx * 2;
            _workArea = Screen.FromPoint(screenAnchor).WorkingArea;
            var bounds = CalculateInitialBounds(
                screenAnchor,
                _workArea,
                new Size(_cardWidthPx, _cardHeightPx),
                out var placedAbove);
            _growsUp = placedAbove;
            _frozenRight = bounds.Right;
            _frozenBottom = bounds.Bottom;
            _frozenTop = bounds.Top;
            _cardX = bounds.X;
            _cardY = bounds.Y;

            if (!Visible)
            {
                Bounds = new Rectangle(
                    _cardX - _shadowPadPx,
                    _cardY - _shadowPadPx,
                    _outerWidthPx,
                    _outerHeightPx);
                EnsureLayerResources();
                RenderLayerFrame();
                ApplyLayeredWindow();
                Show();
                // WinForms performs its own show/position work; apply the
                // complete frame again so the very first presented frame is
                // the finished menu.
                ApplyLayeredWindow();
            }
            else
            {
                RenderLayered();
            }
#if MENU_PREVIEW
            if (!PassiveMode)
            {
#endif
                NativeMethods.SetForegroundWindow(Handle);
                Activate();
                Focus();
#if MENU_PREVIEW
            }
#endif
        }
        catch (Exception ex)
        {
            Log.Error("Unable to show modern tray menu: " + ex);
            Dismiss();
        }
    }

    public void Dismiss()
    {
        if (IsDisposed)
        {
            return;
        }
        if (Capture)
        {
            Capture = false;
        }
        _hovered = null;
        _pressed = null;
        _keyboardFocus = null;
        Cursor = Cursors.Default;
        if (Visible)
        {
            Hide();
        }
    }

    private static string FindFamily(params string[] candidates)
    {
        foreach (var candidate in candidates)
        {
            try
            {
                using var family = new FontFamily(candidate);
                if (string.Equals(family.Name, candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
                // Not installed on this Windows version; try the next fallback.
            }
        }
        return SystemFonts.MessageBoxFont?.FontFamily.Name ?? "Segoe UI";
    }

    private static bool SystemPrefersDark()
    {
        try
        {
            var value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme",
                1);
            return value is int intValue && intValue == 0;
        }
        catch
        {
            return false;
        }
    }

    private float GetScaleForPoint(Point point)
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
            // Fall back to the WinForms DPI below.
        }

        if (dpi == 0)
        {
            dpi = (uint)Math.Max(96, DeviceDpi);
        }
        return Math.Clamp(dpi / 96f, 1f, 4f);
    }

    private void EnsureResources(float scale)
    {
        if (_brandArtwork == null)
        {
            _brandArtwork = LoadBrandArtwork(_appIcon);
        }
        if (_fontScale > 0f && Math.Abs(_fontScale - scale) < 0.001f)
        {
            return;
        }

        DisposeFonts();
        _fontScale = scale;
        var body = BodyFamilyName.Value;
        var brand = BrandFamilyName.Value;
        var brandStyle = brand.Equals("Segoe UI", StringComparison.OrdinalIgnoreCase)
            ? FontStyle.Bold
            : FontStyle.Regular;

        _brandFont = new Font(brand, 15.5f * scale, brandStyle, GraphicsUnit.Pixel);
        _subtitleFont = new Font(body, 11.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        _statusFont = new Font(body, 11f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        _primaryFont = new Font(body, 14f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        _tileFont = new Font(body, 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        _sectionFont = new Font(body, 11f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        _rowTitleFont = new Font(body, 13f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        _rowDescriptionFont = new Font(body, 11f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        _toolsFont = new Font(body, 12.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        _toolItemFont = new Font(body, 11.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        _footerFont = new Font(body, 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
    }

    private void DisposeFonts()
    {
        _brandFont?.Dispose();
        _subtitleFont?.Dispose();
        _statusFont?.Dispose();
        _primaryFont?.Dispose();
        _tileFont?.Dispose();
        _sectionFont?.Dispose();
        _rowTitleFont?.Dispose();
        _rowDescriptionFont?.Dispose();
        _toolsFont?.Dispose();
        _toolItemFont?.Dispose();
        _footerFont?.Dispose();
        _brandFont = null;
        _subtitleFont = null;
        _statusFont = null;
        _primaryFont = null;
        _tileFont = null;
        _sectionFont = null;
        _rowTitleFont = null;
        _rowDescriptionFont = null;
        _toolsFont = null;
        _toolItemFont = null;
        _footerFont = null;
    }

    private static Bitmap LoadBrandArtwork(Icon fallback)
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("DshWslTray.dsh.ico");
            if (stream != null)
            {
                using var icon = new Icon(stream, new Size(256, 256));
                using var bitmap = icon.ToBitmap();
                return new Bitmap(bitmap);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Unable to load large tray menu artwork: " + ex.Message);
        }

        try
        {
            using var bitmap = fallback.ToBitmap();
            return new Bitmap(bitmap);
        }
        catch
        {
            return new Bitmap(1, 1);
        }
    }

    private void RenderLayered()
    {
        if (!IsHandleCreated || !Visible || _cardWidthPx <= 0 || _cardHeightPx <= 0)
        {
            return;
        }
        try
        {
            EnsureLayerResources();
            RenderLayerFrame();
            ApplyLayeredWindow();
        }
        catch (Exception ex)
        {
            Log.Error("Unable to render tray menu frame: " + ex);
        }
    }

    private void EnsureLayerResources()
    {
        if (_layerResourcesValid &&
            _layerCardWidth == _cardWidthPx &&
            _layerCardHeight == _cardHeightPx &&
            _layerResourcesDark == _palette.IsDark &&
            Math.Abs(_layerScale - _scale) < 0.001f)
        {
            return;
        }

        DisposeLayerResources();
        _cardSurface = new Bitmap(_cardWidthPx, _cardHeightPx, PixelFormat.Format32bppRgb);
        _cardGraphics = Graphics.FromImage(_cardSurface);
        _frameBitmap = new Bitmap(_outerWidthPx, _outerHeightPx, PixelFormat.Format32bppPArgb);
        _frameBuffer = new byte[_outerWidthPx * _outerHeightPx * 4];
        _roundedMask = BuildRoundedMask(_cardWidthPx, _cardHeightPx, CardRadius * _scale);
        _shadowPixels = BuildShadowPixels(_cardWidthPx, _cardHeightPx, _shadowPadPx, _scale, _palette.IsDark);
        _layerCardWidth = _cardWidthPx;
        _layerCardHeight = _cardHeightPx;
        _layerResourcesDark = _palette.IsDark;
        _layerScale = _scale;
        _layerResourcesValid = true;
    }

    private void DisposeLayerResources()
    {
        _cardGraphics?.Dispose();
        _cardGraphics = null;
        _cardSurface?.Dispose();
        _cardSurface = null;
        _frameBitmap?.Dispose();
        _frameBitmap = null;
        _roundedMask = null;
        _shadowPixels = null;
        _frameBuffer = null;
        _layerResourcesValid = false;
    }

    private void RenderLayerFrame()
    {
        if (_cardGraphics == null || _cardSurface == null || _roundedMask == null ||
            _shadowPixels == null || _frameBitmap == null || _frameBuffer == null)
        {
            return;
        }

        var g = _cardGraphics;
        g.ResetClip();
        g.ResetTransform();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.Clear(_palette.BackgroundBottom);
        if (_brandArtwork != null && _brandFont != null)
        {
            RenderMenuContent(g, _cardWidthPx, _cardHeightPx);
        }
        ComposeFrame();
    }

    private void ComposeFrame()
    {
        if (_cardSurface == null || _roundedMask == null || _shadowPixels == null ||
            _frameBitmap == null || _frameBuffer == null)
        {
            return;
        }

        var width = _cardWidthPx;
        var height = _cardHeightPx;
        var pad = _shadowPadPx;
        var outerWidth = _outerWidthPx;
        Buffer.BlockCopy(_shadowPixels, 0, _frameBuffer, 0, _shadowPixels.Length);

        var sourceBits = _cardSurface.LockBits(
            new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            var sourceStride = sourceBits.Stride;
            var sourceBytes = new byte[sourceStride * height];
            Marshal.Copy(sourceBits.Scan0, sourceBytes, 0, sourceBytes.Length);
            var frame = _frameBuffer;
            var mask = _roundedMask;
            for (var y = 0; y < height; y++)
            {
                var sourceRow = y * sourceStride;
                var destinationRow = (pad + y) * outerWidth * 4 + pad * 4;
                var maskRow = y * width;
                for (var x = 0; x < width; x++)
                {
                    var coverage = mask[maskRow + x];
                    if (coverage == 0)
                    {
                        continue;
                    }
                    var sourceIndex = sourceRow + x * 4;
                    var destinationIndex = destinationRow + x * 4;
                    if (coverage == 255)
                    {
                        frame[destinationIndex] = sourceBytes[sourceIndex];
                        frame[destinationIndex + 1] = sourceBytes[sourceIndex + 1];
                        frame[destinationIndex + 2] = sourceBytes[sourceIndex + 2];
                        frame[destinationIndex + 3] = 255;
                    }
                    else
                    {
                        var inverse = 255 - coverage;
                        var shadowAlpha = frame[destinationIndex + 3];
                        frame[destinationIndex] = (byte)((sourceBytes[sourceIndex] * coverage + 127) / 255);
                        frame[destinationIndex + 1] = (byte)((sourceBytes[sourceIndex + 1] * coverage + 127) / 255);
                        frame[destinationIndex + 2] = (byte)((sourceBytes[sourceIndex + 2] * coverage + 127) / 255);
                        frame[destinationIndex + 3] = (byte)(coverage + (shadowAlpha * inverse + 127) / 255);
                    }
                }
            }
        }
        finally
        {
            _cardSurface.UnlockBits(sourceBits);
        }

        var frameBits = _frameBitmap.LockBits(
            new Rectangle(0, 0, _outerWidthPx, _outerHeightPx),
            ImageLockMode.WriteOnly,
            PixelFormat.Format32bppPArgb);
        try
        {
            var rowBytes = _outerWidthPx * 4;
            for (var y = 0; y < _outerHeightPx; y++)
            {
                Marshal.Copy(
                    _frameBuffer,
                    y * rowBytes,
                    IntPtr.Add(frameBits.Scan0, y * frameBits.Stride),
                    rowBytes);
            }
        }
        finally
        {
            _frameBitmap.UnlockBits(frameBits);
        }
    }

    private void ApplyLayeredWindow()
    {
        if (_frameBitmap == null || !IsHandleCreated)
        {
            return;
        }

        var screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }

        var memoryDc = IntPtr.Zero;
        var bitmapHandle = IntPtr.Zero;
        var oldBitmap = IntPtr.Zero;
        try
        {
            memoryDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (memoryDc == IntPtr.Zero)
            {
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }
            bitmapHandle = _frameBitmap.GetHbitmap(Color.FromArgb(0));
            oldBitmap = NativeMethods.SelectObject(memoryDc, bitmapHandle);

            var destination = new NativeMethods.NativePoint
            {
                X = _cardX - _shadowPadPx,
                Y = _cardY - _shadowPadPx,
            };
            var size = new NativeMethods.NativeSize { Cx = _outerWidthPx, Cy = _outerHeightPx };
            var source = new NativeMethods.NativePoint();
            var blend = new NativeMethods.BlendFunction
            {
                BlendOp = AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AcSrcAlpha,
            };
            if (!NativeMethods.UpdateLayeredWindow(
                    Handle, screenDc, ref destination, ref size, memoryDc, ref source, 0, ref blend, UlwAlpha))
            {
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }
            // UpdateLayeredWindow updates geometry and pixels, but Windows can
            // drop the topmost z-order bit while doing so. Restore it explicitly
            // so later repaints never leave the popup behind a foreground app.
            NativeMethods.SetWindowPos(
                Handle,
                new IntPtr(-1), // HWND_TOPMOST
                0,
                0,
                0,
                0,
                SwpNoMove | SwpNoSize | SwpNoActivate);
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero)
            {
                NativeMethods.SelectObject(memoryDc, oldBitmap);
            }
            if (bitmapHandle != IntPtr.Zero)
            {
                NativeMethods.DeleteObject(bitmapHandle);
            }
            if (memoryDc != IntPtr.Zero)
            {
                NativeMethods.DeleteDC(memoryDc);
            }
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static byte[] BuildRoundedMask(int width, int height, float radius)
    {
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var path = TrayMenuIcons.RoundedRectangle(new RectangleF(0, 0, width, height), radius);
            using var brush = new SolidBrush(Color.White);
            g.FillPath(brush, path);
        }
        return ExtractAlphaChannel(bitmap, width, height);
    }

    private static byte[] BuildShadowPixels(int cardWidth, int cardHeight, int pad, float scale, bool dark)
    {
        var width = cardWidth + pad * 2;
        var height = cardHeight + pad * 2;
        using var maskBitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(maskBitmap))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            var offsetY = (int)MathF.Round(4f * scale);
            using var path = TrayMenuIcons.RoundedRectangle(
                new RectangleF(pad, pad + offsetY, cardWidth, cardHeight), CardRadius * scale);
            using var brush = new SolidBrush(Color.White);
            g.FillPath(brush, path);
        }

        var alpha = ExtractAlphaChannel(maskBitmap, width, height);
        var blurRadius = Math.Max(1, (int)MathF.Round(6f * scale));
        for (var pass = 0; pass < 3; pass++)
        {
            alpha = BoxBlurHorizontal(alpha, width, height, blurRadius);
        }
        for (var pass = 0; pass < 3; pass++)
        {
            alpha = BoxBlurVertical(alpha, width, height, blurRadius);
        }

        var strength = dark ? 0.42f : 0.28f;
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < alpha.Length; i++)
        {
            var value = (int)(alpha[i] * strength);
            pixels[i * 4] = 0;
            pixels[i * 4 + 1] = 0;
            pixels[i * 4 + 2] = 0;
            pixels[i * 4 + 3] = (byte)Math.Min(255, value);
        }
        return pixels;
    }

    private static byte[] ExtractAlphaChannel(Bitmap bitmap, int width, int height)
    {
        var result = new byte[width * height];
        var bits = bitmap.LockBits(
            new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var row = new byte[width * 4];
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(IntPtr.Add(bits.Scan0, y * bits.Stride), row, 0, row.Length);
                for (var x = 0; x < width; x++)
                {
                    result[y * width + x] = row[x * 4 + 3];
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(bits);
        }
        return result;
    }

    private static byte[] BoxBlurHorizontal(byte[] source, int width, int height, int radius)
    {
        var result = new byte[source.Length];
        var window = radius * 2 + 1;
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var sum = 0;
            for (var i = 0; i <= radius && i < width; i++)
            {
                sum += source[row + i];
            }
            for (var x = 0; x < width; x++)
            {
                result[row + x] = (byte)((sum + window / 2) / window);
                var remove = x - radius;
                if (remove >= 0)
                {
                    sum -= source[row + remove];
                }
                var add = x + radius + 1;
                if (add < width)
                {
                    sum += source[row + add];
                }
            }
        }
        return result;
    }

    private static byte[] BoxBlurVertical(byte[] source, int width, int height, int radius)
    {
        var result = new byte[source.Length];
        var window = radius * 2 + 1;
        for (var x = 0; x < width; x++)
        {
            var sum = 0;
            for (var i = 0; i <= radius && i < height; i++)
            {
                sum += source[i * width + x];
            }
            for (var y = 0; y < height; y++)
            {
                result[y * width + x] = (byte)((sum + window / 2) / window);
                var remove = y - radius;
                if (remove >= 0)
                {
                    sum -= source[remove * width + x];
                }
                var add = y + radius + 1;
                if (add < height)
                {
                    sum += source[add * width + x];
                }
            }
        }
        return result;
    }

    private Rectangle CalculateInitialBounds(Point anchor, Rectangle work, Size size, out bool above)
    {
        var margin = (int)MathF.Round(ShadowMarginDip * _scale);
        var gap = (int)MathF.Round(AnchorGapDip * _scale);
        var shift = (int)MathF.Round(AnchorShiftDip * _scale);

        var right = Math.Min(anchor.X + shift, work.Right - margin);
        var x = right - size.Width;
        var minX = work.Left + margin;
        var maxX = Math.Max(minX, work.Right - margin - size.Width);
        x = Math.Clamp(x, minX, maxX);

        int y;
        if (anchor.Y >= work.Top + work.Height / 2)
        {
            above = true;
            var bottom = Math.Min(anchor.Y - gap, work.Bottom - margin);
            y = bottom - size.Height;
            if (y < work.Top + margin)
            {
                above = false;
                y = anchor.Y + gap;
                if (y + size.Height > work.Bottom - margin)
                {
                    y = Math.Max(work.Top + margin, work.Bottom - margin - size.Height);
                }
            }
        }
        else
        {
            above = false;
            y = Math.Max(anchor.Y + gap, work.Top + margin);
            if (y + size.Height > work.Bottom - margin)
            {
                above = true;
                y = work.Bottom - margin - size.Height;
            }
        }

        var minY = work.Top + margin;
        var maxY = Math.Max(minY, work.Bottom - margin - size.Height);
        y = Math.Clamp(y, minY, maxY);
        return new Rectangle(x, y, size.Width, size.Height);
    }

    private float BuildLayout(bool toolsExpanded)
    {
        _hitAreas.Clear();
        _focusOrder.Clear();

        var contentWidth = MenuWidth - CardPadding * 2f;
        var y = CardPadding;
        _headerRect = new RectangleF(CardPadding, y, contentWidth, HeaderHeight);
        y += HeaderHeight + 14f;

        AddTarget(TrayMenuTarget.Open, new RectangleF(CardPadding, y, contentWidth, PrimaryHeight));
        y += PrimaryHeight + 10f;

        var quickGap = 8f;
        var quickWidth = (contentWidth - quickGap * 2f) / 3f;
        AddTarget(TrayMenuTarget.RestartService, new RectangleF(CardPadding, y, quickWidth, QuickHeight));
        AddTarget(
            TrayMenuTarget.StopService,
            new RectangleF(CardPadding + quickWidth + quickGap, y, quickWidth, QuickHeight));
        AddTarget(
            TrayMenuTarget.CheckForUpdates,
            new RectangleF(CardPadding + (quickWidth + quickGap) * 2f, y, quickWidth, QuickHeight));
        y += QuickHeight + 16f;

        _sectionTitleRect = new RectangleF(CardPadding + 2f, y, contentWidth - 4f, 18f);
        y += 18f + 6f;

        AddTarget(TrayMenuTarget.ToggleAutoUpdate, new RectangleF(CardPadding, y, contentWidth, ToggleRowHeight));
        y += ToggleRowHeight;
        AddTarget(TrayMenuTarget.ToggleStartup, new RectangleF(CardPadding, y, contentWidth, ToggleRowHeight));
        y += ToggleRowHeight + 10f;

        AddTarget(TrayMenuTarget.ToolsToggle, new RectangleF(CardPadding, y, contentWidth, 42f));
        y += 42f;

        if (toolsExpanded)
        {
            y += 8f;
            var toolGap = 8f;
            var toolWidth = (contentWidth - toolGap) / 2f;
            AddTarget(TrayMenuTarget.OpenTrayLog, new RectangleF(CardPadding, y, toolWidth, ToolItemHeight));
            AddTarget(
                TrayMenuTarget.OpenServerLog,
                new RectangleF(CardPadding + toolWidth + toolGap, y, toolWidth, ToolItemHeight));
            y += ToolItemHeight + 6f;
            AddTarget(TrayMenuTarget.OpenDataDirectory, new RectangleF(CardPadding, y, toolWidth, ToolItemHeight));
            AddTarget(
                TrayMenuTarget.OpenSettingsFile,
                new RectangleF(CardPadding + toolWidth + toolGap, y, toolWidth, ToolItemHeight));
            y += ToolItemHeight;
        }

        y += 12f;
        _dividerRect = new RectangleF(CardPadding, y, contentWidth, 1f);
        y += 1f + 10f;

        var footerGap = 8f;
        var exitWidth = 136f;
        var shortcutWidth = contentWidth - footerGap - exitWidth;
        AddTarget(TrayMenuTarget.RecreateShortcut, new RectangleF(CardPadding, y, shortcutWidth, FooterHeight));
        AddTarget(
            TrayMenuTarget.Exit,
            new RectangleF(CardPadding + shortcutWidth + footerGap, y, exitWidth, FooterHeight));
        y += FooterHeight + CardPadding;

        return y;
    }

    private void AddTarget(TrayMenuTarget target, RectangleF rect)
    {
        _hitAreas[target] = rect;
        _focusOrder.Add(target);
    }

    private bool IsTargetEnabled(TrayMenuTarget target) => target switch
    {
        TrayMenuTarget.Open => _snapshot.CanOpen,
        TrayMenuTarget.RestartService => _snapshot.CanRestart,
        TrayMenuTarget.StopService => _snapshot.CanStop,
        TrayMenuTarget.CheckForUpdates => _snapshot.CanCheckForUpdates,
        TrayMenuTarget.ToggleAutoUpdate or TrayMenuTarget.ToggleStartup => _snapshot.CanChangePreferences,
        TrayMenuTarget.ToolsToggle => !_snapshot.IsExiting,
        TrayMenuTarget.OpenTrayLog or TrayMenuTarget.OpenServerLog or
            TrayMenuTarget.OpenDataDirectory or TrayMenuTarget.OpenSettingsFile => !_snapshot.IsExiting,
        TrayMenuTarget.RecreateShortcut => _snapshot.CanRecreateShortcut,
        TrayMenuTarget.Exit => _snapshot.CanExit,
        _ => false,
    };

    private static TrayMenuAction ToAction(TrayMenuTarget target) => target switch
    {
        TrayMenuTarget.Open => TrayMenuAction.Open,
        TrayMenuTarget.RestartService => TrayMenuAction.RestartService,
        TrayMenuTarget.StopService => TrayMenuAction.StopService,
        TrayMenuTarget.CheckForUpdates => TrayMenuAction.CheckForUpdates,
        TrayMenuTarget.ToggleAutoUpdate => TrayMenuAction.ToggleAutoUpdate,
        TrayMenuTarget.ToggleStartup => TrayMenuAction.ToggleStartup,
        TrayMenuTarget.OpenTrayLog => TrayMenuAction.OpenTrayLog,
        TrayMenuTarget.OpenServerLog => TrayMenuAction.OpenServerLog,
        TrayMenuTarget.OpenDataDirectory => TrayMenuAction.OpenDataDirectory,
        TrayMenuTarget.OpenSettingsFile => TrayMenuAction.OpenSettingsFile,
        TrayMenuTarget.RecreateShortcut => TrayMenuAction.RecreateShortcut,
        TrayMenuTarget.Exit => TrayMenuAction.Exit,
        _ => throw new ArgumentOutOfRangeException(nameof(target)),
    };

    private TrayMenuTarget? HitTest(Point clientPoint)
    {
        var x = (clientPoint.X - _shadowPadPx) / _scale;
        var y = (clientPoint.Y - _shadowPadPx) / _scale;
        foreach (var target in _focusOrder)
        {
            if (_hitAreas[target].Contains(x, y))
            {
                return target;
            }
        }
        return null;
    }

    private bool IsInsideCard(Point clientPoint) =>
        clientPoint.X >= _shadowPadPx &&
        clientPoint.Y >= _shadowPadPx &&
        clientPoint.X < _shadowPadPx + _cardWidthPx &&
        clientPoint.Y < _shadowPadPx + _cardHeightPx;

    private void ToggleTools()
    {
        var expanded = !_toolsExpanded;
        var newHeightDip = BuildLayout(expanded);
        _toolsExpanded = expanded;

        var newHeight = Math.Max(1, (int)MathF.Round(newHeightDip * _scale));
        var margin = (int)MathF.Round(ShadowMarginDip * _scale);
        var targetTop = _growsUp ? _frozenBottom - newHeight : _frozenTop;
        var minY = _workArea.Top + margin;
        var maxY = Math.Max(minY, _workArea.Bottom - margin - newHeight);
        var y = Math.Clamp(targetTop, minY, maxY);
        var minX = _workArea.Left + margin;
        var maxX = Math.Max(minX, _workArea.Right - margin - _cardWidthPx);
        var x = Math.Clamp(_frozenRight - _cardWidthPx, minX, maxX);

        // Don't resize the native window and repaint afterwards. Build the new
        // frame first and let UpdateLayeredWindow swap bounds, size and pixels
        // in one atomic step, so there is never a half-resized / stale frame.
        _cardX = x;
        _cardY = y;
        _cardHeightPx = newHeight;
        _outerHeightPx = newHeight + _shadowPadPx * 2;
        _hovered = null;
        _pressed = null;
        Cursor = Cursors.Default;
        RenderLayered();
    }

    private void ActivateTarget(TrayMenuTarget target, bool fromKeyboard)
    {
        if (!Visible || !IsTargetEnabled(target))
        {
            return;
        }

        _pressed = null;
        Capture = false;
        if (target == TrayMenuTarget.ToolsToggle)
        {
            if (!fromKeyboard)
            {
                _keyboardFocus = null;
            }
            ToggleTools();
            return;
        }

        var action = ToAction(target);
        if (action is TrayMenuAction.ToggleAutoUpdate or TrayMenuAction.ToggleStartup)
        {
            // Keep the settings sheet open so both switches are pleasant to
            // use; the caller updates the snapshot as soon as it is saved.
            if (!fromKeyboard)
            {
                _keyboardFocus = null;
            }
            try
            {
                ActionInvoked?.Invoke(action);
            }
            catch (Exception ex)
            {
                Log.Error("Tray menu action failed: " + ex);
            }
            RenderLayered();
            return;
        }

        Dismiss();
        try
        {
            ActionInvoked?.Invoke(action);
        }
        catch (Exception ex)
        {
            Log.Error("Tray menu action failed: " + ex);
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var modifiers = keyData & Keys.Modifiers;
        if (Visible && (modifiers == Keys.None || ((keyData & Keys.KeyCode) == Keys.Tab && modifiers == Keys.Shift)))
        {
            var key = keyData & Keys.KeyCode;
            switch (key)
            {
                case Keys.Escape:
                    Dismiss();
                    return true;
                case Keys.Up:
                    MoveKeyboardFocus(-1);
                    return true;
                case Keys.Down:
                    MoveKeyboardFocus(1);
                    return true;
                case Keys.Home:
                    FocusBoundary(first: true);
                    return true;
                case Keys.End:
                    FocusBoundary(first: false);
                    return true;
                case Keys.Tab:
                    MoveKeyboardFocus((keyData & Keys.Shift) != 0 ? -1 : 1);
                    return true;
                case Keys.Enter:
                case Keys.Space:
                    if (_keyboardFocus is TrayMenuTarget focused && IsTargetEnabled(focused))
                    {
                        ActivateTarget(focused, fromKeyboard: true);
                        return true;
                    }
                    break;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void MoveKeyboardFocus(int delta)
    {
        var enabled = GetEnabledTargets();
        if (enabled.Count == 0)
        {
            return;
        }

        var index = _keyboardFocus is TrayMenuTarget current ? enabled.IndexOf(current) : -1;
        if (index < 0)
        {
            index = delta > 0 ? 0 : enabled.Count - 1;
        }
        else
        {
            index = (index + delta + enabled.Count) % enabled.Count;
        }
        SetKeyboardFocus(enabled[index]);
    }

    private void FocusBoundary(bool first)
    {
        var enabled = GetEnabledTargets();
        if (enabled.Count > 0)
        {
            SetKeyboardFocus(first ? enabled[0] : enabled[^1]);
        }
    }

    private List<TrayMenuTarget> GetEnabledTargets()
    {
        var enabled = new List<TrayMenuTarget>(_focusOrder.Count);
        foreach (var target in _focusOrder)
        {
            if (IsTargetEnabled(target))
            {
                enabled.Add(target);
            }
        }
        return enabled;
    }

    private void SetKeyboardFocus(TrayMenuTarget target)
    {
        _keyboardFocus = target;
        _hovered = null;
        _pressed = null;
        Cursor = Cursors.Default;
        RenderLayered();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var target = HitTest(e.Location);
        if (target is TrayMenuTarget hoveredTarget && !IsTargetEnabled(hoveredTarget))
        {
            target = null;
        }

        var changed = target != _hovered || _keyboardFocus.HasValue;
        if (changed)
        {
            _hovered = target;
            _keyboardFocus = null;
            Cursor = target.HasValue ? Cursors.Hand : Cursors.Default;
            RenderLayered();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hovered.HasValue && !_pressed.HasValue)
        {
            _hovered = null;
            Cursor = Cursors.Default;
            RenderLayered();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if ((e.Button == MouseButtons.Left || e.Button == MouseButtons.Right) && !IsInsideCard(e.Location))
        {
            Dismiss();
            return;
        }
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        _keyboardFocus = null;
        var target = HitTest(e.Location);
        _pressed = target is TrayMenuTarget pressedTarget && IsTargetEnabled(pressedTarget)
            ? pressedTarget
            : null;
        _hovered = _pressed;
        if (_pressed.HasValue)
        {
            Capture = true;
        }
        RenderLayered();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        var pressed = _pressed;
        _pressed = null;
        Capture = false;
        var hit = HitTest(e.Location);
        if (pressed.HasValue && hit == pressed && IsTargetEnabled(pressed.Value))
        {
            ActivateTarget(pressed.Value, fromKeyboard: false);
        }
        else
        {
            _hovered = hit is TrayMenuTarget hoveredTarget && IsTargetEnabled(hoveredTarget)
                ? hoveredTarget
                : null;
            Cursor = _hovered.HasValue ? Cursors.Hand : Cursors.Default;
            RenderLayered();
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && _pressed.HasValue)
        {
            _pressed = null;
            _hovered = null;
            Cursor = Cursors.Default;
            RenderLayered();
        }
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (Visible)
        {
            Dismiss();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Dismiss();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible)
        {
            _hovered = null;
            _pressed = null;
            _keyboardFocus = null;
            if (Capture)
            {
                Capture = false;
            }
            Cursor = Cursors.Default;
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // The visible surface is supplied atomically through UpdateLayeredWindow.
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // Do not draw through GDI here: WM_PAINT would update the old window
        // surface independently from the layered bitmap and reintroduce tearing.
    }

    private void RenderMenuContent(Graphics g, int cardWidthPx, int cardHeightPx)
    {
        PaintBackground(g, cardWidthPx, cardHeightPx);
        PaintHeader(g);
        PaintPrimaryButton(g);
        PaintQuickTile(g, TrayMenuTarget.RestartService, TrayMenuIcon.Restart, "重启服务");
        PaintQuickTile(g, TrayMenuTarget.StopService, TrayMenuIcon.Stop, "停止服务");
        PaintQuickTile(g, TrayMenuTarget.CheckForUpdates, TrayMenuIcon.Update, "检查更新");
        DrawText(g, "启动与偏好", _sectionFont!, _palette.TextSecondary, _sectionTitleRect,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

        PaintToggleRow(
            g,
            TrayMenuTarget.ToggleAutoUpdate,
            "启动时自动更新 DSH",
            "有新版时先更新，再启动服务",
            _snapshot.AutoUpdateEnabled);
        PaintToggleRow(
            g,
            TrayMenuTarget.ToggleStartup,
            "开机时在后台启动",
            "只启动托盘，不启动 DSH 服务",
            _snapshot.StartupEnabled);
        PaintToolsToggle(g);
        if (_toolsExpanded)
        {
            PaintToolItem(g, TrayMenuTarget.OpenTrayLog, TrayMenuIcon.Document, "托盘日志");
            PaintToolItem(g, TrayMenuTarget.OpenServerLog, TrayMenuIcon.Terminal, "服务日志");
            PaintToolItem(g, TrayMenuTarget.OpenDataDirectory, TrayMenuIcon.Folder, "数据目录");
            PaintToolItem(g, TrayMenuTarget.OpenSettingsFile, TrayMenuIcon.Sliders, "配置文件");
        }
        PaintDivider(g);
        PaintFooterButton(g, TrayMenuTarget.RecreateShortcut, TrayMenuIcon.Shortcut, "重建桌面快捷方式", dangerous: false);
        PaintFooterButton(g, TrayMenuTarget.Exit, TrayMenuIcon.Power, "停止并退出", dangerous: true);
    }

    private void PaintBackground(Graphics g, int cardWidthPx, int cardHeightPx)
    {
        var bounds = new RectangleF(0, 0, cardWidthPx, cardHeightPx);
        using (var path = TrayMenuIcons.RoundedRectangle(bounds, CardRadius * _scale))
        using (var brush = new LinearGradientBrush(
                   bounds, _palette.BackgroundTop, _palette.BackgroundBottom, LinearGradientMode.Vertical))
        {
            g.FillPath(brush, path);
        }
        var inset = Math.Max(0.5f, 0.5f * _scale);
        var borderRect = RectangleF.Inflate(bounds, -inset, -inset);
        using var borderPath = TrayMenuIcons.RoundedRectangle(borderRect, Math.Max(1f, CardRadius * _scale - inset));
        using var borderPen = new Pen(_palette.Border, Math.Max(1f, _scale));
        g.DrawPath(borderPen, borderPath);
    }

    private void PaintHeader(Graphics g)
    {
        var artworkDip = new RectangleF(_headerRect.X, _headerRect.Y + 1f, 42f, 42f);
        if (_brandArtwork != null)
        {
            g.DrawImage(_brandArtwork, ToPx(artworkDip));
        }

        var statusText = _snapshot.StatusLabel;
        var statusTextSize = MeasureText(g, statusText, _statusFont!);
        var statusTextWidthDip = statusTextSize.Width / _scale;
        const float dotDiameter = 6.4f;
        const float dotGap = 6f;
        var contentWidth = dotDiameter + dotGap + statusTextWidthDip;
        var pillWidth = Math.Max(66f, contentWidth + 22f);
        const float pillHeight = 26f;
        var pillRect = new RectangleF(
            _headerRect.Right - pillWidth,
            _headerRect.Y + (HeaderHeight - pillHeight) / 2f,
            pillWidth,
            pillHeight);
        var statusColors = _palette.GetStatusColors(_snapshot.State);
        FillRounded(g, pillRect, pillHeight / 2f, statusColors.Background);

        var contentLeft = pillRect.X + (pillRect.Width - contentWidth) / 2f;
        var dotRect = new RectangleF(
            contentLeft,
            pillRect.Y + (pillHeight - dotDiameter) / 2f,
            dotDiameter,
            dotDiameter);
        using (var dotBrush = new SolidBrush(statusColors.Dot))
        {
            var dotPx = ToPx(dotRect);
            g.FillEllipse(dotBrush, dotPx);
        }
        var statusRect = new RectangleF(
            contentLeft + dotDiameter + dotGap,
            pillRect.Y,
            statusTextWidthDip + 8f,
            pillHeight);
        DrawText(g, statusText, _statusFont!, statusColors.Foreground, statusRect,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

        var textLeft = _headerRect.X + 54f;
        var textWidth = Math.Max(40f, pillRect.X - 10f - textLeft);
        var titleRect = new RectangleF(textLeft, _headerRect.Y, textWidth, 25f);
        var subtitleRect = new RectangleF(textLeft, _headerRect.Y + 24f, textWidth, 18f);
        DrawText(g, "DeepSeek Harness", _brandFont!, _palette.TextPrimary, titleRect,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        DrawText(g, _snapshot.Subtitle, _subtitleFont!, _palette.TextSecondary, subtitleRect,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }

    private void PaintPrimaryButton(Graphics g)
    {
        var target = TrayMenuTarget.Open;
        var rect = _hitAreas[target];
        var enabled = IsTargetEnabled(target);
        var pressed = enabled && _pressed == target;
        var hovered = enabled && _hovered == target;

        var top = !enabled
            ? TrayMenuColors.Blend(_palette.PrimaryTop, _palette.BackgroundBottom, 0.58f)
            : pressed ? _palette.PrimaryPressedTop : hovered ? _palette.PrimaryHoverTop : _palette.PrimaryTop;
        var bottom = !enabled
            ? TrayMenuColors.Blend(_palette.PrimaryBottom, _palette.BackgroundBottom, 0.58f)
            : pressed ? _palette.PrimaryPressedBottom : hovered ? _palette.PrimaryHoverBottom : _palette.PrimaryBottom;
        var foreground = enabled
            ? _palette.PrimaryText
            : TrayMenuColors.Blend(_palette.PrimaryText, _palette.BackgroundBottom, 0.55f);

        var rectPx = ToPx(rect);
        using (var path = TrayMenuIcons.RoundedRectangle(rectPx, 12f * _scale))
        {
            using var brush = new LinearGradientBrush(rectPx, top, bottom, LinearGradientMode.Vertical);
            g.FillPath(brush, path);
            if (enabled)
            {
                var inset = 0.5f * _scale;
                var borderRect = RectangleF.Inflate(rectPx, -inset, -inset);
                using var borderPath = TrayMenuIcons.RoundedRectangle(borderRect, 12f * _scale - inset);
                var borderMix = hovered ? 0.78f : 0.55f;
                using var borderPen = new Pen(TrayMenuColors.Blend(top, _palette.PrimaryBorder, borderMix), Math.Max(1f, _scale));
                g.DrawPath(borderPen, borderPath);
            }
        }

        var plate = new RectangleF(rect.X + 13f, rect.Y + (rect.Height - 30f) / 2f, 30f, 30f);
        var platePx = ToPx(plate);
        using (var platePath = TrayMenuIcons.RoundedRectangle(platePx, 9f * _scale))
        using (var plateBrush = new SolidBrush(Color.FromArgb(enabled ? (hovered ? 64 : 48) : 22, 255, 255, 255)))
        {
            g.FillPath(plateBrush, platePath);
        }
        var iconRect = ToPx(new RectangleF(plate.X + 7f, plate.Y + 7f, 16f, 16f));
        TrayMenuIcons.Draw(g, TrayMenuIcon.Open, iconRect, foreground, 1.9f * _scale);

        var textRect = new RectangleF(rect.X + 54f, rect.Y, rect.Width - 68f, rect.Height);
        DrawText(g, "打开 DeepSeek Harness", _primaryFont!, foreground, textRect,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        DrawFocusRing(g, target, rect, 12f);
    }

    private void PaintQuickTile(Graphics g, TrayMenuTarget target, TrayMenuIcon icon, string label)
    {
        var rect = _hitAreas[target];
        var enabled = IsTargetEnabled(target);
        var pressed = enabled && _pressed == target;
        var hovered = enabled && _hovered == target;
        var background = !enabled
            ? _palette.QuickBackground
            : pressed ? _palette.QuickPressed : hovered ? _palette.QuickHover : _palette.QuickBackground;
        var border = !enabled
            ? _palette.QuickBorder
            : hovered || pressed ? _palette.QuickHoverBorder : _palette.QuickBorder;

        FillRounded(g, rect, 12f, background);
        StrokeRounded(g, rect, 12f, border, 1f);

        var iconColor = enabled ? _palette.Accent : _palette.TextDisabled;
        var textColor = enabled ? _palette.TextPrimary : _palette.TextDisabled;
        var iconRect = ToPx(new RectangleF(rect.X + (rect.Width - 20f) / 2f, rect.Y + 11f, 20f, 20f));
        TrayMenuIcons.Draw(g, icon, iconRect, iconColor, 1.8f * _scale);

        var textRect = new RectangleF(rect.X + 4f, rect.Y + 36f, rect.Width - 8f, 21f);
        DrawText(g, label, _tileFont!, textColor, textRect,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        DrawFocusRing(g, target, rect, 12f);
    }

    private void PaintToggleRow(
        Graphics g,
        TrayMenuTarget target,
        string title,
        string description,
        bool isOn)
    {
        var rect = _hitAreas[target];
        var enabled = IsTargetEnabled(target);
        var pressed = enabled && _pressed == target;
        var hovered = enabled && _hovered == target;
        if (hovered || pressed)
        {
            FillRounded(g, rect, ControlRadius, _palette.RowHover);
        }

        var titleColor = enabled ? _palette.TextPrimary : _palette.TextDisabled;
        var descriptionColor = enabled ? _palette.TextSecondary : _palette.TextDisabled;
        var textWidth = rect.Width - 12f - 12f - 38f - 12f;
        var titleRect = new RectangleF(rect.X + 12f, rect.Y + 5f, textWidth, 21f);
        var descriptionRect = new RectangleF(rect.X + 12f, rect.Y + 26f, textWidth, 17f);
        DrawText(g, title, _rowTitleFont!, titleColor, titleRect,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        DrawText(g, description, _rowDescriptionFont!, descriptionColor, descriptionRect,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

        var switchRect = new RectangleF(rect.Right - 12f - 38f, rect.Y + (rect.Height - 22f) / 2f, 38f, 22f);
        var trackColor = isOn
            ? (enabled ? _palette.SwitchOn : _palette.SwitchDisabledOn)
            : (enabled ? _palette.SwitchOff : _palette.SwitchDisabledOff);
        FillRounded(g, switchRect, 11f, trackColor);

        const float knobDiameter = 16f;
        var knobX = switchRect.X + (isOn ? 19f : 3f);
        var knobY = switchRect.Y + 3f;
        var knobRectPx = ToPx(new RectangleF(knobX, knobY, knobDiameter, knobDiameter));
        using (var shadowBrush = new SolidBrush(Color.FromArgb(enabled ? 42 : 16, 0, 0, 0)))
        {
            g.FillEllipse(
                shadowBrush,
                knobRectPx.X,
                knobRectPx.Y + 1f * _scale,
                knobRectPx.Width,
                knobRectPx.Height);
        }
        var knobColor = enabled
            ? _palette.SwitchKnob
            : TrayMenuColors.Blend(_palette.SwitchKnob, trackColor, 0.35f);
        using (var knobBrush = new SolidBrush(knobColor))
        {
            g.FillEllipse(knobBrush, knobRectPx);
        }
        DrawFocusRing(g, target, rect, ControlRadius);
    }

    private void PaintToolsToggle(Graphics g)
    {
        var target = TrayMenuTarget.ToolsToggle;
        var rect = _hitAreas[target];
        var enabled = IsTargetEnabled(target);
        var pressed = enabled && _pressed == target;
        var hovered = enabled && _hovered == target;
        if ((hovered || pressed) && enabled)
        {
            FillRounded(g, rect, ControlRadius, _palette.GhostHover);
        }

        var color = enabled ? _palette.TextPrimary : _palette.TextDisabled;
        var iconColor = enabled ? _palette.TextSecondary : _palette.TextDisabled;
        var iconRect = ToPx(new RectangleF(rect.X + 12f, rect.Y + (rect.Height - 18f) / 2f, 18f, 18f));
        TrayMenuIcons.Draw(g, TrayMenuIcon.Sliders, iconRect, iconColor, 1.7f * _scale);

        var textRect = new RectangleF(rect.X + 40f, rect.Y, rect.Width - 76f, rect.Height);
        DrawText(g, _toolsExpanded ? "收起工具与日志" : "工具与日志", _toolsFont!, color, textRect,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

        var chevronRect = ToPx(new RectangleF(rect.Right - 12f - 16f, rect.Y + (rect.Height - 16f) / 2f, 16f, 16f));
        TrayMenuIcons.Draw(
            g,
            _toolsExpanded ? TrayMenuIcon.ChevronUp : TrayMenuIcon.ChevronDown,
            chevronRect,
            iconColor,
            1.8f * _scale);
        DrawFocusRing(g, target, rect, ControlRadius);
    }

    private void PaintToolItem(Graphics g, TrayMenuTarget target, TrayMenuIcon icon, string label)
    {
        var rect = _hitAreas[target];
        var enabled = IsTargetEnabled(target);
        var pressed = enabled && _pressed == target;
        var hovered = enabled && _hovered == target;
        var background = !enabled
            ? _palette.QuickBackground
            : pressed ? _palette.QuickPressed : hovered ? _palette.QuickHover : _palette.QuickBackground;
        var border = hovered || pressed ? _palette.QuickHoverBorder : _palette.QuickBorder;

        FillRounded(g, rect, ControlRadius, background);
        StrokeRounded(g, rect, ControlRadius, border, 1f);

        var color = enabled ? _palette.TextPrimary : _palette.TextDisabled;
        var iconColor = enabled ? _palette.Accent : _palette.TextDisabled;
        var iconRect = ToPx(new RectangleF(rect.X + 11f, rect.Y + (rect.Height - 16f) / 2f, 16f, 16f));
        TrayMenuIcons.Draw(g, icon, iconRect, iconColor, 1.7f * _scale);
        var textRect = new RectangleF(rect.X + 34f, rect.Y, rect.Width - 38f, rect.Height);
        DrawText(g, label, _toolItemFont!, color, textRect,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        DrawFocusRing(g, target, rect, ControlRadius);
    }

    private void PaintDivider(Graphics g)
    {
        using var brush = new SolidBrush(_palette.Divider);
        g.FillRectangle(brush, ToPx(_dividerRect));
    }

    private void PaintFooterButton(
        Graphics g,
        TrayMenuTarget target,
        TrayMenuIcon icon,
        string label,
        bool dangerous)
    {
        var rect = _hitAreas[target];
        var enabled = IsTargetEnabled(target);
        var pressed = enabled && _pressed == target;
        var hovered = enabled && _hovered == target;

        Color background;
        Color border;
        Color foreground;
        Color iconColor;
        if (dangerous)
        {
            background = !enabled
                ? _palette.SecondaryBackground
                : pressed ? _palette.DangerPressed : hovered ? _palette.DangerHover : _palette.DangerBackground;
            border = !enabled
                ? _palette.SecondaryBorder
                : hovered || pressed ? _palette.DangerBorderHover : _palette.DangerBorder;
            foreground = enabled ? _palette.DangerText : _palette.TextDisabled;
            iconColor = foreground;
        }
        else
        {
            background = !enabled
                ? _palette.SecondaryBackground
                : pressed ? _palette.SecondaryPressed : hovered ? _palette.SecondaryHover : _palette.SecondaryBackground;
            // Keep this neutral footer button neutral even when hovered.
            border = hovered || pressed
                ? TrayMenuColors.Blend(_palette.SecondaryBorder, _palette.Accent, 0.42f)
                : _palette.SecondaryBorder;
            foreground = enabled ? _palette.SecondaryText : _palette.TextDisabled;
            iconColor = enabled ? _palette.TextSecondary : _palette.TextDisabled;
        }

        FillRounded(g, rect, ControlRadius, background);
        StrokeRounded(g, rect, ControlRadius, border, 1f);

        var measured = MeasureText(g, label, _footerFont!);
        var labelWidthDip = measured.Width / _scale;
        const float iconSize = 16f;
        const float gap = 6f;
        var contentWidth = iconSize + gap + labelWidthDip;
        var startX = rect.X + (rect.Width - contentWidth) / 2f;
        var iconRect = ToPx(new RectangleF(startX, rect.Y + (rect.Height - iconSize) / 2f, iconSize, iconSize));
        TrayMenuIcons.Draw(g, icon, iconRect, iconColor, 1.85f * _scale);
        var labelRect = new RectangleF(startX + iconSize + gap, rect.Y, labelWidthDip + 6f, rect.Height);
        DrawText(g, label, _footerFont!, foreground, labelRect,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        DrawFocusRing(g, target, rect, ControlRadius);
    }

    private void DrawFocusRing(Graphics g, TrayMenuTarget target, RectangleF rectDip, float radiusDip)
    {
        if (_keyboardFocus != target)
        {
            return;
        }
        var rect = ToPx(RectangleF.Inflate(rectDip, 2.5f, 2.5f));
        using var path = TrayMenuIcons.RoundedRectangle(rect, (radiusDip + 2.5f) * _scale);
        using var pen = new Pen(_palette.FocusRing, 2f * _scale)
        {
            LineJoin = LineJoin.Round,
            Alignment = PenAlignment.Center,
        };
        g.DrawPath(pen, path);
    }

    private void FillRounded(Graphics g, RectangleF rectDip, float radiusDip, Color color)
    {
        using var path = TrayMenuIcons.RoundedRectangle(ToPx(rectDip), radiusDip * _scale);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    private void StrokeRounded(Graphics g, RectangleF rectDip, float radiusDip, Color color, float widthDip)
    {
        var width = Math.Max(1f, widthDip * _scale);
        var inset = widthDip * _scale / 2f;
        var rect = ToPx(rectDip);
        rect = RectangleF.Inflate(rect, -inset, -inset);
        using var path = TrayMenuIcons.RoundedRectangle(rect, Math.Max(1f, radiusDip * _scale - inset));
        using var pen = new Pen(color, width) { LineJoin = LineJoin.Round };
        g.DrawPath(pen, path);
    }

    private RectangleF ToPx(RectangleF rectDip) =>
        new(rectDip.X * _scale, rectDip.Y * _scale, rectDip.Width * _scale, rectDip.Height * _scale);

    private static StringFormat CreateStringFormat(TextFormatFlags flags)
    {
        var format = new StringFormat(StringFormat.GenericTypographic)
        {
            FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces,
            Trimming = (flags & TextFormatFlags.EndEllipsis) != 0
                ? StringTrimming.EllipsisCharacter
                : StringTrimming.None,
        };
        if ((flags & TextFormatFlags.HorizontalCenter) != 0)
        {
            format.Alignment = StringAlignment.Center;
        }
        else if ((flags & TextFormatFlags.Right) != 0)
        {
            format.Alignment = StringAlignment.Far;
        }
        format.LineAlignment = (flags & TextFormatFlags.VerticalCenter) != 0
            ? StringAlignment.Center
            : StringAlignment.Near;
        return format;
    }

    private Size MeasureText(Graphics g, string text, Font font)
    {
        using var format = CreateStringFormat(TextFormatFlags.Left | TextFormatFlags.NoPadding);
        var size = g.MeasureString(text, font, new SizeF(10000f, 10000f), format);
        return new Size((int)MathF.Ceiling(size.Width), (int)MathF.Ceiling(size.Height));
    }

    private void DrawText(
        Graphics g,
        string text,
        Font font,
        Color color,
        RectangleF rectDip,
        TextFormatFlags flags)
    {
        var rect = ToPx(rectDip);
        var previousHint = g.TextRenderingHint;
        var previousCompositing = g.CompositingQuality;
        try
        {
            // Our layered frame is rendered with GDI+ text so glyphs get smooth
            // grayscale antialiasing without ClearType color fringes on the
            // transparent bitmap.
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.CompositingQuality = CompositingQuality.HighQuality;
            using var format = CreateStringFormat(flags);
            using var brush = new SolidBrush(color);
            g.DrawString(text, font, brush, rect, format);
        }
        finally
        {
            g.TextRenderingHint = previousHint;
            g.CompositingQuality = previousCompositing;
        }
    }

    protected override AccessibleObject CreateAccessibilityInstance() =>
        new TrayMenuAccessibleObject(this);

    private string GetAccessibleName(TrayMenuTarget target) => target switch
    {
        TrayMenuTarget.Open => "打开 DeepSeek Harness",
        TrayMenuTarget.RestartService => "重启 DSH 服务",
        TrayMenuTarget.StopService => "停止 DSH 服务",
        TrayMenuTarget.CheckForUpdates => "检查 DSH 更新",
        TrayMenuTarget.ToggleAutoUpdate => "启动时自动更新 DSH：" + (_snapshot.AutoUpdateEnabled ? "已开启" : "已关闭"),
        TrayMenuTarget.ToggleStartup => "开机时在后台启动：" + (_snapshot.StartupEnabled ? "已开启" : "已关闭"),
        TrayMenuTarget.ToolsToggle => _toolsExpanded ? "收起工具与日志" : "展开工具与日志",
        TrayMenuTarget.OpenTrayLog => "打开托盘日志",
        TrayMenuTarget.OpenServerLog => "打开 DSH 服务日志",
        TrayMenuTarget.OpenDataDirectory => "打开数据目录",
        TrayMenuTarget.OpenSettingsFile => "打开配置文件",
        TrayMenuTarget.RecreateShortcut => "重建桌面快捷方式",
        TrayMenuTarget.Exit => "停止并退出",
        _ => "",
    };

    private string GetAccessibleDescription(TrayMenuTarget target) => target switch
    {
        TrayMenuTarget.Open => "打开或重新聚焦 DeepSeek Harness；服务未运行时先启动服务。",
        TrayMenuTarget.RestartService => "停止并重新启动 WSL 中的 DSH 服务。",
        TrayMenuTarget.StopService => "停止 WSL 中的 DSH 服务，并关闭 DSH 窗口。",
        TrayMenuTarget.CheckForUpdates => "检查 npm 上的最新 DSH，有更新时停止、更新并重新启动服务。",
        TrayMenuTarget.ToggleAutoUpdate => "启动前检查并安装最新版 DSH。",
        TrayMenuTarget.ToggleStartup => "登录 Windows 时只启动托盘，不启动 DSH 服务。",
        TrayMenuTarget.ToolsToggle => "展开或收起日志、数据目录与配置文件入口。",
        TrayMenuTarget.OpenTrayLog => "用记事本打开托盘日志。",
        TrayMenuTarget.OpenServerLog => "用记事本打开 DSH 服务日志。",
        TrayMenuTarget.OpenDataDirectory => "在文件资源管理器中打开数据目录。",
        TrayMenuTarget.OpenSettingsFile => "打开 settings.json 配置文件。",
        TrayMenuTarget.RecreateShortcut => "重新创建桌面上的 DeepSeek Harness (WSL) 快捷方式。",
        TrayMenuTarget.Exit => "关闭 DSH 窗口、停止 WSL 中的 DSH 服务，并退出托盘。",
        _ => "",
    };

    private sealed class TrayMenuAccessibleObject : ControlAccessibleObject
    {
        private readonly TrayMenuForm _owner;

        public TrayMenuAccessibleObject(TrayMenuForm owner)
            : base(owner)
        {
            _owner = owner;
        }

        public override AccessibleRole Role => AccessibleRole.MenuPopup;

        public override int GetChildCount() => _owner._focusOrder.Count;

        public override AccessibleObject? GetChild(int index)
        {
            if (index < 0 || index >= _owner._focusOrder.Count)
            {
                return null;
            }
            return new TrayMenuItemAccessibleObject(_owner, _owner._focusOrder[index], this);
        }

        public override AccessibleObject? GetFocused()
        {
            return _owner._keyboardFocus is TrayMenuTarget target
                ? new TrayMenuItemAccessibleObject(_owner, target, this)
                : base.GetFocused();
        }

        public override AccessibleObject? HitTest(int x, int y)
        {
            if (!_owner.IsHandleCreated)
            {
                return null;
            }
            var target = _owner.HitTest(_owner.PointToClient(new Point(x, y)));
            return target is TrayMenuTarget hit
                ? new TrayMenuItemAccessibleObject(_owner, hit, this)
                : null;
        }
    }

    private sealed class TrayMenuItemAccessibleObject : AccessibleObject
    {
        private readonly TrayMenuForm _owner;
        private readonly TrayMenuTarget _target;
        private readonly AccessibleObject _parent;

        public TrayMenuItemAccessibleObject(TrayMenuForm owner, TrayMenuTarget target, AccessibleObject parent)
        {
            _owner = owner;
            _target = target;
            _parent = parent;
        }

        public override AccessibleRole Role => _target switch
        {
            TrayMenuTarget.ToggleAutoUpdate or TrayMenuTarget.ToggleStartup => AccessibleRole.CheckButton,
            TrayMenuTarget.ToolsToggle => AccessibleRole.PushButton,
            _ => AccessibleRole.MenuItem,
        };

        public override string? Name
        {
            get => _owner.GetAccessibleName(_target);
            set { }
        }

        public override string? Description => _owner.GetAccessibleDescription(_target);

        public override AccessibleObject Parent => _parent;

        public override Rectangle Bounds
        {
            get
            {
                if (!_owner.IsHandleCreated || !_owner._hitAreas.TryGetValue(_target, out var dipRect))
                {
                    return Rectangle.Empty;
                }
                var px = _owner.ToPx(dipRect);
                var pad = _owner._shadowPadPx;
                return _owner.RectangleToScreen(Rectangle.Round(
                    new RectangleF(px.X + pad, px.Y + pad, px.Width, px.Height)));
            }
        }

        public override AccessibleStates State
        {
            get
            {
                var state = AccessibleStates.Focusable | AccessibleStates.Selectable;
                if (!_owner.IsTargetEnabled(_target))
                {
                    state |= AccessibleStates.Unavailable;
                }
                if (_owner._keyboardFocus == _target)
                {
                    state |= AccessibleStates.Focused;
                }
                if ((_target == TrayMenuTarget.ToggleAutoUpdate && _owner._snapshot.AutoUpdateEnabled) ||
                    (_target == TrayMenuTarget.ToggleStartup && _owner._snapshot.StartupEnabled))
                {
                    state |= AccessibleStates.Checked;
                }
                if (_target == TrayMenuTarget.ToolsToggle && _owner._toolsExpanded)
                {
                    state |= AccessibleStates.Expanded;
                }
                return state;
            }
        }

        public override string DefaultAction => _target switch
        {
            TrayMenuTarget.ToggleAutoUpdate => _owner._snapshot.AutoUpdateEnabled ? "关闭" : "开启",
            TrayMenuTarget.ToggleStartup => _owner._snapshot.StartupEnabled ? "关闭" : "开启",
            TrayMenuTarget.ToolsToggle => _owner._toolsExpanded ? "收起" : "展开",
            _ => "打开",
        };

        public override void DoDefaultAction()
        {
            if (!_owner.IsDisposed && _owner.IsHandleCreated)
            {
                _owner.BeginInvoke(new Action(() => _owner.ActivateTarget(_target, fromKeyboard: false)));
            }
        }

        public override void Select(AccessibleSelection flags)
        {
            if ((flags & AccessibleSelection.TakeFocus) == 0 || !_owner.IsHandleCreated)
            {
                return;
            }
            _owner.BeginInvoke(new Action(() =>
            {
                if (_owner.IsTargetEnabled(_target))
                {
                    _owner.SetKeyboardFocus(_target);
                }
            }));
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeLayerResources();
            DisposeFonts();
            _brandArtwork?.Dispose();
            _brandArtwork = null;
        }
        base.Dispose(disposing);
    }
}
