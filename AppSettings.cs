using System.Text.Json;
using System.Text.Json.Serialization;

namespace WhipCursor;

internal sealed class AppSettings
{
    public bool Enabled { get; set; } = true;
    public int Volume { get; set; } = 70;        // 0..100
    public int Sensitivity { get; set; } = 55;   // 0..100 (higher = cracks with gentler flicks)
    public int SizePercent { get; set; } = 100;  // 50..200
    // progress lives in the encrypted progress.dat (see Progress.cs), never in settings.json
    [JsonIgnore] public long TotalCracks { get; set; }   // real cracks (not test cracks), all time
    [JsonIgnore] public bool MasterUnlocked { get; set; }
    public string Whip { get; set; } = "Leather"; // "Leather" | "Master"
    public string CustomSound { get; set; }       // copy of the chosen sound in the settings folder, or null
    public string CustomSoundName { get; set; }   // original file name, for display

    public const long MasterUnlockCracks = 10_000;
    /// <summary>German thousands separator (the app runs with invariant globalization).</summary>
    public static string Fmt(long n) => n.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture).Replace(',', '.');

    [JsonIgnore] public bool IsMasterUnlocked => MasterUnlocked || TotalCracks >= MasterUnlockCracks;
    [JsonIgnore] public WhipStyle Style => Whip == "Master" && IsMasterUnlocked ? WhipStyle.Master : WhipStyle.Leather;

    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WhipCursor");
    static string FilePath => Path.Combine(Dir, "settings.json");

    /// <summary>Perceptual volume curve.</summary>
    [JsonIgnore] public float Gain => MathF.Pow(Math.Clamp(Volume, 0, 100) / 100f, 1.6f);

    public static AppSettings Load()
    {
        AppSettings s = null;
        try
        {
            if (File.Exists(FilePath)) s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
        }
        catch { /* corrupted file -> defaults */ }
        s ??= new AppSettings();
        Progress.TryLoad(Progress.DefaultPath, out long cracks, out bool unlocked);
        s.TotalCracks = cracks;
        s.MasterUnlocked = unlocked;
        s.Clamp();
        return s;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            // write a temp file and swap it in, so the settings are never half-written
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch { /* settings are a convenience; never crash over them */ }
        Progress.Save(Progress.DefaultPath, TotalCracks, IsMasterUnlocked);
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
