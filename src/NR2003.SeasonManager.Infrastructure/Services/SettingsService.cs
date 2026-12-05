using System.Text.Json;
using System.Text.Json.Serialization;
using NR2003.SeasonManager.Infrastructure.Persistence;

namespace NR2003.SeasonManager.Infrastructure.Services;

public sealed class WindowPlacement
{
    public double Left { get; set; } = double.NaN;
    public double Top { get; set; } = double.NaN;
    public double Width { get; set; } = 1366;
    public double Height { get; set; } = 820;
    public bool Maximized { get; set; }
}

public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;
    public WindowPlacement Window { get; set; } = new();
    public Guid? LastSeasonId { get; set; }
    public string LastScreen { get; set; } = "Dashboard";
    public bool RailCollapsed { get; set; }
    public string NumberStyle { get; set; } = "Classic";
    /// <summary>Show another team's real image of the same number when a car's own design is missing.</summary>
    public bool BorrowNumberArt { get; set; } = true;
    public string? DefaultResultsFolder { get; set; }
    public bool WatchResultsFolder { get; set; } = true;
    public bool ShowProvisionalBanner { get; set; } = true;
    public bool ReduceMotion { get; set; }
    public double UiScale { get; set; } = 1.0;
    /// <summary>Per-table column layouts: table key → ordered "column:width" entries.</summary>
    public Dictionary<string, List<string>> TableLayouts { get; set; } = new();
    public List<string> RecentImportFolders { get; set; } = new();
}

/// <summary>Loads/saves <see cref="AppSettings"/> as JSON in the user data folder; corrupt files are backed up, never fatal.</summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private readonly string _path;
    public AppSettings Current { get; private set; } = new();
    public string? LoadProblem { get; private set; }

    public SettingsService(AppPaths paths) : this(paths.SettingsPath) { }
    public SettingsService(string path) { _path = path; Load(); }

    public void Load()
    {
        LoadProblem = null;
        if (!File.Exists(_path)) { Current = new AppSettings(); return; }
        try
        {
            Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Options) ?? new AppSettings();
            if (Current.UiScale is < 0.75 or > 2.0) Current.UiScale = 1.0;
        }
        catch (Exception ex)
        {
            var backup = _path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
            try { File.Copy(_path, backup, overwrite: true); } catch { /* best effort */ }
            LoadProblem = $"Settings could not be read ({ex.Message}); defaults were restored and the old file was kept as {Path.GetFileName(backup)}.";
            Current = new AppSettings();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Options));
        File.Move(tmp, _path, overwrite: true);
    }

    public void Update(Action<AppSettings> change) { change(Current); Save(); }
}
