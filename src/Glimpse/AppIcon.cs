using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Glimpse;

/// <summary>
/// Glimpse's icon: a purple rounded tile with a white eye, drawn in code. The exe's .ico is made from the
/// same drawing (Glimpse.exe --export-icon Glimpse.ico) so the two can't drift apart.
/// </summary>
internal static class AppIcon
{
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);

    public static string Version =>
        typeof(AppIcon).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "";

    public static Bitmap Draw(int size)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        float k = size / 32f;
        using var tile = Ghost.Rounded(new RectangleF(1 * k, 1 * k, 30 * k, 30 * k), 8 * k);
        using var purple = new SolidBrush(Theme.Accent);
        g.FillPath(purple, tile);
        var white = Color.FromArgb(0xF8, 0xF8, 0xF8);
        using var pen = new Pen(white, 2.6f * k);
        using var eye = new GraphicsPath();
        eye.AddBezier(5 * k, 16 * k, 10 * k, 8 * k, 22 * k, 8 * k, 27 * k, 16 * k);
        eye.AddBezier(27 * k, 16 * k, 22 * k, 24 * k, 10 * k, 24 * k, 5 * k, 16 * k);
        g.DrawPath(pen, eye);
        using var pupil = new SolidBrush(white);
        g.FillEllipse(pupil, 12.5f * k, 12.5f * k, 7 * k, 7 * k);
        return bmp;
    }

    /// <summary>The tray icon at the size Windows wants for this screen's scaling.</summary>
    public static Icon Tray()
    {
        int size = Math.Max(16, SystemInformation.SmallIconSize.Width);
        using var bmp = Draw(size);
        var handle = bmp.GetHicon();
        using var temp = Icon.FromHandle(handle);
        var icon = (Icon)temp.Clone();
        DestroyIcon(handle);
        return icon;
    }

    /// <summary>Writes a multi-size .ico (PNG-compressed entries, Vista and later).</summary>
    public static void Export(string path)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
        var pngs = sizes.Select(s =>
        {
            using var bmp = Draw(s);
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return ms.ToArray();
        }).ToArray();
        using var f = File.Create(path);
        using var w = new BinaryWriter(f);
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
            w.Write(pngs[i].Length); w.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
    }
}
