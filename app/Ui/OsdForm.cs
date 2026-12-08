using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Interop;
using Nitrous.Managers;

namespace Nitrous.Ui;

/// <summary>
/// Forged-metal OSD rendered through a layered window (<c>UpdateLayeredWindow</c>) so the
/// background can stay translucent (denser on the left, fading out to the right) while the
/// icon, divider, borders and text are always fully opaque. Runs its own UI-thread timers.
/// </summary>
public partial class OsdForm : Form
{
    private enum OsdContentKind
    {
        Profile,
        CapsLock,
        NumLock
    }

    private readonly record struct OsdPayload(
        OsdContentKind ContentKind,
        PowerProfile Profile,
        string Text,
        Color Accent,
        bool UseCompactWidth,
        bool IsDimmedText)
    {
        public int BaseMinWidth => UseCompactWidth ? OsdLayoutHelper.BaseCompactMinWidth : OsdLayoutHelper.BaseMinWidth;

        public static OsdPayload ForProfile(string profileName, PowerProfile profile)
        {
            string text = StripModeSuffix(profileName).ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(text))
            {
                text = profile.ToString().ToUpperInvariant();
            }

            return new OsdPayload(
                OsdContentKind.Profile,
                profile,
                text,
                OsdThemeHelper.GetAccent(profile),
                UseCompactWidth: false,
                IsDimmedText: false);
        }

        public static OsdPayload ForLockKey(LockKeyKind key, bool isOn) => new(
            key == LockKeyKind.CapsLock ? OsdContentKind.CapsLock : OsdContentKind.NumLock,
            PowerProfile.Balanced,
            key == LockKeyKind.CapsLock ? "CAPSLOCK" : "NUMLOCK",
            OsdThemeHelper.GetLockKeyAccent(key, isOn),
            UseCompactWidth: true,
            IsDimmedText: !isOn);
    }

    private readonly System.Windows.Forms.Timer _fadeTimer;
    private readonly System.Windows.Forms.Timer _holdTimer;
    private OsdPayload _payload = OsdPayload.ForProfile("BALANCED", PowerProfile.Balanced);

    // Steady-state layer alpha; only the fade-out animation lowers it.
    private byte _fadeAlpha = 255;
    private bool _layerDirty = true;

    internal int SceneRenderCountForTesting { get; private set; }

    private readonly Font _titleFont;
    private readonly Font _subtitleFont;
    private readonly SolidBrush _titleBrush;
    private readonly SolidBrush _subtitleBrush;
    private readonly SolidBrush _dimTitleBrush;
    private readonly SolidBrush _dimSubtitleBrush;
    private readonly SolidBrush _shadowBrush;
    private readonly Pen _outerBorderPen;
    private readonly Pen _innerBorderPen;
    private readonly StringFormat _textFormat;
    private GraphicsPath? _borderPath;
    private GraphicsPath? _innerBorderPath;
    private Bitmap? _layerBitmap;

    // Rebuilt from the monitor DPI once the handle exists (DeviceDpi reads 96 before that).
    private OsdLayout _layout = OsdLayoutHelper.Compute(1.0);

    protected override bool ShowWithoutActivation => true;

    public OsdForm()
    {
        this.SetStyle(ControlStyles.AllPaintingInWmPaint |
                      ControlStyles.UserPaint |
                      ControlStyles.OptimizedDoubleBuffer |
                      ControlStyles.ResizeRedraw, true);
        this.DoubleBuffered = true;

        this.FormBorderStyle = FormBorderStyle.None;
        this.BackColor = OsdThemeHelper.Surface;
        this.TopMost = true;
        this.ShowInTaskbar = false;
        this.StartPosition = FormStartPosition.Manual;

        // Nitrous type: JetBrains Mono stack for the profile name, Inter stack for the eyebrow.
        string titleFamily = _cachedTitleFontFamily ??=
            ResolveFontFamily(["JetBrains Mono", "Cascadia Mono", "Cascadia Code", "Consolas"], FontFamily.GenericMonospace.Name);
        string subtitleFamily = _cachedSubtitleFontFamily ??=
            ResolveFontFamily(["Inter", "Segoe UI Variable Text", "Segoe UI"], FontFamily.GenericSansSerif.Name);

        _titleFont = new Font(titleFamily, 20, FontStyle.Bold);
        _subtitleFont = new Font(subtitleFamily, 9, FontStyle.Bold);
        _titleBrush = new SolidBrush(OsdThemeHelper.TitleText);
        _subtitleBrush = new SolidBrush(OsdThemeHelper.SubtitleText);
        _dimTitleBrush = new SolidBrush(OsdThemeHelper.LockOffTitleText);
        _dimSubtitleBrush = new SolidBrush(OsdThemeHelper.LockOffSubtitleText);
        _shadowBrush = new SolidBrush(Color.Black);
        _outerBorderPen = new Pen(OsdThemeHelper.OuterBorder, 1);
        _innerBorderPen = new Pen(OsdThemeHelper.InnerBorder, 1);
        _textFormat = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Near,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };

        _fadeTimer = new System.Windows.Forms.Timer { Interval = 30 };
        _fadeTimer.Tick += FadeTimer_Tick;

        _holdTimer = new System.Windows.Forms.Timer { Interval = 1500 };
        _holdTimer.Tick += (_, _) =>
        {
            _holdTimer.Stop();
            _fadeTimer.Start();
        };
    }

    public PowerProfile ActiveProfile => _payload.Profile;
    public string ProfileText => _payload.Text;

    public void ShowProfile(string profileName, Color color, PowerProfile profile)
    {
        if (this.IsDisposed) return;

        if (this.InvokeRequired)
        {
            try
            {
                this.BeginInvoke(new Action(() => ShowProfile(profileName, color, profile)));
            }
            catch (Exception ex)
            {
                if (LogManager.IsDebugEnabled)
                {
                    LogManager.Debug($"OSD marshal failed: {ex.Message}", "OSD");
                }
            }

            return;
        }

        PresentOsd(OsdPayload.ForProfile(profileName, profile));
    }

    public void ShowLockKey(LockKeyKind key, bool isOn)
    {
        if (this.IsDisposed) return;

        if (this.InvokeRequired)
        {
            try
            {
                this.BeginInvoke(new Action(() => ShowLockKey(key, isOn)));
            }
            catch (Exception ex)
            {
                if (LogManager.IsDebugEnabled)
                {
                    LogManager.Debug($"OSD lock-key marshal failed: {ex.Message}", "OSD");
                }
            }

            return;
        }

        PresentOsd(OsdPayload.ForLockKey(key, isOn));
    }

    private void PresentOsd(OsdPayload payload)
    {
        _payload = payload;
        _fadeAlpha = 255;
        _layerDirty = true;

        if (this.IsHandleCreated)
        {
            ApplyLayout();
        }

        this.Show();
        PushLayered();

        _fadeTimer.Stop();
        _holdTimer.Stop();
        _holdTimer.Start();
    }

    private static string StripModeSuffix(string name)
    {
        const string suffix = " MODE";
        if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return name[..^suffix.Length];
        }

        return name;
    }

    private void FadeTimer_Tick(object? sender, EventArgs e)
    {
        _fadeAlpha = (byte)Math.Max(0, _fadeAlpha - 17);
        if (_fadeAlpha == 0)
        {
            _fadeTimer.Stop();
            this.Hide();
            return;
        }

        PushLayered();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _holdTimer.Stop();
            _fadeTimer.Stop();
            _holdTimer.Dispose();
            _fadeTimer.Dispose();

            _titleFont.Dispose();
            _subtitleFont.Dispose();
            _titleBrush.Dispose();
            _subtitleBrush.Dispose();
            _dimTitleBrush.Dispose();
            _dimSubtitleBrush.Dispose();
            _shadowBrush.Dispose();
            _outerBorderPen.Dispose();
            _innerBorderPen.Dispose();
            _textFormat.Dispose();
            _borderPath?.Dispose();
            _innerBorderPath?.Dispose();
            _layerBitmap?.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyLayout();
    }

    /// <summary>
    /// Sizes and positions the overlay for the current monitor DPI. Runs on handle creation because
    /// DeviceDpi reads 96 until then; the OSD is a fixed-size popup, so no live DPI re-layout.
    /// Width follows the measured two-line text, clamped to the 250-600px range.
    /// </summary>
    private void ApplyLayout()
    {
        double scale = this.DeviceDpi / 96.0;

        int contentWidth = 0;
        using (var g = this.CreateGraphics())
        {
            contentWidth = MeasureContentWidth(g);
        }

        _layout = OsdLayoutHelper.Compute(scale, contentWidth, _payload.BaseMinWidth);
        this.Size = _layout.FormSize;

        var screen = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        this.Location = OsdLayoutHelper.ComputePosition(_layout.FormSize, screen, _layout.BottomMargin);

        _borderPath?.Dispose();
        _borderPath = CreateForgedPath(
            new RectangleF(0.5f, 0.5f, this.Width - 1, this.Height - 1),
            _layout.Chamfer);

        _innerBorderPath?.Dispose();
        _innerBorderPath = CreateForgedPath(
            new RectangleF(2.5f, 2.5f, this.Width - 5, this.Height - 5),
            Math.Max(0, _layout.Chamfer - 2));

        _layerBitmap?.Dispose();
        _layerBitmap = null;
        _layerDirty = true;
    }

    /// <summary>
    /// Renders one OSD frame off-screen at the given DPI scale for rendering tests.
    /// Never shows the form, starts timers, or touches the layered window.
    /// Caller owns the returned bitmap.
    /// </summary>
    internal Bitmap RenderFrameForTesting(double scale, PowerProfile profile)
    {
        return RenderFrameCoreForTesting(scale, OsdPayload.ForProfile(profile.ToString(), profile));
    }

    internal Bitmap RenderLockKeyFrameForTesting(double scale, LockKeyKind key, bool isOn)
    {
        return RenderFrameCoreForTesting(scale, OsdPayload.ForLockKey(key, isOn));
    }

    private Bitmap RenderFrameCoreForTesting(double scale, OsdPayload payload)
    {
        _payload = payload;

        float dpi = (float)(96.0 * Math.Clamp(scale, OsdLayoutHelper.MinScale, OsdLayoutHelper.MaxScale));
        int contentWidth;
        using (var measureBitmap = new Bitmap(1, 1, PixelFormat.Format32bppPArgb))
        {
            measureBitmap.SetResolution(dpi, dpi);
            using var measureGraphics = Graphics.FromImage(measureBitmap);
            contentWidth = MeasureContentWidth(measureGraphics);
        }

        _layout = OsdLayoutHelper.Compute(scale, contentWidth, payload.BaseMinWidth);
        this.Size = _layout.FormSize;

        _borderPath?.Dispose();
        _borderPath = CreateForgedPath(
            new RectangleF(0.5f, 0.5f, this.Width - 1, this.Height - 1),
            _layout.Chamfer);

        _innerBorderPath?.Dispose();
        _innerBorderPath = CreateForgedPath(
            new RectangleF(2.5f, 2.5f, this.Width - 5, this.Height - 5),
            Math.Max(0, _layout.Chamfer - 2));

        var bitmap = new Bitmap(this.Width, this.Height, PixelFormat.Format32bppPArgb);
        bitmap.SetResolution(dpi, dpi);
        using (var g = Graphics.FromImage(bitmap))
        {
            DrawScene(g, bitmap.Width, bitmap.Height);
        }

        return bitmap;
    }

    private int MeasureContentWidth(Graphics g)
    {
        float subtitle = g.MeasureString("NITROUS", _subtitleFont, PointF.Empty, _textFormat).Width;
        float title = g.MeasureString(_payload.Text, _titleFont, PointF.Empty, _textFormat).Width;
        return (int)Math.Ceiling(Math.Max(subtitle, title));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // Layered windows ignore screen-DC painting; push the pre-rendered bitmap instead.
        PushLayered();
    }

    private void EnsureLayerBitmap()
    {
        if (_layerBitmap == null || _layerBitmap.Width != this.Width || _layerBitmap.Height != this.Height)
        {
            _layerBitmap?.Dispose();
            // PArgb: UpdateLayeredWindow expects premultiplied alpha; plain Argb lets
            // dark RGB leak through low-alpha pixels and the faded side looks dark.
            _layerBitmap = new Bitmap(this.Width, this.Height, PixelFormat.Format32bppPArgb);
            _layerDirty = true;
        }
    }

    internal void PushFadeStepForTesting(byte alpha)
    {
        _fadeAlpha = alpha;
        PushLayered();
    }

    private void PushLayered()
    {
        if (this.IsDisposed || !this.IsHandleCreated) return;
        if (this.Width <= 0 || this.Height <= 0) return;

        EnsureLayerBitmap();
        if (_layerDirty)
        {
            RenderScene();
            _layerDirty = false;
        }

        var topLeft = new User32.POINT { X = this.Left, Y = this.Top };
        var size = new User32.SIZE { cx = this.Width, cy = this.Height };
        var src = new User32.POINT { X = 0, Y = 0 };
        var blend = new User32.BLENDFUNCTION
        {
            BlendOp = User32.AC_SRC_OVER,
            BlendFlags = 0,
            SourceConstantAlpha = _fadeAlpha,
            AlphaFormat = User32.AC_SRC_ALPHA
        };

        IntPtr screenDc = User32.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;

        try
        {
            IntPtr memDc = User32.CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) return;

            try
            {
                IntPtr hBitmap = _layerBitmap!.GetHbitmap(Color.FromArgb(0));
                try
                {
                    IntPtr oldBitmap = User32.SelectObject(memDc, hBitmap);
                    try
                    {
                        if (!User32.UpdateLayeredWindow(this.Handle, screenDc, ref topLeft, ref size, memDc, ref src, 0, ref blend, User32.ULW_ALPHA))
                        {
                            if (LogManager.IsDebugEnabled)
                            {
                                LogManager.Debug($"OSD layer push failed: {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}", "OSD");
                            }
                        }
                    }
                    finally
                    {
                        User32.SelectObject(memDc, oldBitmap);
                    }
                }
                finally
                {
                    User32.DeleteObject(hBitmap);
                }
            }
            finally
            {
                User32.DeleteDC(memDc);
            }
        }
        finally
        {
            User32.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | User32.WS_EX_LAYERED; // WS_EX_NOACTIVATE | WS_EX_LAYERED
            return cp;
        }
    }
}
