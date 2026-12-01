using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using Microsoft.Web.WebView2.Core;
using static Glimpse.Native;

namespace Glimpse;

/// <summary>
/// The preview: a dark, rounded, never-focused card with a thin purple ring (drawn by Windows 11's DWM),
/// a small header (the site, the address, an "Open" button) and a WebView2 below it. The WebView lives in
/// a throwaway in-private profile: no cookies from the user's browser, nothing kept after Glimpse quits.
/// Popups, new windows, downloads, permission prompts, dialogs and outside apps are all refused, and
/// sound is muted unless Settings.Sound.
/// </summary>
internal sealed class Card : Form
{
    readonly Panel _host;
    CoreWebView2Environment? _env;
    CoreWebView2Controller? _web;
    readonly System.Windows.Forms.Timer _spin = new() { Interval = 16 };
    readonly System.Diagnostics.Stopwatch _spinClock = new();
    double _s = 1;
    int _header, _pad;
    Uri? _uri;
    bool _loading, _failed;
    Rectangle _openBtn;
    bool _openHot;

    public string Url => _uri?.AbsoluteUri ?? "";
    public bool Ready => _web != null;
    public Rectangle ScreenBounds { get; private set; }
    /// <summary>The "Open" button, in screen pixels.</summary>
    public Rectangle OpenButton => new(ScreenBounds.X + _openBtn.X, ScreenBounds.Y + _openBtn.Y, _openBtn.Width, _openBtn.Height);
    public event Action<bool>? Loaded;

    public Card()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Surface;
        TopMost = true;
        Text = "Glimpse preview";
        DoubleBuffered = true;
        _host = new Panel { BackColor = Theme.Bg };
        Controls.Add(_host);
        _spin.Tick += (_, _) => Invalidate(new Rectangle(0, _header - 3, Width, 3));
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = DWMWCP_ROUND;
        DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        int ring = Theme.Accent.R | Theme.Accent.G << 8 | Theme.Accent.B << 16;   // COLORREF is 0x00BBGGRR
        DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref ring, 4);
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
        if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
        if (m.Msg == 0x02E0 /* WM_DPICHANGED: Glimpse sizes the card itself */) return;
        base.WndProc(ref m);
    }

    /// <summary>Create the WebView now (hidden), so the first glimpse only has to load the page.</summary>
    public async Task InitAsync()
    {
        _ = Handle;
        string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Glimpse", "WebView");
        _env = await CoreWebView2Environment.CreateAsync(null, data,
            new CoreWebView2EnvironmentOptions("--autoplay-policy=user-gesture-required"));
        var opts = _env.CreateCoreWebView2ControllerOptions();
        opts.ProfileName = "glimpse";
        opts.IsInPrivateModeEnabled = true;
        _web = await _env.CreateCoreWebView2ControllerAsync(_host.Handle, opts);
        _web.DefaultBackgroundColor = Theme.Bg;
        var core = _web.CoreWebView2;
        var set = core.Settings;
        set.IsStatusBarEnabled = false;
        set.AreDevToolsEnabled = false;
        set.AreDefaultContextMenusEnabled = false;
        set.AreDefaultScriptDialogsEnabled = false;
        set.AreBrowserAcceleratorKeysEnabled = false;
        set.IsZoomControlEnabled = false;
        set.IsPasswordAutosaveEnabled = false;
        set.IsGeneralAutofillEnabled = false;
        core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Dark;
        core.IsMuted = !Settings.Current.Sound;

        core.NewWindowRequested += (_, e) => e.Handled = true;                 // no popups or new windows
        core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;          // no mailto:, zoommtg:, …
        core.ScriptDialogOpening += (_, e) => { };                             // (default dialogs are off)
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith("http://") && !e.Uri.StartsWith("https://") && e.Uri != "about:blank") e.Cancel = true;
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (core.Source == "about:blank") return;
            _loading = false;
            _failed = !e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled;
            _spin.Stop();
            Invalidate();
            Loaded?.Invoke(e.IsSuccess);
        };
        core.ProcessFailed += (_, e) => Log.Write($"page process failed ({e.ProcessFailedKind})");
        await core.AddScriptToExecuteOnDocumentCreatedAsync(ScrollScript);
        core.Navigate("about:blank");
        _web.IsVisible = false;
    }

    /// <summary>Size and place the card (hidden) and start loading <paramref name="url"/>.</summary>
    public void LoadPage(string url, Rectangle bounds, double scale)
    {
        _uri = new Uri(url);
        _s = scale;
        _header = (int)Math.Round(34 * scale);
        _pad = Math.Max(1, (int)Math.Round(4 * scale));
        ScreenBounds = bounds;
        SetWindowPos(Handle, HWND_TOPMOST, bounds.X, bounds.Y, bounds.Width, bounds.Height, SWP_NOACTIVATE);
        _host.SetBounds(_pad, _header, bounds.Width - 2 * _pad, bounds.Height - _header - _pad);
        int bw = (int)Math.Round(84 * scale), bh = (int)Math.Round(22 * scale);
        _openBtn = new Rectangle(bounds.Width - bw - (int)Math.Round(8 * scale), (_header - bh) / 2, bw, bh);
        _openHot = false;
        _loading = true;
        _failed = false;
        _spinClock.Restart();
        _spin.Start();
        Invalidate();
        if (_web == null) return;
        _web.Bounds = new Rectangle(0, 0, _host.Width, _host.Height);
        _web.IsVisible = true;
        _web.CoreWebView2.IsMuted = !Settings.Current.Sound;
        _web.CoreWebView2.Navigate(url);
    }

    /// <summary>Show the card (already placed) without activating it.</summary>
    public void Reveal()
    {
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        if (!Visible) { Visible = true; }
    }

    /// <summary>Hide it and drop the page (stops anything playing).</summary>
    public void Clear()
    {
        _spin.Stop();
        if (IsHandleCreated) ShowWindow(Handle, SW_HIDE);
        Visible = false;
        _uri = null;
        if (_web != null)
        {
            _web.IsVisible = false;
            _web.CoreWebView2.Navigate("about:blank");
        }
    }

    public void ScrollBy(int wheelDelta)
    {
        if (_web == null) return;
        double px = -wheelDelta / 120.0 * 300;   // a wheel notch moves about a third of the preview
        _ = _web.CoreWebView2.ExecuteScriptAsync($"window.__glimpseScroll && window.__glimpseScroll({px.ToString(System.Globalization.CultureInfo.InvariantCulture)})");
    }

    /// <summary>How far the page is scrolled (for the log), or -1.</summary>
    public async Task<int> ScrollPosition()
    {
        if (_web == null) return -1;
        try
        {
            string r = await _web.CoreWebView2.ExecuteScriptAsync("window.__glimpsePos ? window.__glimpsePos() : -1");
            return int.TryParse(r, out int v) ? v : -1;
        }
        catch { return -1; }
    }

    public async Task ClearBrowsingData()
    {
        if (_web == null) return;
        await _web.CoreWebView2.Profile.ClearBrowsingDataAsync();
    }

    public void HoverOpen(bool hot)
    {
        if (hot == _openHot) return;
        _openHot = hot;
        Invalidate(_openBtn);
    }

    // ---- drawing ----

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        PaintChrome(e.Graphics, ClientSize, live: true);
    }

    /// <summary>The frame and header. Also used (live: false) for the picture the opening motion plays.</summary>
    void PaintChrome(Graphics g, Size size, bool live)
    {
        g.Clear(Theme.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        float s = (float)_s;
        string host = _uri?.Host ?? "";
        if (host.StartsWith("www.")) host = host[4..];
        string rest = _uri == null ? "" : _uri.PathAndQuery == "/" ? "" : Uri.UnescapeDataString(_uri.PathAndQuery);

        // the site: a purple dot, the host, the rest of the address muted
        float x = 12 * s, mid = _header / 2f;
        using (var dot = new SolidBrush(_failed ? Color.FromArgb(0xD0, 0x5A, 0x5A) : Theme.Accent))
            g.FillEllipse(dot, x, mid - 3.5f * s, 7 * s, 7 * s);
        x += 15 * s;
        using var bold = new Font("Segoe UI Semibold", 13 * s, GraphicsUnit.Pixel);
        using var small = new Font("Segoe UI", 12.5f * s, GraphicsUnit.Pixel);
        var flags = TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        int right = _openBtn.Left - (int)(10 * s);
        var hostSize = TextRenderer.MeasureText(g, host, bold, Size.Empty, flags);
        TextRenderer.DrawText(g, host, bold, new Rectangle((int)x, 0, Math.Min(hostSize.Width, right - (int)x), _header), Theme.Text, flags | TextFormatFlags.EndEllipsis);
        int rx = (int)x + hostSize.Width + (int)(6 * s);
        string tail = _failed ? "  couldn't load this page" : rest;
        if (rx < right && tail.Length > 0)
            TextRenderer.DrawText(g, tail, small, new Rectangle(rx, 0, right - rx, _header), _failed ? Color.FromArgb(0xD0, 0x8A, 0x8A) : Theme.Muted,
                flags | TextFormatFlags.PathEllipsis);

        // "Open ↗" (also Ctrl+Enter)
        using (var btn = Ghost.Rounded(new RectangleF(_openBtn.X + .5f, _openBtn.Y + .5f, _openBtn.Width - 1, _openBtn.Height - 1), _openBtn.Height / 2f))
        {
            using var fill = new SolidBrush(_openHot ? Theme.Accent : Theme.Raised);
            using var ring = new Pen(_openHot ? Theme.Accent : Theme.Border, 1f);
            g.FillPath(fill, btn);
            g.DrawPath(ring, btn);
        }
        TextRenderer.DrawText(g, "Open  ↗", small, _openBtn, Theme.Text, TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

        // the body (dark until the page paints over it)
        using (var body = new SolidBrush(Theme.Bg))
            g.FillRectangle(body, _pad, _header, size.Width - 2 * _pad, size.Height - _header - _pad);

        // loading: a short purple sweep along the header's bottom edge
        if (live && _loading)
        {
            float t = (float)(_spinClock.Elapsed.TotalMilliseconds % 1100 / 1100.0);
            float w = size.Width * 0.28f, at = -w + (size.Width + w) * (1 - (1 - t) * (1 - t));
            using var sweep = new LinearGradientBrush(new RectangleF(at - 1, 0, w + 2, 2), Color.FromArgb(0, Theme.Accent), Theme.Accent, LinearGradientMode.Horizontal);
            g.FillRectangle(sweep, at, _header - 2 * s, w, 2 * s);
        }
    }

    /// <summary>A picture of the card as it will first appear (frame, header, dark body), for the opening motion.</summary>
    public Bitmap ChromePicture()
    {
        var size = ScreenBounds.Size;
        var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            using var card = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
            using (var cg = Graphics.FromImage(card)) PaintChrome(cg, size, live: false);
            ClipRounded(g, card, size);
        }
        return bmp;
    }

    /// <summary>A picture of the card as it is on screen now (page and all), for the closing motion.</summary>
    public Bitmap ScreenPicture()
    {
        var r = ScreenBounds;
        var bmp = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppPArgb);
        using var shot = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb);
        using (var sg = Graphics.FromImage(shot)) sg.CopyFromScreen(r.Location, Point.Empty, r.Size);
        using (var g = Graphics.FromImage(bmp)) ClipRounded(g, shot, r.Size);
        return bmp;
    }

    /// <summary>Draw <paramref name="pic"/> inside the card's rounded shape, with the purple ring on top.</summary>
    void ClipRounded(Graphics g, Bitmap pic, Size size)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float radius = (float)(8 * _s);
        using var path = Ghost.Rounded(new RectangleF(0.5f, 0.5f, size.Width - 1, size.Height - 1), radius);
        using var tex = new TextureBrush(pic);
        g.FillPath(tex, path);
        using var ring = new Pen(Theme.Accent, 1f);
        g.DrawPath(ring, path);
    }

    /// <summary>
    /// Runs in every page: __glimpseScroll(dy) eases the page (or the scrolling box in its middle) by dy CSS
    /// pixels — the wheel reaches it this way because the card never has focus and the cursor stays on the
    /// link. __glimpsePos() says how far it's scrolled.
    /// </summary>
    const string ScrollScript = """
        (() => {
          const pick = () => {
            let el = document.elementFromPoint(innerWidth / 2, innerHeight / 2);
            while (el && el !== document.body && el !== document.documentElement) {
              const s = getComputedStyle(el);
              if (/(auto|scroll|overlay)/.test(s.overflowY) && el.scrollHeight > el.clientHeight + 2) return el;
              el = el.parentElement;
            }
            return document.scrollingElement || document.documentElement;
          };
          // Keeps its own position rather than reading scrollTop back mid-glide (pages with CSS smooth
          // scrolling lag behind, which threw distance away: the faster the flicks, the less it moved), and
          // sticks with one scrolling box for the whole glide. 'instant' overrides that CSS.
          const st = { el: null, pos: 0, target: 0, raf: 0 };
          const go = (y) => st.el.scrollTo({ top: y, behavior: 'instant' });
          window.__glimpseScroll = (dy) => {
            if (!st.raf) { st.el = pick(); st.pos = st.target = st.el.scrollTop; }
            const max = Math.max(0, st.el.scrollHeight - st.el.clientHeight);
            st.target = Math.max(0, Math.min(max, st.target + dy));
            if (st.raf) return;
            const step = () => {
              const d = st.target - st.pos;
              if (Math.abs(d) < 0.5) { st.pos = st.target; go(st.pos); st.raf = 0; return; }
              st.pos += d * 0.35;
              go(st.pos);
              st.raf = requestAnimationFrame(step);
            };
            st.raf = requestAnimationFrame(step);
          };
          window.__glimpsePos = () => Math.round((st.el || document.scrollingElement || document.documentElement).scrollTop);
        })();
        """;

    protected override void Dispose(bool disposing)
    {
        _spin.Dispose();
        _web?.Close();
        base.Dispose(disposing);
    }
}
