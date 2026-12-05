using NR2003.SeasonManager.Core.Domain;
using NR2003.SeasonManager.Infrastructure.Catalog;
using SkiaSharp;

namespace NR2003.SeasonManager.Infrastructure.Imaging;

public sealed record NumberLogoRequest(SeriesId Series, int Year, string DriverName, string CarNumber, string? Team = null, string? DriverKey = null);

public enum NumberArtKind
{
    /// <summary>The user's own PNG for this driver / number / season.</summary>
    UserDriver,
    /// <summary>The user's own PNG for the number font (every driver of that car in those seasons).</summary>
    UserFont,
    /// <summary>Transparent team number cutout listed in the number-font database.</summary>
    Cutout,
    /// <summary>Generated art for a number font (same look for every driver of that car).</summary>
    GeneratedFont,
    /// <summary>Generated art for a driver/number the number database does not list.</summary>
    GeneratedDriver,
    /// <summary>Generic tile for an unrenderable number.</summary>
    Fallback,
}

public sealed record NumberLogoResult(string Path, bool IsUserSupplied, bool IsFallback, string Description,
    NumberArtKind Kind = NumberArtKind.GeneratedDriver, string? FontId = null, string? FontLabel = null);

/// <summary>
/// Resolves transparent number PNGs. Art belongs to a NUMBER FONT (one team's number look for a span of
/// seasons, from the number database), so every driver who ran that car shares it. Order:
/// 1. the user's PNG for this driver/number/season (UserNumberArt/cup/2016/jimmie-johnson/48.png);
/// 2. the user's PNG for the font (UserNumberArt/Fonts/CUP-48-HM-2006.png);
/// 3. the font's transparent cutout (Assets/NumberFonts/CUP-48-HM-2006.png, also embedded);
/// 4. the bundled per-font PNG in Assets/NumberFonts (Classic style; replace a file there to customise);
/// 5. generated art for the font (style from Settings), cached;
/// 6. no font known: generated art for the driver/number, cached.
/// </summary>
public sealed class NumberLogoService
{
    private readonly string _cacheRoot;
    private readonly string _userRoot;
    private readonly string? _bundledFonts;
    private readonly NumberDatabase _numbers;
    private readonly Lock _gate = new();

    /// <param name="bundledFontsRoot">Read-only folder shipped beside the exe (Assets/NumberFonts): one PNG per font id.</param>
    /// <param name="numbers">Number database used to find a car's number font.</param>
    public NumberLogoService(string cacheRoot, string userArtRoot, string? bundledFontsRoot = null, NumberDatabase? numbers = null)
    {
        _cacheRoot = cacheRoot;
        _userRoot = userArtRoot;
        _bundledFonts = bundledFontsRoot is not null && Directory.Exists(bundledFontsRoot) ? bundledFontsRoot : null;
        _numbers = numbers ?? NumberDatabase.Empty;
        Directory.CreateDirectory(_cacheRoot);
        Directory.CreateDirectory(_userRoot);
    }

    public NumberStyle Style { get; set; } = NumberStyle.Classic;

    public NumberDatabase Numbers => _numbers;

    public static string RelativePath(NumberLogoRequest r, NumberStyle style)
    {
        var key = r.DriverKey ?? DriverNames.Slug(r.DriverName);
        var number = string.IsNullOrWhiteSpace(r.CarNumber) ? "unknown" : SafeFile(r.CarNumber);
        var basePath = Path.Combine(r.Series.Code(), r.Year.ToString(System.Globalization.CultureInfo.InvariantCulture), SafeFile(key), number + ".png");
        return style == NumberStyle.Classic ? basePath : Path.Combine("_styles", style.ToString().ToLowerInvariant(), basePath);
    }

    private static string SafeFile(string s) => new(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());

    public string UserArtPathFor(NumberLogoRequest r) => Path.Combine(_userRoot, RelativePath(r, NumberStyle.Classic));

    public string UserFontArtPath(string fontId) => Path.Combine(_userRoot, "Fonts", SafeFile(fontId) + ".png");

    public string UserFontArtDir => Path.Combine(_userRoot, "Fonts");

    /// <summary>The number font of the car in a request, if the number database knows it.</summary>
    public NumberFont? FontFor(NumberLogoRequest r) =>
        _numbers.FindFont(r.Series, r.Year, r.CarNumber, r.DriverKey ?? DriverNames.Slug(r.DriverName), r.Team);

    public NumberLogoResult Get(NumberLogoRequest r, NumberStyle? style = null)
    {
        var s = style ?? Style;
        var user = UserArtPathFor(r);
        if (File.Exists(user)) return new NumberLogoResult(user, true, false, "Your artwork for this driver, number and season", NumberArtKind.UserDriver, FontFor(r)?.FontId);

        if (FontFor(r) is { } font) return GetFont(font, s, r.Year);

        var path = Path.Combine(_cacheRoot, RelativePath(r, s));
        var fallback = !NumberLogoRenderer.IsRenderable(r.CarNumber);
        Generate(path, r.CarNumber, s, NumberLogoRenderer.AccentFor(r.Team ?? r.DriverName));
        return new NumberLogoResult(path, false, fallback, fallback ? "Unresolved number — generic tile" : $"Generated {s} art (not in the number database)",
            fallback ? NumberArtKind.Fallback : NumberArtKind.GeneratedDriver);
    }

    /// <summary>
    /// Art for a number font: the user's PNG, the real cutout (only for the seasons it fits when
    /// <paramref name="year"/> is given), the bundled PNG, or generated art.
    /// </summary>
    public NumberLogoResult GetFont(NumberFont font, NumberStyle? style = null, int? year = null)
    {
        var s = style ?? Style;
        var userFont = UserFontArtPath(font.FontId);
        if (File.Exists(userFont)) return new NumberLogoResult(userFont, true, false, $"Your artwork for {font.Label}", NumberArtKind.UserFont, font.FontId, font.Label);

        var cutoutFits = font.HasCutout && (year is not int y || font.CutoutFits(y));
        if (cutoutFits && CutoutPath(font.FontId) is { } cut)
            return new NumberLogoResult(cut, false, false, $"Team number cutout · {font.Label}", NumberArtKind.Cutout, font.FontId, font.Label);

        if (s == NumberStyle.Classic && _bundledFonts is not null && !font.HasCutout)
        {
            var bundled = Path.Combine(_bundledFonts, SafeFile(font.FontId) + ".png");
            if (File.Exists(bundled)) return new NumberLogoResult(bundled, false, false, $"Bundled art · {font.Label}", NumberArtKind.GeneratedFont, font.FontId, font.Label);
        }
        var path = Path.Combine(_cacheRoot, "_fonts", s.ToString().ToLowerInvariant(), SafeFile(font.FontId) + ".png");
        Generate(path, font.CarNumber, s, AccentForFont(font));
        return new NumberLogoResult(path, false, !NumberLogoRenderer.IsRenderable(font.CarNumber), $"Generated {s} art · {font.Label}", NumberArtKind.GeneratedFont, font.FontId, font.Label);
    }

    /// <summary>Team colour for generated font art (stable per team group, so a team's numbers look related).</summary>
    public static SKColor AccentForFont(NumberFont font) => NumberLogoRenderer.AccentFor(font.TeamGroup.Length > 0 ? font.TeamGroup : font.FontId);

    /// <summary>Path of the transparent cutout for a font: loose bundled file, else extracted from the assembly.</summary>
    public string? CutoutPath(string fontId)
    {
        if (_bundledFonts is not null)
        {
            var loose = Path.Combine(_bundledFonts, SafeFile(fontId) + ".png");
            if (File.Exists(loose)) return loose;
        }
        var cached = Path.Combine(_cacheRoot, "_cutouts", SafeFile(fontId) + ".png");
        if (File.Exists(cached)) return cached;
        using var res = typeof(NumberLogoService).Assembly.GetManifestResourceStream("NumberFonts." + fontId + ".png");
        if (res is null) return null;
        lock (_gate)
        {
            if (File.Exists(cached)) return cached;
            Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
            var tmp = cached + ".tmp";
            using (var fs = File.Create(tmp)) res.CopyTo(fs);
            File.Move(tmp, cached, overwrite: true);
        }
        return cached;
    }

    /// <summary>The embedded cutout PNG bytes for a font id, or null.</summary>
    public static byte[]? EmbeddedCutout(string fontId)
    {
        using var res = typeof(NumberLogoService).Assembly.GetManifestResourceStream("NumberFonts." + fontId + ".png");
        if (res is null) return null;
        using var ms = new MemoryStream();
        res.CopyTo(ms);
        return ms.ToArray();
    }

    private void Generate(string path, string carNumber, NumberStyle style, SKColor accent)
    {
        if (File.Exists(path)) return;
        lock (_gate)
        {
            if (File.Exists(path)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var spec = new NumberArtSpec(carNumber, style, accent, SKColors.White);
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, NumberLogoRenderer.RenderPng(spec));
            File.Move(tmp, path, overwrite: true);
        }
    }

    private static void CheckImage(string sourcePng)
    {
        using var test = SKBitmap.Decode(sourcePng);
        if (test is null) throw new InvalidDataException("The selected file is not a readable image.");
    }

    /// <summary>Installs user-supplied (licensed) art for one driver/number/season. The original file is copied, never moved.</summary>
    public string InstallUserArt(NumberLogoRequest r, string sourcePng)
    {
        CheckImage(sourcePng);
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

    /// <summary>Installs user-supplied art for a whole number font (all drivers of that car in its seasons).</summary>
    public string InstallFontArt(string fontId, string sourcePng)
    {
        CheckImage(sourcePng);
        var dest = UserFontArtPath(fontId);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Copy(sourcePng, dest, overwrite: true);
        return dest;
    }

    public void RemoveFontArt(string fontId)
    {
        var p = UserFontArtPath(fontId);
        if (File.Exists(p)) File.Delete(p);
    }

    public bool HasUserFontArt(string fontId) => File.Exists(UserFontArtPath(fontId));

    /// <summary>Deletes cached generated art so it is regenerated (e.g. after a style change).</summary>
    public int ClearGeneratedCache()
    {
        if (!Directory.Exists(_cacheRoot)) return 0;
        var files = Directory.GetFiles(_cacheRoot, "*.png", SearchOption.AllDirectories);
        foreach (var f in files) File.Delete(f);
        return files.Length;
    }

    /// <summary>Exports the resolved art of many driver/number/season associations (series/year/driver/number.png).</summary>
    public int ExportBatch(IEnumerable<NumberLogoRequest> requests, string destinationRoot, NumberStyle style, IProgress<int>? progress = null)
    {
        var n = 0;
        foreach (var r in requests)
        {
            var dest = Path.Combine(destinationRoot, RelativePath(r, NumberStyle.Classic));
            if (File.Exists(dest)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(Get(r, style).Path, dest);
            n++;
            if (n % 100 == 0) progress?.Report(n);
        }
        progress?.Report(n);
        return n;
    }

    /// <summary>
    /// Writes one PNG per number font (FONT_ID.png): the transparent cutout when the database lists one, else
    /// generated art in <paramref name="style"/>. Used to build Assets/NumberFonts and by "Export fonts".
    /// </summary>
    public int ExportFonts(IEnumerable<NumberFont> fonts, string destination, NumberStyle style, bool overwrite = false)
    {
        Directory.CreateDirectory(destination);
        var n = 0;
        foreach (var f in fonts)
        {
            var dest = Path.Combine(destination, SafeFile(f.FontId) + ".png");
            if (!overwrite && File.Exists(dest)) continue;
            var cut = f.HasCutout ? EmbeddedCutout(f.FontId) : null;
            File.WriteAllBytes(dest, cut ?? NumberLogoRenderer.RenderPng(new NumberArtSpec(f.CarNumber, style, AccentForFont(f), SKColors.White)));
            n++;
        }
        return n;
    }
}
