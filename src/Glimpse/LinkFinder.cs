using System.Text.RegularExpressions;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using WPoint = System.Windows.Point;

namespace Glimpse;

/// <summary>What was found under the cursor: the link and, if known, where it sits on screen.</summary>
internal sealed record Found(string Url, Rectangle Bounds);

/// <summary>
/// Finds the link under the cursor with UI Automation, the same tree screen readers use:
/// 1. a Hyperlink element (browsers, Discord and other Electron apps, PDF readers, WinForms LinkLabels)
///    on the element under the cursor or one of its parents — its value is the address;
/// 2. otherwise text under the cursor that looks like an address (TextPattern: the line under the cursor,
///    and the http(s):// or www. run the cursor is on);
/// 3. otherwise a small label whose whole text holds one address.
/// Runs off the UI thread; Chromium apps switch their accessibility tree on at the first question, so a
/// miss is retried once.
/// </summary>
internal static class LinkFinder
{
    static readonly Regex UrlRx = new(@"(?:https?://|www\.)[^\s<>""'`{}|\\^\[\]]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <param name="quiet">Resting on links looks things up all day: don't log its failures.</param>
    public static Found? Find(Point p, bool quiet = false)
    {
        try
        {
            var r = FindOnce(p);
            if (r != null) return r;
            Thread.Sleep(120);
            return FindOnce(p);
        }
        catch (Exception ex)
        {
            if (!quiet) Log.Write($"lookup failed: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    static Found? FindOnce(Point p)
    {
        var at = new WPoint(p.X, p.Y);
        AutomationElement? el;
        try { el = AutomationElement.FromPoint(at); }
        catch (ElementNotAvailableException) { return null; }
        if (el == null) return null;
        if (Safe(() => el.Current.ProcessId) == Environment.ProcessId) return null;   // our own card

        var walker = TreeWalker.RawViewWalker;

        // 1. a link, here or a few levels up (the element under the cursor is often the text inside it)
        var cur = el;
        for (int i = 0; i < 6 && cur != null; i++)
        {
            if (FromHyperlink(cur) is { } f) return f;
            cur = Safe(() => walker.GetParent(cur));
        }

        // 2. an address in the text under the cursor
        cur = el;
        for (int i = 0; i < 4 && cur != null; i++)
        {
            if (Safe(() => cur.TryGetCurrentPattern(TextPattern.Pattern, out var tp) ? tp : null) is TextPattern text)
            {
                if (FromText(text, at) is { } url) return new Found(url, Rectangle.Empty);
                break;
            }
            cur = Safe(() => walker.GetParent(cur));
        }

        // 3. a small label that is (or holds exactly) one address
        var bounds = Safe(() => el.Current.BoundingRectangle);
        if (!bounds.IsEmpty && bounds.Height < 160)
        {
            foreach (var s in new[] { Safe(() => el.Current.Name), ValueOf(el) })
            {
                if (string.IsNullOrEmpty(s) || s.Length > 600) continue;
                var ms = UrlRx.Matches(s);
                if (ms.Count == 1 && Clean(ms[0].Value) is { } u) return new Found(u, ToRect(bounds));
            }
        }
        return null;
    }

    static Found? FromHyperlink(AutomationElement e)
    {
        var type = Safe(() => e.Current.ControlType);
        if (type != ControlType.Hyperlink) return null;
        var bounds = ToRect(Safe(() => e.Current.BoundingRectangle));
        // Chromium, Firefox and Electron put the href in the value; WinForms and some others only in the name.
        foreach (var s in new[] { ValueOf(e), Safe(() => e.Current.Name), Safe(() => e.Current.HelpText) })
        {
            if (string.IsNullOrWhiteSpace(s)) continue;
            if (Clean(s.Trim()) is { } whole) return new Found(whole, bounds);
            var ms = UrlRx.Matches(s);
            if (ms.Count == 1 && Clean(ms[0].Value) is { } inside) return new Found(inside, bounds);
        }
        return null;
    }

    /// <summary>The address in the line under the cursor that the cursor is actually on.</summary>
    static string? FromText(TextPattern text, WPoint at)
    {
        try
        {
            var here = text.RangeFromPoint(at);
            foreach (var unit in new[] { TextUnit.Line, TextUnit.Paragraph })
            {
                var line = here.Clone();
                line.ExpandToEnclosingUnit(unit);
                string s = line.GetText(8000);
                if (s.Length == 0) continue;
                var before = line.Clone();
                before.MoveEndpointByRange(TextPatternRangeEndpoint.End, here, TextPatternRangeEndpoint.Start);
                int offset = before.GetText(8000).Length;
                foreach (Match m in UrlRx.Matches(s))
                    if (offset >= m.Index - 1 && offset <= m.Index + m.Length)
                        return Clean(m.Value);
                if (unit == TextUnit.Line && s.Length > 1) return null;   // a real line, and no address on it at the cursor
            }
        }
        catch { /* an app that answers badly: no address */ }
        return null;
    }

    /// <summary>A loadable http(s) address, or null. Trailing punctuation from prose is dropped.</summary>
    public static string? Clean(string s)
    {
        s = s.Trim().TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}', '\'', '"', '>');
        if (s.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) s = "https://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u)) return null;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return null;
        if (string.IsNullOrEmpty(u.Host)) return null;
        return u.AbsoluteUri;
    }

    static string? ValueOf(AutomationElement e) =>
        Safe(() => e.TryGetCurrentPattern(ValuePattern.Pattern, out var vp) ? ((ValuePattern)vp).Current.Value : null);

    static Rectangle ToRect(System.Windows.Rect r) =>
        r.IsEmpty || double.IsInfinity(r.Width) ? Rectangle.Empty : new Rectangle((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height);

    static T? Safe<T>(Func<T> f)
    {
        try { return f(); } catch { return default; }
    }
}
