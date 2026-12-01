using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using static Glimpse.Native;

namespace Glimpse;

/// <summary>
/// A click-through, never-focused, per-pixel-alpha window used for motion: the card's open and close
/// (a picture of the card that scales and fades, since a live WebView can't be faded), and the small
/// "no link here" hint: a quick ease-out in, a quicker ease-in out.
/// </summary>
internal sealed class Ghost : Form
{
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 8 };
    readonly Stopwatch _clock = new();
    Bitmap? _pic;
    Rectangle _final;
    Point _from;
    double _ms;
    bool _in;
    Action? _done;
    bool _stay;
    Bitmap? _frame;

    public Ghost()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Text = "Glimpse motion";
        _tick.Tick += (_, _) => Step();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x02E0 /* WM_DPICHANGED */) return;
        base.WndProc(ref m);
    }

    public bool Running => _tick.Enabled || (IsHandleCreated && _pic != null);

    /// <summary>
    /// Animate <paramref name="pic"/> (drawn at <paramref name="final"/>'s size) into place (in) or away (out),
    /// growing from / shrinking toward <paramref name="from"/>. The ghost takes ownership of the picture.
    /// </summary>
    /// With <paramref name="stay"/>, an inward play leaves the picture up when it ends.
    public void Play(Bitmap pic, Rectangle final, Point from, bool inward, double ms, Action? done = null, bool stay = false)
    {
        Stop();
        _stay = stay && inward;
        _pic = pic;
        _final = final;
        _from = from;
        _in = inward;
        _ms = ms;
        _done = done;
        if (!IsHandleCreated) CreateHandle();
        _frame = new Bitmap(final.Width, final.Height, PixelFormat.Format32bppPArgb);
        Draw(0);
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        _clock.Restart();
        timeBeginPeriod(1);
        _tick.Start();
    }

    /// <summary>Put a still picture up at <paramref name="at"/> straight away, no motion (the hover ring's frames).</summary>
    public void Still(Bitmap pic, Point at, byte alpha = 255)
    {
        if (_tick.Enabled) { _tick.Stop(); timeEndPeriod(1); }
        _done = null;
        _pic?.Dispose(); _pic = null;
        if (!IsHandleCreated) CreateHandle();
        Present(pic, at.X, at.Y, alpha);
        pic.Dispose();
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
    }

    /// <summary>A small ring that fills clockwise as <paramref name="t"/> goes 0 → 1: "a preview is coming".</summary>
    public static Bitmap Ring(double t, double scale)
    {
        int d = (int)Math.Round(24 * scale);
        var bmp = new Bitmap(d, d, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float pen = (float)(3 * scale), inset = (float)(1.5 * scale) + pen / 2 + 1;
        using (var disc = new SolidBrush(Color.FromArgb(230, Theme.Surface)))
            g.FillEllipse(disc, 0.5f, 0.5f, d - 1, d - 1);
        var r = new RectangleF(inset, inset, d - 2 * inset, d - 2 * inset);
        using (var track = new Pen(Theme.Border, pen))
            g.DrawEllipse(track, r);
        if (t > 0.01)
        {
            using var arc = new Pen(Theme.Accent, pen) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(arc, r, -90, (float)(360 * Math.Min(1, t)));
        }
        return bmp;
    }

    /// <summary>Stop where it is, hide, and run nothing.</summary>
    public void Stop()
    {
        if (_tick.Enabled) { _tick.Stop(); timeEndPeriod(1); }
        _done = null;
        if (IsHandleCreated) ShowWindow(Handle, SW_HIDE);
        _pic?.Dispose(); _pic = null;
        _frame?.Dispose(); _frame = null;
    }

    void Step()
    {
        double t = Math.Min(1, _clock.Elapsed.TotalMilliseconds / _ms);
        Draw(t);
        if (t < 1) return;
        var done = _done;
        if (_stay)
        {
            _tick.Stop(); timeEndPeriod(1);
            _done = null;
            done?.Invoke();
            return;
        }
        if (_in) done?.Invoke();       // the real card is up now: let it show, then hide the picture
        Stop();
        if (!_in) done?.Invoke();
    }

    void Draw(double t)
    {
        if (_pic == null || _frame == null) return;
        // In: ease-out cubic from 0.94 to 1 and fade up. Out: ease-in to 0.96 and fade away.
        double e = _in ? 1 - Math.Pow(1 - t, 3) : t * t;
        double scale = _in ? 0.94 + 0.06 * e : 1 - 0.04 * e;
        double alpha = _in ? Math.Min(1, e * 1.4) : 1 - e;
        // Drift a little toward/away from where it came from (the link).
        double drift = (_in ? 1 - e : e) * 0.06;
        double cx = _final.Left + _final.Width / 2.0, cy = _final.Top + _final.Height / 2.0;
        double dx = (_from.X - cx) * drift, dy = (_from.Y - cy) * drift;

        using (var g = Graphics.FromImage(_frame))
        {
            g.Clear(Color.Transparent);
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.HighSpeed;
            float w = (float)(_final.Width * scale), h = (float)(_final.Height * scale);
            g.DrawImage(_pic, (_final.Width - w) / 2f, (_final.Height - h) / 2f, w, h);
        }
        Present(_frame, _final.Left + (int)Math.Round(dx), _final.Top + (int)Math.Round(dy), (byte)Math.Round(255 * alpha));
    }

    void Present(Bitmap bmp, int x, int y, byte alpha)
    {
        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen);
        IntPtr hbmp = bmp.GetHbitmap(Color.FromArgb(0));
        IntPtr old = SelectObject(mem, hbmp);
        try
        {
            var dst = new POINT { X = x, Y = y };
            var size = new SIZE { cx = bmp.Width, cy = bmp.Height };
            var src = new POINT();
            var blend = new BLENDFUNCTION { Op = 0, Flags = 0, Alpha = alpha, Format = 1 /* AC_SRC_ALPHA */ };
            UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            SelectObject(mem, old);
            DeleteObject(hbmp);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    // ---- pictures ----

    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.Left, r.Top, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>A small dark pill with one line of text (the "no link here" hint).</summary>
    public static Bitmap Pill(string text, double scale)
    {
        using var font = new Font("Segoe UI", (float)(13 * scale), GraphicsUnit.Pixel);
        Size sz;
        using (var probe = new Bitmap(1, 1))
        using (var pg = Graphics.FromImage(probe))
            sz = Size.Ceiling(pg.MeasureString(text, font));
        int padX = (int)(12 * scale), padY = (int)(6 * scale);
        var bmp = new Bitmap(sz.Width + 2 * padX, sz.Height + 2 * padY, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        var r = new RectangleF(0.5f, 0.5f, bmp.Width - 1, bmp.Height - 1);
        using var path = Rounded(r, r.Height / 2);
        using var fill = new SolidBrush(Theme.Surface);
        using var ring = new Pen(Theme.Border, 1f);
        g.FillPath(fill, path);
        g.DrawPath(ring, path);
        using var ink = new SolidBrush(Theme.Muted);
        g.DrawString(text, font, ink, padX, padY);
        return bmp;
    }
}

/// <summary>The house colours: dark greys and one purple.</summary>
internal static class Theme
{
    public static readonly Color Bg = Color.FromArgb(0x0D, 0x0D, 0x0D);
    public static readonly Color Surface = Color.FromArgb(0x17, 0x17, 0x17);
    public static readonly Color Raised = Color.FromArgb(0x1F, 0x1F, 0x1F);
    public static readonly Color Border = Color.FromArgb(0x38, 0x38, 0x38);
    public static readonly Color Text = Color.FromArgb(0xEE, 0xEE, 0xEE);
    public static readonly Color Muted = Color.FromArgb(0x98, 0x98, 0x98);
    public static readonly Color Accent = Color.FromArgb(0x87, 0x55, 0xE6);
}
