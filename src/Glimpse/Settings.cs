using System.Text.Json;

namespace Glimpse;

/// <summary>%APPDATA%\Glimpse\settings.json. Edit it by hand, then Glimpse.exe --reload (or use the tray menu).</summary>
internal sealed class Settings
{
    /// <summary>Glimpse is listening (the key and resting on links).</summary>
    public bool On { get; set; } = true;
    /// <summary>Hold over a link to preview it. "Off" turns it off.</summary>
    public string Key { get; set; } = "Ctrl+Alt+D";
    /// <summary>Preview width as a percentage of the monitor's work area (height follows, 4:3-ish).</summary>
    public int Size { get; set; } = 45;
    /// <summary>Let pages play sound (off: every preview is muted).</summary>
    public bool Sound { get; set; } = false;
    /// <summary>Seconds the mouse rests on a link before its preview opens by itself; 0 turns that off.</summary>
    public double Hover { get; set; } = 1.5;
    /// <summary>The first-run welcome has been shown (and Start with Windows switched on).</summary>
    public bool Welcomed { get; set; }

    public static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Glimpse");
    public static string FilePath => Path.Combine(Dir, "settings.json");

    static readonly JsonSerializerOptions Opts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static Settings Current { get; private set; } = Load();

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return Clean(JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Opts) ?? new());
        }
        catch (Exception ex) { Log.Write($"settings unreadable, using defaults: {ex.Message}"); }
        var fresh = new Settings();
        Save(fresh);
        return fresh;
    }

    public static void Reload() => Current = Load();

    public static void Save(Settings s)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(s, Opts));
        }
        catch (Exception ex) { Log.Write($"couldn't save settings: {ex.Message}"); }
    }

    static Settings Clean(Settings s)
    {
        s.Size = Math.Clamp(s.Size, 25, 70);
        if (string.IsNullOrWhiteSpace(s.Key)) s.Key = "Ctrl+Alt+D";
        s.Hover = s.Hover <= 0 || double.IsNaN(s.Hover) ? 0 : Math.Clamp(s.Hover, 0.8, 10);
        return s;
    }
}

internal static class Log
{
    static readonly object Gate = new();

    public static void Write(string line)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Settings.Dir);
                string file = Path.Combine(Settings.Dir, "glimpse.log");
                if (File.Exists(file) && new FileInfo(file).Length > 512 * 1024) File.Delete(file);
                File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {line}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
