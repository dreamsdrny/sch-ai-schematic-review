using SchAi.Data.Storage;
using SchAi.Core.Services;

namespace SchAi.Data.Settings;

public sealed class DesktopPreferences
{
    public string Language { get; set; } = "zh-CN";
    public string Theme { get; set; } = "Light";
    public string? BackgroundFile { get; set; }
    public double BackgroundOpacity { get; set; } = .18;
    public double Zoom { get; set; } = 1;

    public void Normalize()
    {
        Language = Language == "en-US" ? "en-US" : "zh-CN";
        Theme = Theme == "Dark" ? "Dark" : "Light";
        BackgroundOpacity = double.IsFinite(BackgroundOpacity) ? Math.Clamp(BackgroundOpacity, .05, .35) : .18;
        Zoom = Zoom is .8 or .9 or 1 or 1.1 or 1.25 ? Zoom : 1;
        // Stored background names are app-owned files, never arbitrary URI/path input.
        if (BackgroundFile is not null && (BackgroundFile.Length != 36 || !System.Text.RegularExpressions.Regex.IsMatch(BackgroundFile, @"\A[a-f0-9]{32}\.png\z")))
            BackgroundFile = null;
    }
}

public sealed class DesktopPreferencesStore
{
    public string Root { get; }
    public string BackgroundRoot => Path.Combine(Root, "backgrounds");
    public string FilePath => Path.Combine(Root, "appearance.json");

    public DesktopPreferencesStore(string? root = null)
    {
        Root = Path.GetFullPath(root ?? Environment.GetEnvironmentVariable("SCHAI_SETTINGS_ROOT") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SCH-AI", "settings"));
    }

    public DesktopPreferences Load()
    {
        try
        {
            var settings = JsonFileStore.Read<DesktopPreferences>(FilePath) ?? new();
            settings.Normalize();
            return settings;
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or ArgumentException)
        {
            DiagnosticLog.Write("Load appearance settings", ex);
            return new(); // Keep the damaged file intact until a user explicitly saves new settings.
        }
    }

    public void Save(DesktopPreferences settings)
    {
        settings.Normalize();
        JsonFileStore.Write(FilePath, settings);
    }

    public string BackgroundPath(string fileName)
    {
        var validated = new DesktopPreferences { BackgroundFile = fileName };
        validated.Normalize();
        if (validated.BackgroundFile is null) throw new InvalidDataException("Invalid background file name.");
        return PathBoundary.RequireWithin(BackgroundRoot, Path.Combine(BackgroundRoot, fileName));
    }
}
