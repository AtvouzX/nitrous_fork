using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Interop;

namespace Nitrous.Ui;

public partial class OsdForm
{
    private void RenderScene()
    {
        SceneRenderCountForTesting++;
        using var g = Graphics.FromImage(_layerBitmap!);
        DrawScene(g, this.Width, this.Height);
    }

    private void DrawScene(Graphics g, int width, int height)
    {
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // ClearType needs an opaque backdrop; anti-aliasing blends correctly over alpha.
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;

        var client = new RectangleF(0, 0, width, height);
        using var bodyPath = CreateForgedPath(client, _layout.Chamfer);

        // 1. Forged-metal base: dark fill densest on the left, falling off to the
        // right. All lightness (sheen, glow) sits on the right so the left keeps
        // its density and the icon side never looks washed out.
        using (var backdrop = new LinearGradientBrush(
            new PointF(0, 0), new PointF(width, 0),
            Color.FromArgb(235, 20, 20, 22),
            Color.FromArgb(30, 20, 20, 22)))
        {
            g.FillPath(backdrop, bodyPath);
        }

        using (var sheen = new LinearGradientBrush(
            new PointF(0, 0), new PointF(width, 0),
            Color.FromArgb(0, 180, 180, 190),
            Color.FromArgb(24, 180, 180, 190)))
        {
            g.FillPath(sheen, bodyPath);
        }

        using (var glowPath = CreateForgedPath(client, _layout.Chamfer))
        using (var glow = new PathGradientBrush(glowPath))
        {
            glow.CenterPoint = new PointF(width * 0.8f, height * 0.85f);
            glow.CenterColor = Color.FromArgb(18, 150, 150, 160);
            glow.SurroundColors = [Color.FromArgb(0, 150, 150, 160)];
            g.FillPath(glow, bodyPath);
        }

        // 2. Double border tracing the clipped silhouette (fully opaque)
        if (_borderPath != null)
        {
            g.DrawPath(_outerBorderPen, _borderPath);
        }

        if (_innerBorderPath != null)
        {
            g.DrawPath(_innerBorderPen, _innerBorderPath);
        }

        // 3. Corner accents fading in toward the top-right and bottom-left cuts
        DrawCornerAccents(g, width, height);

        // 4. Divider, per-profile or lock-key icon, two-line text (all fully opaque)
        DrawDivider(g);
        switch (_payload.ContentKind)
        {
            case OsdContentKind.CapsLock:
                DrawCapsLockIcon(g, _layout.IconBounds, _payload.Accent);
                break;
            case OsdContentKind.NumLock:
                DrawNumLockIcon(g, _layout.IconBounds, _payload.Accent);
                break;
            default:
                DrawProfileIcon(g, _layout.IconBounds, _payload.Accent, _payload.Profile);
                break;
        }
        DrawText(g);
    }

    private void DrawCornerAccents(Graphics g, int width, int height)
    {
        float c = _layout.Chamfer;
        float run = _layout.CornerAccentRun;
        float drop = _layout.CornerAccentDrop;
        float inset = 2.5f;
        float w = 4f;
        Color accent = _payload.Accent;

        // Top-right: top edge into the slant into the right edge
        using (var trBrush = new LinearGradientBrush(
            new PointF(width - c - run, 0), new PointF(width, 0),
            Color.FromArgb(51, accent), accent))
        using (var trPen = new Pen(trBrush, w)
        {
            LineJoin = LineJoin.Round,
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        })
        {
            g.DrawLines(trPen,
            [
                new PointF(width - c - run, inset),
                new PointF(width - c, inset),
                new PointF(width - inset, c),
                new PointF(width - inset, c + drop)
            ]);
        }

        // Bottom-left: mirror of the above
        using (var blBrush = new LinearGradientBrush(
            new PointF(0, height), new PointF(c + run, height),
            Color.FromArgb(51, accent), accent))
        using (var blPen = new Pen(blBrush, w)
        {
            LineJoin = LineJoin.Round,
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        })
        {
            g.DrawLines(blPen,
            [
                new PointF(inset, height - c - drop),
                new PointF(inset, height - c),
                new PointF(c, height - inset),
                new PointF(c + run, height - inset)
            ]);
        }
    }

    private void DrawDivider(Graphics g)
    {
        var r = _layout.DividerRect;
        if (r.Width <= 0 || r.Height <= 0) return;

        using var brush = new LinearGradientBrush(
            new PointF(0, r.Top), new PointF(0, r.Bottom),
            Color.FromArgb(0, 255, 255, 255),
            Color.FromArgb(0, 255, 255, 255));
        var blend = new ColorBlend
        {
            Positions = [0f, 0.2f, 0.8f, 1f],
            Colors =
            [
                Color.FromArgb(0, 255, 255, 255),
                Color.FromArgb(230, 255, 255, 255),
                Color.FromArgb(230, 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255)
            ]
        };
        brush.InterpolationColors = blend;
        g.FillRectangle(brush, r);
    }

    private void DrawText(Graphics g)
    {
        var r = _layout.TextRect;
        if (r.Width <= 0) return;

        float subHeight = _subtitleFont.GetHeight(g);
        float titleHeight = _titleFont.GetHeight(g);
        float total = subHeight + _layout.ContentGap + titleHeight;
        float y = (this.Height - total) / 2f;

        var subRect = new RectangleF(r.X, y, r.Width, subHeight);
        var titleRect = new RectangleF(r.X, y + subHeight + _layout.ContentGap, r.Width, titleHeight);
        var subShadow = subRect; subShadow.Offset(1, 1);
        var titleShadow = titleRect; titleShadow.Offset(1, 1);

        var subBrush = _payload.IsDimmedText ? _dimSubtitleBrush : _subtitleBrush;
        var titleBrush = _payload.IsDimmedText ? _dimTitleBrush : _titleBrush;

        g.DrawString("NITROUS", _subtitleFont, _shadowBrush, subShadow, _textFormat);
        g.DrawString("NITROUS", _subtitleFont, subBrush, subRect, _textFormat);
        g.DrawString(_payload.Text, _titleFont, _shadowBrush, titleShadow, _textFormat);
        g.DrawString(_payload.Text, _titleFont, titleBrush, titleRect, _textFormat);
    }

    // Builds the 8-point forged path (all four corners cut) from the reference clip-path.
    private static GraphicsPath CreateForgedPath(RectangleF rect, float chamfer)
    {
        var path = new GraphicsPath();
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return path;
        }

        float c = Math.Clamp(chamfer, 0f, Math.Min(rect.Width, rect.Height) / 2f);
        path.AddPolygon(
        [
            new PointF(rect.Left + c, rect.Top),
            new PointF(rect.Right - c, rect.Top),
            new PointF(rect.Right, rect.Top + c),
            new PointF(rect.Right, rect.Bottom - c),
            new PointF(rect.Right - c, rect.Bottom),
            new PointF(rect.Left + c, rect.Bottom),
            new PointF(rect.Left, rect.Bottom - c),
            new PointF(rect.Left, rect.Top + c)
        ]);

        return path;
    }

    private static string? _cachedTitleFontFamily;
    private static string? _cachedSubtitleFontFamily;

    internal static string ResolveFontFamily(
        string[] candidates,
        string fallback,
        Func<string, bool>? isInstalled = null)
    {
        var probe = isInstalled ?? IsFontInstalledGdi;

        foreach (var name in candidates)
        {
            if (!string.IsNullOrWhiteSpace(name) && probe(name))
            {
                return name;
            }
        }

        return fallback;
    }

    private static bool IsFontInstalledGdi(string faceName)
    {
        if (string.IsNullOrWhiteSpace(faceName) || faceName.Length >= 32) return false;

        IntPtr hdc = User32.GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero) return false;

        try
        {
            bool found = false;
            var lf = new User32.LOGFONTW
            {
                lfCharSet = User32.DEFAULT_CHARSET,
                lfFaceName = faceName
            };

            User32.EnumFontFamExProc callback = (IntPtr _, IntPtr _, uint _, IntPtr _) =>
            {
                found = true;
                return 0; // Stop at first matching font face
            };

            User32.EnumFontFamiliesExW(hdc, ref lf, callback, IntPtr.Zero, 0);
            GC.KeepAlive(callback);
            return found;
        }
        finally
        {
            User32.ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    private static void DrawProfileIcon(Graphics g, Rectangle bounds, Color color, PowerProfile profile)
    {
        switch (profile)
        {
            case PowerProfile.Eco:
                DrawLeafIcon(g, bounds, color);
                break;
            case PowerProfile.Quiet:
                DrawMoonIcon(g, bounds, color);
                break;
            case PowerProfile.Balanced:
                DrawBalancedIcon(g, bounds, color);
                break;
            case PowerProfile.Performance:
                DrawBoltIcon(g, bounds, color);
                break;
            case PowerProfile.Turbo:
                DrawFlameIcon(g, bounds, color);
                break;
            default:
                DrawBalancedIcon(g, bounds, color);
                break;
        }
    }

    private static void DrawLeafIcon(Graphics g, Rectangle bounds, Color color)
    {
        float x = bounds.X;
        float y = bounds.Y;
        float w = bounds.Width;
        float h = bounds.Height;

        var basePoint = new PointF(x + 0.30f * w, y + 0.85f * h);
        var tip = new PointF(x + 0.75f * w, y + 0.15f * h);

        using var path = new GraphicsPath();
        path.StartFigure();
        path.AddBezier(
            basePoint,
            new PointF(x + 0.20f * w, y + 0.35f * h),
            new PointF(x + 0.50f * w, y + 0.10f * h),
            tip);
        path.AddBezier(
            tip,
            new PointF(x + 0.85f * w, y + 0.60f * h),
            new PointF(x + 0.55f * w, y + 0.88f * h),
            basePoint);
        path.CloseFigure();

        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);

        using var pen = new Pen(OsdThemeHelper.Surface, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(pen, basePoint.X, basePoint.Y, tip.X - 0.15f * w, tip.Y + 0.15f * h);
    }

    private static void DrawMoonIcon(Graphics g, Rectangle bounds, Color color)
    {
        float s = Math.Min(bounds.Width, bounds.Height);
        float x = bounds.X + (bounds.Width - s) / 2f;
        float y = bounds.Y + (bounds.Height - s) / 2f;

        using var outer = new GraphicsPath();
        outer.AddEllipse(x, y, s, s);
        using var region = new Region(outer);
        using var inner = new GraphicsPath();
        inner.AddEllipse(x + s * 0.30f, y - s * 0.10f, s * 0.78f, s * 0.78f);
        region.Exclude(inner);

        using var brush = new SolidBrush(color);
        g.FillRegion(brush, region);
    }

    private static void DrawBalancedIcon(Graphics g, Rectangle bounds, Color color)
    {
        float cx = bounds.X + bounds.Width / 2f;
        float cy = bounds.Y + bounds.Height / 2f;
        float half = Math.Min(bounds.Width, bounds.Height) / 2f - 3f;

        using var pen = new Pen(color, 3f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawPolygon(pen,
        [
            new PointF(cx, cy - half),
            new PointF(cx + half, cy),
            new PointF(cx, cy + half),
            new PointF(cx - half, cy)
        ]);
        g.DrawLine(pen, cx, cy - half, cx, cy + half);
        g.DrawLine(pen, cx - half, cy, cx + half, cy);

        using var brush = new SolidBrush(color);
        float d = Math.Max(5f, half * 0.45f);
        g.FillEllipse(brush, cx - d / 2f, cy - d / 2f, d, d);
    }

    private static void DrawBoltIcon(Graphics g, Rectangle bounds, Color color)
    {
        // Unit coords mirror the reference bolt (24x24 viewBox)
        ReadOnlySpan<(float U, float V)> units = [(13, 2), (3, 14), (12, 14), (11, 22), (21, 10), (12, 10)];
        var pts = new PointF[units.Length];
        for (int i = 0; i < units.Length; i++)
        {
            pts[i] = new PointF(
                bounds.X + (units[i].U / 24f) * bounds.Width,
                bounds.Y + (units[i].V / 24f) * bounds.Height);
        }

        using var brush = new SolidBrush(color);
        g.FillPolygon(brush, pts);
    }

    private static void DrawFlameIcon(Graphics g, Rectangle bounds, Color color)
    {
        float x = bounds.X;
        float y = bounds.Y;
        float w = bounds.Width;
        float h = bounds.Height;

        var basePoint = new PointF(x + 0.50f * w, y + 0.94f * h);
        var tip = new PointF(x + 0.60f * w, y + 0.04f * h);

        using var path = new GraphicsPath();
        path.StartFigure();
        path.AddBezier(basePoint,
            new PointF(x + 0.10f * w, y + 0.70f * h),
            new PointF(x + 0.25f * w, y + 0.55f * h),
            new PointF(x + 0.34f * w, y + 0.38f * h));
        path.AddBezier(path.GetLastPoint(),
            new PointF(x + 0.40f * w, y + 0.25f * h),
            new PointF(x + 0.52f * w, y + 0.16f * h),
            tip);
        path.AddBezier(path.GetLastPoint(),
            new PointF(x + 0.72f * w, y + 0.30f * h),
            new PointF(x + 0.86f * w, y + 0.52f * h),
            new PointF(x + 0.80f * w, y + 0.74f * h));
        path.AddBezier(path.GetLastPoint(),
            new PointF(x + 0.76f * w, y + 0.88f * h),
            new PointF(x + 0.64f * w, y + 0.94f * h),
            basePoint);
        path.CloseFigure();

        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    private static void DrawCapsLockIcon(Graphics g, Rectangle bounds, Color color)
    {
        // 24x24 viewBox matching reference HTML SVG
        ReadOnlySpan<(float U, float V)> arrowUnits =
        [
            (12f, 2.6f),
            (18.9f, 9.5f),
            (14.7f, 9.5f),
            (14.7f, 13.4f),
            (9.3f, 13.4f),
            (9.3f, 9.5f),
            (5.1f, 9.5f)
        ];

        var pts = new PointF[arrowUnits.Length];
        for (int i = 0; i < arrowUnits.Length; i++)
        {
            pts[i] = new PointF(
                bounds.X + (arrowUnits[i].U / 24f) * bounds.Width,
                bounds.Y + (arrowUnits[i].V / 24f) * bounds.Height);
        }

        using var brush = new SolidBrush(color);
        g.FillPolygon(brush, pts);

        var barRect = new RectangleF(
            bounds.X + (5f / 24f) * bounds.Width,
            bounds.Y + (16.1f / 24f) * bounds.Height,
            (14f / 24f) * bounds.Width,
            (3.6f / 24f) * bounds.Height);
        float rx = (1.8f / 24f) * Math.Min(bounds.Width, bounds.Height);

        using var barPath = new GraphicsPath();
        AddRoundedRect(barPath, barRect, rx);
        g.FillPath(brush, barPath);
    }

    private static void DrawNumLockIcon(Graphics g, Rectangle bounds, Color color)
    {
        // 3x3 rounded-square grid (24x24 viewBox)
        ReadOnlySpan<float> coords = [3.4f, 9.65f, 15.9f];
        float w = (4.7f / 24f) * bounds.Width;
        float h = (4.7f / 24f) * bounds.Height;
        float rx = (1.1f / 24f) * Math.Min(bounds.Width, bounds.Height);

        using var brush = new SolidBrush(color);
        using var path = new GraphicsPath();

        foreach (float u in coords)
        {
            foreach (float v in coords)
            {
                var cell = new RectangleF(
                    bounds.X + (u / 24f) * bounds.Width,
                    bounds.Y + (v / 24f) * bounds.Height,
                    w,
                    h);
                AddRoundedRect(path, cell, rx);
            }
        }

        g.FillPath(brush, path);
    }

    private static void AddRoundedRect(GraphicsPath path, RectangleF rect, float radius)
    {
        float r = Math.Clamp(radius, 0f, Math.Min(rect.Width, rect.Height) / 2f);
        if (r <= 0.01f)
        {
            path.AddRectangle(rect);
            return;
        }

        float d = r * 2f;
        path.StartFigure();
        path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
    }
}
