using NR2003.SeasonManager.Core.Domain;
using SkiaSharp;

namespace NR2003.SeasonManager.Infrastructure.Imaging;

public sealed record NumberLogoRequest(SeriesId Series, int Year, string DriverName, string CarNumber, string? Team = null, string? DriverKey = null);

public sealed record NumberLogoResult(string Path, bool IsUserSupplied, bool IsFallback, string Description);

/// <summary>
/// Resolves and caches transparent number PNGs per (series, season, driver, car number). Layout mirrors the
/// spec: NumberLogos/cup/2016/jimmie-johnson/48.png (default style) and NumberLogos/_styles/speed/... for
/// alternatives. User-supplied licensed art in UserNumberArt/ with the same relative path always wins.
/// </summary>
public sealed class NumberLogoService
{
    private readonly string _cacheRoot;
    private readonly string _userRoot;
    private readonly string? _bundledRoot;
    private readonly Lock _gate = new();

    /// <param name="bundledRoot">Optional read-only folder of pre-generated Classic PNGs shipped with the app (Assets/NumberLogos).</param>
    public NumberLogoService(string cacheRoot, string userArtRoot, string? bundledRoot = null)
    {
        _cacheRoot = cacheRoot;
        _userRoot = userArtRoot;
        _bundledRoot = bundledRoot is not null && Directory.Exists(bundledRoot) ? bundledRoot : null;
        Directory.CreateDirectory(_cacheRoot);
        Directory.CreateDirectory(_userRoot);
    }

    public NumberStyle Style { get; set; } = NumberStyle.Classic;

    public static string RelativePath(NumberLogoRequest r, NumberStyle style)
    {
        var key = r.DriverKey ?? DriverNames.Slug(r.DriverName);
        var number = string.IsNullOrWhiteSpace(r.CarNumber) ? "unknown" : SafeFile(r.CarNumber);
        var basePath = Path.Combine(r.Series.Code(), r.Year.ToString(System.Globalization.CultureInfo.InvariantCulture), SafeFile(key), number + ".png");
        return style == NumberStyle.Classic ? basePath : Path.Combine("_styles", style.ToString().ToLowerInvariant(), basePath);
    }

    private static string SafeFile(string s) => new(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());

    public string UserArtPathFor(NumberLogoRequest r) => Path.Combine(_userRoot, RelativePath(r, NumberStyle.Classic));

    public NumberLogoResult Get(NumberLogoRequest r, NumberStyle? style = null)
    {
        var s = style ?? Style;
        var user = UserArtPathFor(r);
        if (File.Exists(user)) return new NumberLogoResult(user, true, false, "User-supplied artwork");

        if (s == NumberStyle.Classic && _bundledRoot is not null)
        {
            var bundled = Path.Combine(_bundledRoot, RelativePath(r, s));
            if (File.Exists(bundled)) return new NumberLogoResult(bundled, false, false, "Bundled generated artwork");
        }
        var path = Path.Combine(_cacheRoot, RelativePath(r, s));
        var fallback = !NumberLogoRenderer.IsRenderable(r.CarNumber);
        if (!File.Exists(path))
        {
            lock (_gate)
            {
                if (!File.Exists(path))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    var spec = new NumberArtSpec(r.CarNumber, s, NumberLogoRenderer.AccentFor(r.Team ?? r.DriverName), SKColors.White);
                    var tmp = path + ".tmp";
                    File.WriteAllBytes(tmp, NumberLogoRenderer.RenderPng(spec));
                    File.Move(tmp, path, overwrite: true);
                }
            }
        }
        return new NumberLogoResult(path, false, fallback, fallback ? "Unresolved number — generic tile" : $"Generated {s} artwork");
    }

    /// <summary>Installs user-supplied (licensed) art for one association. The original file is copied, never moved.</summary>
    public string InstallUserArt(NumberLogoRequest r, string sourcePng)
    {
        using (var test = SKBitmap.Decode(sourcePng))
            if (test is null) throw new InvalidDataException("The selected file is not a readable image.");
        var dest = UserArtPathFor(r);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Copy(sourcePng, dest, overwrite: true);
        return dest;
    }

    public void RemoveUserArt(NumberLogoRequest r)
    {
        var p = UserArtPathFor(r);
        if (File.Exists(p)) File.Delete(p);
    }

    /// <summary>Deletes cached generated art so it is regenerated (e.g. after a style change).</summary>
    public int ClearGeneratedCache()
    {
        if (!Directory.Exists(_cacheRoot)) return 0;
        var files = Directory.GetFiles(_cacheRoot, "*.png", SearchOption.AllDirectories);
        foreach (var f in files) File.Delete(f);
        return files.Length;
    }

    /// <summary>Batch export of generated art for many associations into a folder (same relative layout).</summary>
    public int ExportBatch(IEnumerable<NumberLogoRequest> requests, string destinationRoot, NumberStyle style, IProgress<int>? progress = null)
    {
        var n = 0;
        foreach (var r in requests)
        {
            var dest = Path.Combine(destinationRoot, RelativePath(r, NumberStyle.Classic));
            if (File.Exists(dest)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var spec = new NumberArtSpec(r.CarNumber, style, NumberLogoRenderer.AccentFor(r.Team ?? r.DriverName), SKColors.White);
            File.WriteAllBytes(dest, NumberLogoRenderer.RenderPng(spec));
            n++;
            if (n % 100 == 0) progress?.Report(n);
        }
        progress?.Report(n);
        return n;
    }
}
