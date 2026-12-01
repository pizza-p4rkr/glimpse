using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using static Glimpse.Native;

namespace Glimpse;

/// <summary>
/// Glimpse: rest the mouse on any link (or hold a key over it) and a live preview of the page floats beside
/// it. Scroll to move the page. A tray app; a second launch (or Glimpse.exe --quit / --reload) talks to the
/// running copy over the "Glimpse" pipe, which only this Windows user can reach.
/// </summary>
internal static class Program
{
    public const string PipeName = "Glimpse";
    public const string Website = "https://p4rkr.online/tools/glimpse/";

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--export-icon")
        {
            AppIcon.Export(args[1]);
            return;
        }
        if (args.Length == 1 && args[0] is "--quit" or "--reload")
        {
            Send(args[0][2..]);
            return;
        }

        using var single = new Mutex(true, @"Local\Glimpse.SingleInstance", out bool first);
        if (!first)
        {
            // Already running: say so (people double-click again when nothing seems to happen).
            Send("hello");
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.ThreadException += (_, e) => Log.Write($"error: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"crash: {e.ExceptionObject}");
        using var app = new GlimpseApp(atStartup: args.Contains("--startup"));
        Application.Run(app);
    }

    static void Send(string command)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(1000);
            using var w = new StreamWriter(pipe);
            w.Write(command);
        }
        catch { /* not running */ }
    }
}

internal sealed class GlimpseApp : ApplicationContext
{
    const int KeyId = 0x5001, EscId = 0x5002, OpenId = 0x5003;
    const int WM_HOTKEY = 0x0312;
    const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8, MOD_NOREPEAT = 0x4000;
    const int VK_ESCAPE = 0x1B, VK_RETURN = 0x0D;
    static readonly TimeSpan TapLimit = TimeSpan.FromMilliseconds(300);
    static readonly TimeSpan LookupLimit = TimeSpan.FromMilliseconds(2500);

    enum State { Idle, Looking, Open }

    readonly Card _card = new();
    readonly Ghost _motion = new();
    readonly Ghost _hint = new();
    readonly Ghost _ring = new();
    readonly NotifyIcon _tray;
    readonly HotkeySink _sink;
    readonly System.Windows.Forms.Timer _poll = new() { Interval = 20 };
    readonly SynchronizationContext _ui;
    int[] _keys = Array.Empty<int>();
    string _keyText = "";
    State _state;
    DateTime _pressedAt;
    bool _pinned, _held;
    int _seq;
    Point _at;
    IntPtr _hook;
    readonly HookProc _hookProc;     // kept so the GC can't collect it while Windows holds it
    int _swallowUp;
    volatile bool _openState;        // read from the hook
    Rectangle _cardRect, _openRect;  // ditto

    public GlimpseApp(bool atStartup)
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _hookProc = OnMouse;
        _sink = new HotkeySink(OnHotkey);
        _poll.Tick += (_, _) => Poll();
        _watch.Tick += (_, _) => Watch();

        _tray = new NotifyIcon { Icon = AppIcon.Tray(), Text = "Glimpse", Visible = true };
        SetMenu();
        _tray.BalloonTipClicked += (_, _) => { if (_balloonOpensWebView) OpenUrl(WebViewDownload); };

        _ = _motion.Handle;
        _ = _hint.Handle;
        _ = _ring.Handle;
        _ = InitCard();

        Bind();
        ListenForCommands();
        _watch.Start();
        Startup.Repair();
        Log.Write($"Glimpse {AppIcon.Version} started (key {_keyText}, rest {Settings.Current.Hover:0.#} s, {(Settings.Current.On ? "on" : "off")})");

        if (!Settings.Current.Welcomed)
        {
            Settings.Current.Welcomed = true;
            Settings.Save(Settings.Current);
            // A tray tool is only useful if it's there after a restart: on by default, one click to undo.
            if (!Startup.Enabled) Startup.Set(true);
            SetMenu();
            Hello();
        }
        else if (!atStartup) Hello();
    }

    const string WebViewDownload = "https://developer.microsoft.com/microsoft-edge/webview2/";
    bool _balloonOpensWebView;

    /// <summary>"Glimpse is running": on first start and whenever it's launched again.</summary>
    void Hello()
    {
        _balloonOpensWebView = false;
        var s = Settings.Current;
        string how = !s.On ? "It's switched off: turn it on in the tray menu."
            : s.Hover > 0 && _keys.Length > 0 ? $"Rest the mouse on any link for a moment, or hold {_keyText} over it."
            : s.Hover > 0 ? "Rest the mouse on any link for a moment."
            : _keys.Length > 0 ? $"Hold {_keyText} over any link."
            : "Pick a key or switch on Rest on a link in the tray menu.";
        _tray.ShowBalloonTip(5000, "Glimpse is running in the tray", how, ToolTipIcon.None);
    }

    static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write($"open {url}: {ex.Message}"); }
    }

    async Task InitCard()
    {
        try
        {
            await _card.InitAsync();
            Log.Write("preview ready");
        }
        catch (Exception ex)
        {
            Log.Write($"WebView2 couldn't start: {ex.Message}");
            _balloonOpensWebView = true;
            _tray.ShowBalloonTip(8000, "Glimpse needs Microsoft Edge WebView2", "It couldn't start. Click here to get it from Microsoft (free).", ToolTipIcon.None);
        }
    }

    // ---- the key ----------------------------------------------------------------------------

    void Bind()
    {
        UnregisterHotKey(_sink.Handle, KeyId);
        _keys = Array.Empty<int>();
        _keyText = Settings.Current.Key;
        _tray.Text = "Glimpse: off";
        if (!Settings.Current.On) { Log.Write("Glimpse is switched off"); SetMenu(); return; }
        if (_keyText.Equals("Off", StringComparison.OrdinalIgnoreCase)) { Log.Write("key is Off"); SetMenu(); return; }
        if (!TryParse(_keyText, out uint mods, out uint vk, out var keys))
        {
            Log.Write($"\"{_keyText}\" isn't a key Glimpse understands");
            SetMenu();
            return;
        }
        if (!RegisterHotKey(_sink.Handle, KeyId, mods | MOD_NOREPEAT, vk))
        {
            Log.Write($"{_keyText} is already taken by another app");
            _tray.ShowBalloonTip(4000, "Glimpse", $"{_keyText} is already used by another app. Pick another key in the tray menu.", ToolTipIcon.None);
            SetMenu();
            return;
        }
        _keys = keys;
        _tray.Text = $"Glimpse: hold {_keyText} over a link";
        SetMenu();
    }

    void OnHotkey(int id)
    {
        if (id == EscId) { Close("esc"); return; }
        if (id == OpenId) { OpenInBrowser(); return; }
        if (id != KeyId) return;

        if (_state != State.Idle)
        {
            if (_pinned) Close("key again");
            return;
        }
        if (!_card.Ready) { Hint("Glimpse is still starting"); return; }

        GetCursorPos(out var p);
        _at = new Point(p.X, p.Y);
        _pressedAt = DateTime.Now;
        _pinned = false;
        _held = true;
        _state = State.Looking;
        _poll.Start();
        Hook(true);
        RegisterHotKey(_sink.Handle, EscId, MOD_NOREPEAT, VK_ESCAPE);

        int seq = ++_seq;
        var at = _at;
        var sw = Stopwatch.StartNew();
        var lookup = Task.Run(() => LinkFinder.Find(at));
        Task.WhenAny(lookup, Task.Delay(LookupLimit)).ContinueWith(_ =>
        {
            var found = lookup.IsCompletedSuccessfully ? lookup.Result : null;
            _ui.Post(_ => Arrived(seq, found, sw.ElapsedMilliseconds, lookup.IsCompleted), null);
        });
    }

    void Arrived(int seq, Found? found, long ms, bool finished)
    {
        if (seq != _seq || _state != State.Looking) return;
        if (found == null)
        {
            Log.Write(finished ? $"no link under the cursor ({ms} ms)" : "that window didn't answer in time");
            Reset();
            Hint(finished ? "No link here" : "Couldn't read that window");
            return;
        }
        Log.Write($"link found in {ms} ms: {Private(found.Url)}");
        Show(found);
    }

    void Show(Found found)
    {
        double scale = ScaleAt(_at);
        var bounds = Place(found, scale);
        _card.LoadPage(found.Url, bounds, scale);
        _cardRect = bounds;
        _openRect = _card.OpenButton;
        _state = State.Open;
        _openState = true;
        RegisterHotKey(_sink.Handle, OpenId, MOD_CONTROL | MOD_NOREPEAT, VK_RETURN);
        _hintGen++;
        _hint.Stop();
        _motion.Play(_card.ChromePicture(), bounds, _at, inward: true, ms: 170, done: () =>
        {
            if (_state == State.Open && _card.Url == found.Url) _card.Reveal();
        });
    }

    /// <summary>Beside the link (right if there's room, else left), on its monitor, never over the cursor.</summary>
    Rectangle Place(Found found, double scale)
    {
        var work = Screen.FromPoint(_at).WorkingArea;
        int w = work.Width * Settings.Current.Size / 100;
        int h = Math.Min((int)(w * 0.78), work.Height * 86 / 100);
        var anchor = found.Bounds;
        if (anchor.IsEmpty || !anchor.Contains(_at) || anchor.Width > work.Width / 2 || anchor.Height > 200)
            anchor = new Rectangle(_at.X - 4, _at.Y - 4, 8, 8);
        int gap = (int)Math.Round(18 * scale);
        int roomRight = work.Right - (anchor.Right + gap) - gap / 2;
        int roomLeft = anchor.Left - gap - work.Left - gap / 2;
        bool right = roomRight >= w || roomRight >= roomLeft;
        int room = right ? roomRight : roomLeft;
        if (room < w) w = Math.Max(room, (int)(320 * scale));
        int x = right ? anchor.Right + gap : anchor.Left - gap - w;
        x = Math.Clamp(x, work.Left + gap / 2, Math.Max(work.Left, work.Right - w - gap / 2));
        int y = Math.Clamp(_at.Y - h / 3, work.Top + gap / 2, Math.Max(work.Top, work.Bottom - h - gap / 2));
        return new Rectangle(x, y, w, h);
    }

    // ---- resting on a link -------------------------------------------------------------------
    // Rest the mouse on a link and its preview opens by itself. A lookup runs once the mouse has been
    // still ~0.3 s; if there's a link, a small ring fills beside the cursor for the last second so the
    // preview never jumps out unannounced. Moving the mouse starts over; a key, click or scroll while
    // resting (typing with the mouse parked over a link, closing a preview with Esc) disarms that spot
    // until the mouse moves. Never while a button is held, the cursor is hidden or an app is full screen.

    readonly System.Windows.Forms.Timer _watch = new() { Interval = 40 };
    Point _restAt, _lastPt;
    DateTime _restSince;
    uint _lastInput;
    bool _restDone, _ringUp, _hovered;
    int _restSeq;
    Found? _restFound;
    DateTime? _lookingSince, _awaySince;
    bool _restLooked;
    Rectangle _stayZone;
    const int Jitter = 4;   // px of hand tremor that still counts as resting

    void Watch()
    {
        GetCursorPos(out var p);
        var pt = new Point(p.X, p.Y);
        uint input = LastInput();
        bool otherInput = input != _lastInput && pt == _lastPt;   // a key, click or scroll: the cursor didn't move
        _lastInput = input;
        _lastPt = pt;

        var s = Settings.Current;
        if (_state != State.Idle) { _restDone = true; RingOff(); return; }   // nothing re-opens where a preview just was
        if (Math.Abs(pt.X - _restAt.X) > Jitter || Math.Abs(pt.Y - _restAt.Y) > Jitter) { Rearm(pt); return; }
        if (otherInput || Down(0x01) || Down(0x02) || Down(0x04)) { _restDone = true; RingOff(); return; }
        if (_restDone || !s.On || s.Hover <= 0 || !_card.Ready) { RingOff(); return; }

        double ms = (DateTime.Now - _restSince).TotalMilliseconds, delay = s.Hover * 1000;
        if (ms < 300) return;
        if (!_restLooked)
        {
            if (_lookingSince is { } since && (DateTime.Now - since).TotalSeconds < 3) return;   // one lookup at a time
            if (!CursorShown() || FullScreenInFront()) { _restDone = true; return; }
            _restLooked = true;
            _lookingSince = DateTime.Now;
            int seq = _restSeq;
            var at = _restAt;
            Task.Run(() => LinkFinder.Find(at, quiet: true)).ContinueWith(t => _ui.Post(_ =>
            {
                _lookingSince = null;
                if (seq == _restSeq) _restFound = t.IsCompletedSuccessfully ? t.Result : null;
                Tidy();
            }, null));
            return;
        }
        if (_restFound is not { } found) return;

        double lead = Math.Min(1000, delay * 0.6);
        if (ms >= delay)
        {
            _restDone = true;
            RingOff();
            OpenFromRest(found);
        }
        else if (ms >= delay - lead)
        {
            double scale = ScaleAt(_restAt);
            double t = (ms - (delay - lead)) / lead;
            _ring.Still(Ghost.Ring(t, scale), new Point(_restAt.X + (int)(14 * scale), _restAt.Y + (int)(16 * scale)),
                (byte)Math.Round(255 * Math.Min(1, t * 5)));
            _ringUp = true;
        }
    }

    void Rearm(Point pt)
    {
        _restAt = pt;
        _restSince = DateTime.Now;
        _restDone = false;
        _restLooked = false;
        _restFound = null;
        _restSeq++;
        RingOff();
    }

    void RingOff()
    {
        if (!_ringUp) return;
        _ringUp = false;
        _ring.Stop();
    }

    void OpenFromRest(Found found)
    {
        _at = _restAt;
        _pressedAt = DateTime.Now;
        _pinned = true;     // like a tap: stays until Esc, a click outside, the key, or the mouse leaving
        _held = false;
        _hovered = true;
        _awaySince = null;
        _poll.Start();
        Hook(true);
        RegisterHotKey(_sink.Handle, EscId, MOD_NOREPEAT, VK_ESCAPE);
        Log.Write($"rested on a link: {Private(found.Url)}");
        Show(found);

        // It stays while the mouse is on the link, the card, or anywhere between them.
        double scale = ScaleAt(_at);
        var link = found.Bounds;
        if (link.IsEmpty || !link.Contains(_at) || link.Width > 600 || link.Height > 200)
            link = new Rectangle(_at.X - 4, _at.Y - 4, 8, 8);
        link.Inflate((int)(24 * scale), (int)(24 * scale));
        _stayZone = Rectangle.Union(link, _cardRect);
    }

    void Close(string why)
    {
        if (_state == State.Idle) return;
        var was = _state;
        Reset();
        if (was != State.Open) return;
        _ = LogScroll(why);
        if (_card.Visible)
        {
            var pic = _card.ScreenPicture();
            _motion.Play(pic, _cardRect, _at, inward: false, ms: 120);
        }
        else _motion.Stop();
        _card.Clear();
        Tidy();
    }

    // UI Automation hands back COM objects that hold on to other apps' accessibility data until .NET collects
    // them, and a quiet tray app may not collect for a long time: tidy up a few seconds after things settle.
    readonly System.Windows.Forms.Timer _tidy = new() { Interval = 3000 };
    bool _tidyHooked;

    void Tidy()
    {
        if (!_tidyHooked)
        {
            _tidyHooked = true;
            _tidy.Tick += (_, _) =>
            {
                _tidy.Stop();
                if (_state != State.Idle) return;
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();            };
        }
        _tidy.Stop();
        _tidy.Start();
    }

    async Task LogScroll(string why)
    {
        int y = await _card.ScrollPosition();
        Log.Write($"closed ({why}), page was scrolled to {y}px");
    }

    /// <summary>Back to waiting for the key: nothing up, no hook, no extra hotkeys.</summary>
    void Reset()
    {
        _seq++;
        _state = State.Idle;
        _openState = false;
        _hovered = false;
        _poll.Stop();
        Hook(false);
        UnregisterHotKey(_sink.Handle, EscId);
        UnregisterHotKey(_sink.Handle, OpenId);
    }

    void OpenInBrowser()
    {
        string url = _card.Url;
        if (_state != State.Open || url.Length == 0) return;
        Close("opened in browser");
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write($"couldn't open the browser: {ex.Message}"); }
    }

    void Poll()
    {
        if (_hovered && _state == State.Open)
        {
            GetCursorPos(out var c);
            if (_stayZone.Contains(c.X, c.Y)) _awaySince = null;
            else if ((DateTime.Now - (_awaySince ??= DateTime.Now)).TotalMilliseconds > 350) Close("mouse moved away");
            return;
        }
        if (_pinned || !_held) return;
        if (_keys.Length > 0 && _keys.All(Down)) return;
        _held = false;
        // Let go: a quick tap keeps it up; after a hold, it closes.
        if (DateTime.Now - _pressedAt < TapLimit) { _pinned = true; Log.Write("tap: stays up"); }
        else Close("let go");
    }

    int _hintGen;

    void Hint(string text)
    {
        double scale = ScaleAt(_at);
        var r0 = Ghost.Pill(text, scale);
        var r = new Rectangle(_at.X + (int)(14 * scale), _at.Y + (int)(18 * scale), r0.Width, r0.Height);
        var from = _at;
        int gen = ++_hintGen;
        _hint.Play(r0, r, from, inward: true, ms: 140, stay: true);
        var t = new System.Windows.Forms.Timer { Interval = 1000 };
        t.Tick += (_, _) =>
        {
            t.Dispose();
            if (gen == _hintGen && _hint.Running) _hint.Play(Ghost.Pill(text, scale), r, from, inward: false, ms: 180);
        };
        t.Start();
    }

    // ---- the mouse while a preview is up -----------------------------------------------------

    void Hook(bool on)
    {
        if (on && _hook == IntPtr.Zero)
            _hook = SetWindowsHookEx(WH_MOUSE_LL, _hookProc, GetModuleHandle(null), 0);
        else if (!on && _hook != IntPtr.Zero && _swallowUp == 0)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }

    /// <summary>
    /// The wheel scrolls the preview (always while the key is held, over the card after a tap). Clicks on
    /// the card never reach it (so it can't take focus) — except "Open". A click elsewhere closes a
    /// tapped preview and goes through as usual.
    /// </summary>
    IntPtr OnMouse(int code, IntPtr w, IntPtr l)
    {
        if (code < 0) return CallNextHookEx(IntPtr.Zero, code, w, l);
        int msg = (int)w;
        var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(l);
        var pt = new Point(info.pt.X, info.pt.Y);

        if (_swallowUp != 0 && msg == _swallowUp)
        {
            _swallowUp = 0;
            bool open = msg == WM_LBUTTONUP && _openRect.Contains(pt);
            _ui.Post(_ => { if (open) OpenInBrowser(); if (_state == State.Idle) Hook(false); }, null);
            return 1;
        }
        if (!_openState) return CallNextHookEx(IntPtr.Zero, code, w, l);

        bool inCard = _cardRect.Contains(pt);
        switch (msg)
        {
            case WM_MOUSEWHEEL when !_pinned || inCard:
                short delta = (short)(info.mouseData >> 16);
                _ui.Post(_ => _card.ScrollBy(delta), null);
                return 1;
            case WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN when inCard:
                _swallowUp = msg + 1;
                return 1;
            case WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN when _pinned:
                _ui.Post(_ => Close("click outside"), null);
                break;
            case 0x0200 /* WM_MOUSEMOVE */:
                bool hot = _openRect.Contains(pt);
                _ui.Post(_ => _card.HoverOpen(hot), null);
                break;
        }
        return CallNextHookEx(IntPtr.Zero, code, w, l);
    }

    /// <summary>Addresses are only written to the log for this PC's own test pages; Glimpse keeps no history.</summary>
    static string Private(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.IsLoopback ? url : "(a link)";

    // ---- commands from Glimpse.exe --quit / --reload and a second launch --------------------------

    void ListenForCommands()
    {
        Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(Program.PipeName, PipeDirection.In,
                        NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync();
                    using var reader = new StreamReader(server);
                    string command = (await reader.ReadToEndAsync()).Trim().ToLowerInvariant();
                    Log.Write($"pipe command: {command}");
                    _ui.Post(_ =>
                    {
                        switch (command)
                        {
                            case "quit": ExitThread(); break;
                            case "reload": Settings.Reload(); Close("reload"); Bind(); break;
                            case "hello": Hello(); break;
                        }
                    }, null);
                }
                catch (Exception ex)
                {
                    Log.Write($"pipe: {ex.Message}");
                    await Task.Delay(500);
                }
            }
        });
    }

    // ---- tray --------------------------------------------------------------------------------

    static readonly string[] KeyChoices = { "Ctrl+Alt+D", "Ctrl+Alt+F", "Ctrl+Alt+E", "Off" };

    /// <summary>A fresh menu (ticks and labels change); the old one is freed once its click has finished.</summary>
    void SetMenu()
    {
        var old = _tray.ContextMenuStrip;
        _tray.ContextMenuStrip = BuildMenu();
        if (old != null) _ui.Post(_ => old.Dispose(), null);
    }

    ContextMenuStrip BuildMenu()
    {
        var s = Settings.Current;
        var menu = new ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false, Font = new Font("Segoe UI", 9.5f) };
        string how = !s.On ? "Glimpse is off"
            : _keys.Length > 0 && s.Hover > 0 ? $"Rest on a link, or hold {_keyText}"
            : _keys.Length > 0 ? $"Hold {_keyText} over a link"
            : s.Hover > 0 ? "Rest the mouse on a link" : "No key set";
        menu.Items.Add(new ToolStripLabel(how) { ForeColor = DarkRenderer.Muted });
        menu.Items.Add(new ToolStripMenuItem("On", null, (_, _) => Change(x => x.On = !x.On)) { Checked = s.On });
        var rest = new ToolStripMenuItem("Rest on a link");
        foreach (var (name, sec) in new[] { ("Off", 0.0), ("1.5 seconds", 1.5), ("3 seconds", 3.0), ("5 seconds", 5.0) })
            rest.DropDownItems.Add(new ToolStripMenuItem(name, null, (_, _) => Change(x => x.Hover = sec)) { Checked = Math.Abs(s.Hover - sec) < 0.01 });
        menu.Items.Add(rest);
        var key = new ToolStripMenuItem("Key");
        foreach (var k in KeyChoices)
            key.DropDownItems.Add(new ToolStripMenuItem(k.Replace("+", " + "), null, (_, _) => Change(x => x.Key = k))
            { Checked = s.Key.Equals(k, StringComparison.OrdinalIgnoreCase) });
        menu.Items.Add(key);
        var size = new ToolStripMenuItem("Size");
        foreach (var (name, pct) in new[] { ("Small", 35), ("Medium", 45), ("Large", 55) })
            size.DropDownItems.Add(new ToolStripMenuItem(name, null, (_, _) => Change(x => x.Size = pct)) { Checked = s.Size == pct });
        menu.Items.Add(size);
        menu.Items.Add(new ToolStripMenuItem("Sound", null, (_, _) => Change(x => x.Sound = !x.Sound)) { Checked = s.Sound });
        menu.Items.Add("Clear cache", null, async (_, _) =>
        {
            try { await _card.ClearBrowsingData(); Log.Write("cache cleared"); _tray.ShowBalloonTip(2000, "Glimpse", "Cache cleared.", ToolTipIcon.None); }
            catch (Exception ex) { Log.Write($"clear cache: {ex.Message}"); }
        });
        menu.Items.Add(new ToolStripMenuItem("Start with Windows", null, (_, _) => { Startup.Set(!Startup.Enabled); SetMenu(); }) { Checked = Startup.Enabled });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripLabel("Only the links you preview go online") { ForeColor = DarkRenderer.Muted });
        menu.Items.Add("Open the log", null, (_, _) => OpenUrl(Path.Combine(Settings.Dir, "glimpse.log")));
        menu.Items.Add($"About Glimpse {AppIcon.Version}", null, (_, _) => OpenUrl(Program.Website));
        menu.Items.Add("Quit Glimpse", null, (_, _) => ExitThread());
        foreach (ToolStripItem i in menu.Items)
            if (i is ToolStripMenuItem m) foreach (ToolStripItem d in m.DropDownItems) d.ForeColor = DarkRenderer.Text;
        return menu;
    }

    void Change(Action<Settings> edit)
    {
        edit(Settings.Current);
        Settings.Save(Settings.Current);
        Bind();
    }

    protected override void ExitThreadCore()
    {
        Reset();
        _watch.Stop();
        RingOff();
        _swallowUp = 0;
        Hook(false);
        _motion.Stop();
        _card.Clear();
        UnregisterHotKey(_sink.Handle, KeyId);
        _tray.Visible = false;
        _tray.Dispose();
        _sink.DestroyHandle();
        _card.Dispose();
        Log.Write("Glimpse quit");
        base.ExitThreadCore();
    }

    // ---- key parsing ------------------------------------------------------------------------

    static bool TryParse(string text, out uint mods, out uint vk, out int[] keys)
    {
        mods = 0; vk = 0;
        var down = new List<int>();
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= MOD_CONTROL; down.Add(0x11); continue;
                case "alt": mods |= MOD_ALT; down.Add(0x12); continue;
                case "shift": mods |= MOD_SHIFT; down.Add(0x10); continue;
                case "win" or "windows": mods |= MOD_WIN; down.Add(0x5B); continue;
            }
            if (vk != 0) { keys = Array.Empty<int>(); return false; }
            string t = raw.ToLowerInvariant();
            vk = t.Length == 1 && char.IsLetterOrDigit(t[0]) ? char.ToUpperInvariant(t[0])
                : t.Length >= 2 && t[0] == 'f' && int.TryParse(t[1..], out int f) && f is >= 1 and <= 24 ? (uint)(0x6F + f)
                : t switch { "space" => 0x20u, "`" or "backtick" => 0xC0u, "/" => 0xBFu, "." => 0xBEu, "," => 0xBCu, _ => 0u };
            if (vk == 0) { keys = Array.Empty<int>(); return false; }
            down.Add((int)vk);
        }
        keys = down.ToArray();
        return vk != 0;
    }

    /// <summary>A message-only window that receives WM_HOTKEY.</summary>
    sealed class HotkeySink : NativeWindow
    {
        readonly Action<int> _pressed;
        public HotkeySink(Action<int> pressed)
        {
            _pressed = pressed;
            CreateHandle(new CreateParams { Parent = new IntPtr(-3) /* HWND_MESSAGE */ });
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY) _pressed((int)m.WParam);
            base.WndProc(ref m);
        }
    }
}

/// <summary>The tray menu in the house style: dark surface, grey hover, purple checks.</summary>
internal sealed class DarkRenderer : ToolStripProfessionalRenderer
{
    public static readonly Color Bg = Color.FromArgb(0x17, 0x17, 0x17);
    public static readonly Color Hover = Color.FromArgb(0x1F, 0x1F, 0x1F);
    public static readonly Color Border = Color.FromArgb(0x38, 0x38, 0x38);
    public static readonly Color Text = Color.FromArgb(0xEE, 0xEE, 0xEE);
    public static readonly Color Muted = Color.FromArgb(0x98, 0x98, 0x98);
    public static readonly Color Accent = Color.FromArgb(0x87, 0x55, 0xE6);

    public DarkRenderer() : base(new Colors()) { RoundedEdges = false; }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item is ToolStripLabel ? Muted : e.Item.Enabled ? Text : Muted;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        using var pen = new Pen(Accent, 2f);
        var r = e.ImageRectangle;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawLines(pen, new[] { new Point(r.Left + 3, r.Top + r.Height / 2), new Point(r.Left + r.Width / 2 - 1, r.Bottom - 4), new Point(r.Right - 3, r.Top + 4) });
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Muted;
        base.OnRenderArrow(e);
    }

    sealed class Colors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Bg;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color MenuItemPressedGradientBegin => Hover;
        public override Color MenuItemPressedGradientEnd => Hover;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Bg;
        public override Color CheckBackground => Bg;
        public override Color CheckSelectedBackground => Hover;
        public override Color CheckPressedBackground => Hover;
    }
}
