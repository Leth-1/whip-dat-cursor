using System.Text.Json;
using System.Text.Json.Serialization;

namespace WhipCursor;

internal sealed class AppSettings
{
    public bool Enabled { get; set; } = true;
    public int Volume { get; set; } = 70;        // 0..100
    public int Sensitivity { get; set; } = 55;   // 0..100 (higher = cracks with gentler flicks)
    public int SizePercent { get; set; } = 100;  // 50..200
    public long TotalCracks { get; set; }         // real cracks (not test cracks), all time
    public bool MasterUnlocked { get; set; }
    public string Whip { get; set; } = "Leather"; // "Leather" | "Master"

    public const long MasterUnlockCracks = 10_000;
    /// <summary>German thousands separator (the app runs with invariant globalization).</summary>
    public static string Fmt(long n) => n.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture).Replace(',', '.');

    [JsonIgnore] public bool IsMasterUnlocked => MasterUnlocked || TotalCracks >= MasterUnlockCracks;
    [JsonIgnore] public WhipStyle Style => Whip == "Master" && IsMasterUnlocked ? WhipStyle.Master : WhipStyle.Leather;

    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WhipCursor");
    static string FilePath => Path.Combine(Dir, "settings.json");

    /// <summary>Perceptual volume curve.</summary>
    [JsonIgnore] public float Gain => MathF.Pow(Math.Clamp(Volume, 0, 100) / 100f, 1.6f);

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
                if (s != null) { s.Clamp(); return s; }
            }
        }
        catch { /* corrupted file -> defaults */ }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            // write a temp file and swap it in, so the settings (and the crack count) are never half-written
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch { /* settings are a convenience; never crash over them */ }
    }

    void Clamp()
    {
        Volume = Math.Clamp(Volume, 0, 100);
        Sensitivity = Math.Clamp(Sensitivity, 0, 100);
        SizePercent = Math.Clamp(SizePercent, 50, 200);
        TotalCracks = Math.Max(0, TotalCracks);
        if (TotalCracks >= MasterUnlockCracks) MasterUnlocked = true;
    }
}
