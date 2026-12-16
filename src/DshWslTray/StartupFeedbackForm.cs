using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DshWslTray;

/// <summary>
/// Immediate, non-activating status card shown while the launcher starts DSH
/// inside WSL. The Edge window only appears after WSL has answered, the
/// runtime is ready and the service is listening, so this card is the first
/// visible acknowledgement of a desktop-icon click. It reports each stage,
/// stays topmost while the Edge window is created, and turns into an error
/// card if startup fails.
/// </summary>
internal sealed class StartupFeedbackForm : Form
{
    private const float CardWidthDip = 448f;
    private const float CardHeightDip = 232f;
    private const float CardRadiusDip = 16f;
    private const float ShadowPaddingDip = 18f;
    private const int AutoDismissMs = 15000;

    private const float PaddingDip = 24f;
    private const float HeaderTopDip = 22f;
    private const float HeaderHeightDip = 46f;
    private const float HeaderTextLeftDip = 82f;
    private const float PillHeightDip = 28f;
    private const float HeadlineTopDip = 92f;
    private const float HeadlineHeightDip = 28f;
    private const float DetailTopDip = 123f;
    private const float DetailHeightDip = 44f;
    private const float FooterTopDip = 172f;
    private const float FooterHeightDip = 38f;

    private const int UlwAlpha = 0x02;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const byte AcSrcOver = 0x00;
    private const byte AcSrcAlpha = 0x01;
    private const int WsExLayered = 0x00080000;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;
    private const string ErrorHeadline = "未能启动 WSL 中的 DSH";
    private const string WorkingFooter = "启动完成后会自动打开 DSH 窗口，通常只需几秒。";
    private const string ErrorFooter = "点击此提示关闭 · 详细信息已写入托盘日志";

    private static readonly Lazy<string> BodyFamilyName = new(() => FindFamily(
        "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI"));
    private static readonly Lazy<string> BrandFamilyName = new(() => FindFamily(
        "Segoe UI Semibold", "Segoe UI Variable Display", "Segoe UI"));

    private readonly Icon _appIcon;
    private readonly bool? _themeOverride;
    private readonly System.Windows.Forms.Timer _animationTimer;
    private readonly System.Windows.Forms.Timer _dismissTimer;

    private TrayMenuPalette _palette = TrayMenuPalette.Light;
    private Bitmap? _brandArtwork;
    private float _scale = 1f;
    private float _fontScale;
    private float _angle;
    private bool _active;
    private bool _failed;
    private Screen _targetScreen = DisplayLayout.PrimaryScreen();
    private string _headline = "正在启动 WSL 中的 DSH";
    private string _detail = "正在连接 WSL…";
    private Rectangle _workArea;
    private int _cardX;
    private int _cardY;
    private int _cardWidthPx;
    private int _cardHeightPx;
    private int _outerWidthPx;
    private int _outerHeightPx;
    private int _shadowPadPx;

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
    private Font? _headlineFont;
    private Font? _detailFont;
    private Font? _footerFont;

    public StartupFeedbackForm(Icon appIcon, bool? darkThemeOverride = null)
    {
        _appIcon = appIcon;
        _themeOverride = darkThemeOverride;

        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        UpdateStyles();

        AutoScaleMode = AutoScaleMode.None;
        BackColor = _palette.BackgroundBottom;
        ClientSize = new Size(448, 232);
        DoubleBuffered = true;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        Text = "DeepSeek Harness (WSL) 启动状态";
        AccessibleName = "DeepSeek Harness (WSL) 启动状态";
        AccessibleDescription = "正在启动 WSL 中的 DSH，正在连接 WSL。";
        AccessibleRole = AccessibleRole.StatusBar;

        _animationTimer = new System.Windows.Forms.Timer { Interval = 50 };
        _animationTimer.Tick += (_, _) =>
        {
            _angle = (_angle + 15f) % 360f;
            RenderLayered();
        };

        _dismissTimer = new System.Windows.Forms.Timer { Interval = AutoDismissMs };
        _dismissTimer.Tick += (_, _) =>
        {
            _dismissTimer.Stop();
            if (_failed)
            {
                Dismiss();
            }
        };
    }

    public bool IsActive => _active && !IsDisposed;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExLayered | WsExNoActivate | WsExToolWindow;
            return cp;
        }
    }

    /// <summary>
    /// Shows the progress card, or resets an existing error card back to work.
    /// The first frame is rendered before the window becomes visible.
    /// </summary>
    public void ShowWorking(string headline, string detail, Screen? targetScreen = null)
    {
        if (IsDisposed)
        {
            return;
        }

        _failed = false;
        _targetScreen = targetScreen ?? DisplayLayout.PrimaryScreen();
        _headline = string.IsNullOrWhiteSpace(headline) ? "正在启动 WSL 中的 DSH" : headline;
        _detail = NormalizeDetail(detail);
        _active = true;
        _dismissTimer.Stop();
        UpdateWindowText();

        try
        {
            EnsurePresented();
            if (!_animationTimer.Enabled)
            {
                _angle = 0f;
                _animationTimer.Start();
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Unable to show startup feedback: " + ex.Message);
        }
    }

    /// <summary>
    /// Updates the detail line without changing the card's position or focus.
    /// </summary>
    public void SetProgress(string detail)
    {
        if (IsDisposed || !_active || _failed)
        {
            return;
        }
        detail = NormalizeDetail(detail);
        if (detail.Length == 0 || string.Equals(_detail, detail, StringComparison.Ordinal))
        {
            return;
        }
        _detail = detail;
        UpdateWindowText();
        RenderLayered();
    }

    /// <summary>
    /// Switches the card to its error state. It stays visible until clicked,
    /// dismissed programmatically, or closed by the auto-dismiss timeout.
    /// </summary>
    public void ShowError(string detail)
    {
        if (IsDisposed)
        {
            return;
        }
        _failed = true;
        _detail = NormalizeDetail(detail);
        if (_detail.Length == 0)
        {
            _detail = "启动失败，请查看托盘日志。";
        }
        _active = true;
        _animationTimer.Stop();
        UpdateWindowText();

        try
        {
            EnsurePresented();
            _dismissTimer.Stop();
            _dismissTimer.Start();
        }
        catch (Exception ex)
        {
            Log.Warn("Unable to show startup error feedback: " + ex.Message);
        }
    }

    public void Dismiss()
    {
        _active = false;
        _animationTimer.Stop();
        _dismissTimer.Stop();
        if (!IsDisposed && Visible)
        {
            Hide();
        }
    }

    private static string NormalizeDetail(string? text) =>
        (text ?? "").Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();

    private void UpdateWindowText()
    {
        var headline = _failed ? ErrorHeadline : _headline;
        var title = headline + " — DeepSeek Harness (WSL)";
        if (!string.Equals(Text, title, StringComparison.Ordinal))
        {
            Text = title;
        }
        AccessibleName = "DeepSeek Harness (WSL) 启动状态";
        AccessibleDescription = headline + "。" + _detail;
    }

    private void EnsurePresented()
    {
        _palette = (_themeOverride ?? SystemPrefersDark()) ? TrayMenuPalette.Dark : TrayMenuPalette.Light;
        BackColor = _palette.BackgroundBottom;
        // The caller supplies the display where the next DSH Edge window will
        // open (its last saved placement, or the primary display by default).
        var screen = _targetScreen;
        _scale = DisplayLayout.GetScaleForPoint(DisplayLayout.CenterOf(screen));
        EnsureResources(_scale);
        Cursor = _failed ? Cursors.Hand : Cursors.Default;

        _cardWidthPx = Math.Max(1, (int)MathF.Round(CardWidthDip * _scale));
        _cardHeightPx = Math.Max(1, (int)MathF.Round(CardHeightDip * _scale));
        _shadowPadPx = Math.Max(1, (int)MathF.Round(ShadowPaddingDip * _scale));
        _outerWidthPx = _cardWidthPx + _shadowPadPx * 2;
        _outerHeightPx = _cardHeightPx + _shadowPadPx * 2;

        if (!Visible)
        {
            _workArea = screen.WorkingArea;
            _cardX = _workArea.Left + (_workArea.Width - _cardWidthPx) / 2;
            _cardY = _workArea.Top + (_workArea.Height - _cardHeightPx) / 2 - (int)MathF.Round(24f * _scale);
            var minX = _workArea.Left + _shadowPadPx;
            var maxX = Math.Max(minX, _workArea.Right - _shadowPadPx - _cardWidthPx);
            _cardX = Math.Clamp(_cardX, minX, maxX);
            var minY = _workArea.Top + _shadowPadPx;
            var maxY = Math.Max(minY, _workArea.Bottom - _shadowPadPx - _cardHeightPx);
            _cardY = Math.Clamp(_cardY, minY, maxY);

            Bounds = new Rectangle(
                _cardX - _shadowPadPx,
                _cardY - _shadowPadPx,
                _outerWidthPx,
                _outerHeightPx);
            EnsureLayerResources();
            RenderLayerFrame();
            ApplyLayeredWindow();
            Show();
            // WinForms may perform its own show/position work; submit the
            // finished frame again so the first visible frame is complete.
            ApplyLayeredWindow();
        }
        else
        {
            RenderLayered();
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

        _brandFont = new Font(brand, 16.5f * scale, brandStyle, GraphicsUnit.Pixel);
        _subtitleFont = new Font(body, 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        _statusFont = new Font(body, 11f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        _headlineFont = new Font(body, 18.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        _detailFont = new Font(body, 13f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        _footerFont = new Font(body, 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
    }

    private void DisposeFonts()
    {
        _brandFont?.Dispose();
        _subtitleFont?.Dispose();
        _statusFont?.Dispose();
        _headlineFont?.Dispose();
        _detailFont?.Dispose();
        _footerFont?.Dispose();
        _brandFont = null;
        _subtitleFont = null;
        _statusFont = null;
        _headlineFont = null;
        _detailFont = null;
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
            Log.Warn("Unable to load startup feedback artwork: " + ex.Message);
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
            Log.Error("Unable to render startup feedback frame: " + ex);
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
        _roundedMask = BuildRoundedMask(_cardWidthPx, _cardHeightPx, CardRadiusDip * _scale);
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
        RenderContent(g);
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
            // UpdateLayeredWindow can drop the topmost z-order bit; restore it
            // without activating the card so the status never hides behind
            // another window while the DSH window is still being created.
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

    private void RenderContent(Graphics g)
    {
        PaintBackground(g);
        PaintHeader(g);
        PaintStatus(g);
        PaintFooter(g);
    }

    private void PaintBackground(Graphics g)
    {
        var bounds = new RectangleF(0, 0, _cardWidthPx, _cardHeightPx);
        using (var path = TrayMenuIcons.RoundedRectangle(bounds, CardRadiusDip * _scale))
        using (var brush = new LinearGradientBrush(
                   bounds, _palette.BackgroundTop, _palette.BackgroundBottom, LinearGradientMode.Vertical))
        {
            g.FillPath(brush, path);
        }
        var inset = Math.Max(0.5f, 0.5f * _scale);
        var borderRect = RectangleF.Inflate(bounds, -inset, -inset);
        using var borderPath = TrayMenuIcons.RoundedRectangle(
            borderRect, Math.Max(1f, CardRadiusDip * _scale - inset));
        using var borderPen = new Pen(_palette.Border, Math.Max(1f, _scale));
        g.DrawPath(borderPen, borderPath);
    }

    private void PaintHeader(Graphics g)
    {
        var artworkRect = new RectangleF(PaddingDip, HeaderTopDip, HeaderHeightDip, HeaderHeightDip);
        if (_brandArtwork != null)
        {
            g.DrawImage(_brandArtwork, ToPx(artworkRect));
        }

        var statusColors = _palette.GetStatusColors(_failed ? ServiceState.Error : ServiceState.Preparing);
        var statusText = _failed ? "启动失败" : "启动中";
        var statusTextWidthDip = MeasureText(g, statusText, _statusFont!).Width / _scale;
        const float dotDiameter = 6.4f;
        const float dotGap = 6f;
        var contentWidth = dotDiameter + dotGap + statusTextWidthDip;
        var pillWidth = Math.Max(68f, contentWidth + 22f);
        var pillRect = new RectangleF(
            CardWidthDip - PaddingDip - pillWidth,
            HeaderTopDip + (HeaderHeightDip - PillHeightDip) / 2f,
            pillWidth,
            PillHeightDip);
        FillRounded(g, pillRect, PillHeightDip / 2f, statusColors.Background);

        var contentLeft = pillRect.X + (pillRect.Width - contentWidth) / 2f;
        var dotRect = new RectangleF(
            contentLeft,
            pillRect.Y + (PillHeightDip - dotDiameter) / 2f,
            dotDiameter,
            dotDiameter);
        using (var dotBrush = new SolidBrush(statusColors.Dot))
        {
            g.FillEllipse(dotBrush, ToPx(dotRect));
        }
        var statusRect = new RectangleF(
            contentLeft + dotDiameter + dotGap,
            pillRect.Y,
            statusTextWidthDip + 8f,
            PillHeightDip);
        DrawText(g, statusText, _statusFont!, statusColors.Foreground, statusRect,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

        var textWidth = Math.Max(40f, pillRect.X - 10f - HeaderTextLeftDip);
        var titleRect = new RectangleF(HeaderTextLeftDip, HeaderTopDip - 1f, textWidth, 25f);
        var subtitleRect = new RectangleF(HeaderTextLeftDip, HeaderTopDip + 23f, textWidth, 20f);
        DrawText(g, "DeepSeek Harness", _brandFont!, _palette.TextPrimary, titleRect,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        DrawText(g, "WSL 桌面启动器", _subtitleFont!, _palette.TextSecondary, subtitleRect,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }

    private void PaintStatus(Graphics g)
    {
        var spinnerRect = new RectangleF(PaddingDip, HeadlineTopDip - 1f, 34f, 34f);
        if (_failed)
        {
            PaintErrorGlyph(g, spinnerRect);
        }
        else
        {
            PaintSpinner(g, spinnerRect);
        }

        var textLeft = HeaderTextLeftDip;
        var textWidth = CardWidthDip - PaddingDip - textLeft;
        var headline = _failed ? ErrorHeadline : _headline;
        DrawText(
            g,
            headline,
            _headlineFont!,
            _palette.TextPrimary,
            new RectangleF(textLeft, HeadlineTopDip, textWidth, HeadlineHeightDip),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

        if (_failed)
        {
            DrawWrappedText(
                g,
                _detail,
                _detailFont!,
                _palette.TextSecondary,
                new RectangleF(textLeft, DetailTopDip - 1f, textWidth, DetailHeightDip));
        }
        else
        {
            DrawText(
                g,
                _detail,
                _detailFont!,
                _palette.TextSecondary,
                new RectangleF(textLeft, DetailTopDip, textWidth, 22f),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    private void PaintSpinner(Graphics g, RectangleF rectDip)
    {
        var rect = ToPx(rectDip);
        var centerX = rect.X + rect.Width / 2f;
        var centerY = rect.Y + rect.Height / 2f;
        var radius = rect.Width / 2f - 2.6f * _scale;
        var ringRect = new RectangleF(centerX - radius, centerY - radius, radius * 2f, radius * 2f);
        var stroke = 3.2f * _scale;
        using (var ringPen = new Pen(Color.FromArgb(48, _palette.Accent), stroke))
        {
            g.DrawEllipse(ringPen, ringRect);
        }
        using var arcPen = new Pen(_palette.Accent, stroke)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        g.DrawArc(arcPen, ringRect, _angle, 96f);
    }

    private void PaintErrorGlyph(Graphics g, RectangleF rectDip)
    {
        var colors = _palette.GetStatusColors(ServiceState.Error);
        var rect = ToPx(rectDip);
        using (var background = new SolidBrush(colors.Background))
        {
            g.FillEllipse(background, rect);
        }
        var centerX = rect.X + rect.Width / 2f;
        var centerY = rect.Y + rect.Height / 2f;
        using var pen = new Pen(colors.Foreground, 2.8f * _scale)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        g.DrawLine(pen, centerX, centerY - 8f * _scale, centerX, centerY + 2.5f * _scale);
        using var dotBrush = new SolidBrush(colors.Foreground);
        var dot = 3.2f * _scale;
        g.FillEllipse(dotBrush, centerX - dot / 2f, centerY + 7.2f * _scale, dot, dot);
    }

    private void PaintFooter(Graphics g)
    {
        var rect = new RectangleF(
            PaddingDip,
            FooterTopDip,
            CardWidthDip - PaddingDip * 2f,
            FooterHeightDip);
        var background = _failed ? _palette.DangerBackground : _palette.SecondaryBackground;
        var border = _failed ? _palette.DangerBorder : _palette.SecondaryBorder;
        var foreground = _failed ? _palette.DangerText : _palette.TextSecondary;
        FillRounded(g, rect, 10f, background);
        StrokeRounded(g, rect, 10f, border, 1f);
        DrawText(
            g,
            _failed ? ErrorFooter : WorkingFooter,
            _footerFont!,
            foreground,
            new RectangleF(rect.X + 13f, rect.Y, rect.Width - 26f, rect.Height),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }

    private RectangleF ToPx(RectangleF rectDip) =>
        new(rectDip.X * _scale, rectDip.Y * _scale, rectDip.Width * _scale, rectDip.Height * _scale);

    private void FillRounded(Graphics g, RectangleF rectDip, float radiusDip, Color color)
    {
        using var path = TrayMenuIcons.RoundedRectangle(ToPx(rectDip), radiusDip * _scale);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    private void StrokeRounded(Graphics g, RectangleF rectDip, float radiusDip, Color color, float widthDip)
    {
        var rect = ToPx(rectDip);
        var inset = widthDip * _scale / 2f;
        var strokeRect = RectangleF.Inflate(rect, -inset, -inset);
        using var path = TrayMenuIcons.RoundedRectangle(strokeRect, Math.Max(0f, radiusDip * _scale - inset));
        using var pen = new Pen(color, Math.Max(1f, widthDip * _scale));
        g.DrawPath(pen, path);
    }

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

    private static Size MeasureText(Graphics g, string text, Font font)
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
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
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

    private void DrawWrappedText(Graphics g, string text, Font font, Color color, RectangleF rectDip)
    {
        var rect = ToPx(rectDip);
        var previousHint = g.TextRenderingHint;
        var previousCompositing = g.CompositingQuality;
        try
        {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.CompositingQuality = CompositingQuality.HighQuality;
            using var format = new StringFormat(StringFormat.GenericTypographic)
            {
                FormatFlags = StringFormatFlags.LineLimit,
                Trimming = StringTrimming.EllipsisCharacter,
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Near,
            };
            using var brush = new SolidBrush(color);
            g.DrawString(text, font, brush, rect, format);
        }
        finally
        {
            g.TextRenderingHint = previousHint;
            g.CompositingQuality = previousCompositing;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && _failed)
        {
            Dismiss();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape && _failed)
        {
            Dismiss();
            e.Handled = true;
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
            _animationTimer.Stop();
            _dismissTimer.Stop();
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // The visible surface is supplied atomically through UpdateLayeredWindow.
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // Do not paint through GDI here; WM_PAINT would update the old window
        // surface independently from the layered bitmap.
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
                new RectangleF(pad, pad + offsetY, cardWidth, cardHeight), CardRadiusDip * scale);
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

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animationTimer.Stop();
            _animationTimer.Dispose();
            _dismissTimer.Stop();
            _dismissTimer.Dispose();
            DisposeLayerResources();
            DisposeFonts();
            _brandArtwork?.Dispose();
            _brandArtwork = null;
        }
        base.Dispose(disposing);
    }
}
