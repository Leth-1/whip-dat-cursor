using System.Text.Json;

namespace WhipCursor;

internal sealed class AppSettings
{
    public bool Enabled { get; set; } = true;
    public int Volume { get; set; } = 70;        // 0..100
    public int Sensitivity { get; set; } = 55;   // 0..100 (higher = cracks with gentler flicks)
    public int SizePercent { get; set; } = 100;  // 50..200

    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WhipCursor");
    static string FilePath => Path.Combine(Dir, "settings.json");

    /// <summary>Perceptual volume curve.</summary>
    public float Gain => MathF.Pow(Math.Clamp(Volume, 0, 100) / 100f, 1.6f);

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
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* settings are a convenience; never crash over them */ }
    }

    void Clamp()
    {
        Volume = Math.Clamp(Volume, 0, 100);
        Sensitivity = Math.Clamp(Sensitivity, 0, 100);
        SizePercent = Math.Clamp(SizePercent, 50, 200);
    }
}
