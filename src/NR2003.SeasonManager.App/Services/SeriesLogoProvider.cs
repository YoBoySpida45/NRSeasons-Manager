using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NR2003.SeasonManager.Core.Domain;

namespace NR2003.SeasonManager.App.Services;

public sealed record SeriesLogoInfo(string File, string? Series, int? FromYear, int? ToYear, string SourceTitle, string SourcePage, string License, string Author, bool FairUse, string Note, bool LightBackground = false)
{
    public string SeriesText => Series switch { "cup" => "Cup Series", "nxs" => "Xfinity / NXS", "truck" => "Truck Series", null or "" => "NASCAR", var x => x };
    public string YearsText => FromYear is int f && ToYear is int t ? (f == t ? $"{f}" : $"{f}–{t}") : "brand mark";
}

/// <summary>
/// Series logos ship twice: as loose PNGs + manifest.json in SeriesLogos/ beside the exe (replaceable by the
/// user) and compiled into the exe as WPF resources (fallback when the folder is missing).
/// </summary>
public sealed class SeriesLogoProvider
{
    private readonly Dictionary<string, ImageSource?> _cache = new();
    public string Folder { get; } = Path.Combine(AppContext.BaseDirectory, "SeriesLogos");
    public IReadOnlyList<SeriesLogoInfo> Logos { get; }
    public IReadOnlyList<string> MissingNotes { get; }

    public SeriesLogoProvider()
    {
        var logos = new List<SeriesLogoInfo>();
        var missing = new List<string>();
        try
        {
            using var stream = OpenManifest();
            if (stream is not null)
            {
                using var doc = JsonDocument.Parse(stream);
                foreach (var l in doc.RootElement.GetProperty("logos").EnumerateArray())
                {
                    int? Int(string n) => l.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
                    string Str(string n) => l.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                    logos.Add(new SeriesLogoInfo(Str("file"), Str("series") is { Length: > 0 } s ? s : null, Int("fromYear"), Int("toYear"),
                        Str("sourceTitle"), Str("sourcePage"), Str("license"), Str("author"), l.TryGetProperty("fairUse", out var f) && f.GetBoolean(), Str("note"), Str("background") == "light"));
                }
                if (doc.RootElement.TryGetProperty("missing", out var m))
                    foreach (var x in m.EnumerateArray())
                        missing.Add($"{x.GetProperty("name").GetString()} ({x.GetProperty("fromYear").GetInt32()}–{x.GetProperty("toYear").GetInt32()}): {x.GetProperty("reason").GetString()}");
            }
        }
        catch { /* logos are decorative; never block start-up */ }
        Logos = logos.Where(l => Load(l.File) is not null).ToList();
        MissingNotes = missing;
    }

    private Stream? OpenManifest()
    {
        var path = Path.Combine(Folder, "manifest.json");
        if (File.Exists(path)) return File.OpenRead(path);
        try { return System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/SeriesLogos/manifest.json"))?.Stream; }
        catch { return null; }
    }

    public ImageSource? For(SeriesId series, int year)
    {
        var code = series.Code();
        var info = Logos.FirstOrDefault(l => l.Series == code && l.FromYear <= year && year <= l.ToYear);
        return info is null ? null : Load(info.File);
    }

    public SeriesLogoInfo? InfoFor(SeriesId series, int year)
    {
        var code = series.Code();
        return Logos.FirstOrDefault(l => l.Series == code && l.FromYear <= year && year <= l.ToYear);
    }

    public ImageSource? Brand => Load("nascar_classic.png");

    public ImageSource? Load(string file)
    {
        if (_cache.TryGetValue(file, out var cached)) return cached;
        ImageSource? img = null;
        try
        {
            var path = Path.Combine(Folder, file);
            if (File.Exists(path)) img = ImageLoader.FromFile(path);
            else img = ImageLoader.FromPack($"pack://application:,,,/SeriesLogos/{file}");
        }
        catch { img = null; }
        _cache[file] = img;
        return img;
    }
}

public static class ImageLoader
{
    public static BitmapImage? FromFile(string path, int decodeWidth = 0)
    {
        if (!File.Exists(path)) return null;
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad; // never keep the file locked
        bi.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
        bi.UriSource = new Uri(path, UriKind.Absolute);
        if (decodeWidth > 0) bi.DecodePixelWidth = decodeWidth;
        bi.EndInit();
        bi.Freeze();
        return bi;
    }

    public static BitmapImage? FromPack(string uri)
    {
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.UriSource = new Uri(uri, UriKind.Absolute);
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch { return null; }
    }
}
