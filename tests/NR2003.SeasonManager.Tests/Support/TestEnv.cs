using NR2003.SeasonManager.Infrastructure.Catalog;
using NR2003.SeasonManager.Infrastructure.Persistence;
using NR2003.SeasonManager.Infrastructure.Services;

namespace NR2003.SeasonManager.Tests.Support;

/// <summary>An isolated user-data folder + services, deleted on dispose.</summary>
public sealed class TestEnv : IDisposable
{
    public string Root { get; }
    public AppServices Services { get; }

    public TestEnv(DriverCatalog? catalog = null)
    {
        Root = Path.Combine(Path.GetTempPath(), "nr2003sm-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Services = AppServices.Create(new AppPaths(Root), catalog ?? EmptyCatalog());
    }

    public static DriverCatalog EmptyCatalog() => new([], []);

    public static string Fixture(params string[] parts) => Path.Combine([AppContext.BaseDirectory, "Fixtures", .. parts]);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(Root, recursive: true); } catch { /* temp cleanup is best effort */ }
    }
}
