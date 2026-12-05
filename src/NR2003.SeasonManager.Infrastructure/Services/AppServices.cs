using NR2003.SeasonManager.Infrastructure.Catalog;
using NR2003.SeasonManager.Infrastructure.Imaging;
using NR2003.SeasonManager.Infrastructure.Import;
using NR2003.SeasonManager.Infrastructure.Persistence;
using NR2003.SeasonManager.Infrastructure.Seasons;

namespace NR2003.SeasonManager.Infrastructure.Services;

/// <summary>Composition root shared by the desktop app, DataTools and tests.</summary>
public sealed class AppServices
{
    public AppPaths Paths { get; }
    public Database Database { get; }
    public DriverCatalog Catalog { get; }
    public SeasonService Seasons { get; }
    public ImportService Imports { get; }
    public NumberLogoService NumberLogos { get; }
    public SettingsService Settings { get; }
    public DemoSeeder Demo { get; }

    private AppServices(AppPaths paths, DriverCatalog catalog)
    {
        Paths = paths;
        Directory.CreateDirectory(paths.Root);
        Database = new Database(paths.DatabasePath);
        Database.Migrate();
        Catalog = catalog;
        Seasons = new SeasonService(Database, paths, catalog);
        Imports = new ImportService(Seasons);
        NumberLogos = new NumberLogoService(paths.NumberLogoCacheDir, paths.UserArtDir, Path.Combine(AppContext.BaseDirectory, "Assets", "NumberFonts"), catalog.Numbers);
        Settings = new SettingsService(paths);
        if (Enum.TryParse<NumberStyle>(Settings.Current.NumberStyle, out var style)) NumberLogos.Style = style;
        NumberLogos.BorrowArt = Settings.Current.BorrowNumberArt;
        Demo = new DemoSeeder(Seasons, Imports);
    }

    public static AppServices Create(AppPaths? paths = null, DriverCatalog? catalog = null) =>
        new(paths ?? new AppPaths(), catalog ?? DriverCatalog.LoadEmbedded());
}
