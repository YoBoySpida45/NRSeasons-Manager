namespace NR2003.SeasonManager.Core.Domain;

/// <summary>
/// Stable national-series identifiers. The second tier is always <see cref="Nxs"/> regardless of the
/// title sponsor of the year (Busch / Nationwide / Xfinity / O'Reilly).
/// </summary>
public enum SeriesId
{
    Cup,
    Nxs,
    Truck,
}

public static class SeriesInfo
{
    public static IReadOnlyList<SeriesId> All { get; } = [SeriesId.Cup, SeriesId.Nxs, SeriesId.Truck];

    public static string Code(this SeriesId series) => series switch
    {
        SeriesId.Cup => "cup",
        SeriesId.Nxs => "nxs",
        SeriesId.Truck => "truck",
        _ => throw new ArgumentOutOfRangeException(nameof(series)),
    };

    public static SeriesId Parse(string code) => TryParse(code, out var s)
        ? s
        : throw new FormatException($"Unknown series id '{code}'. Expected cup, nxs or truck.");

    public static bool TryParse(string? code, out SeriesId series)
    {
        switch (code?.Trim().ToLowerInvariant())
        {
            case "cup": series = SeriesId.Cup; return true;
            case "nxs": case "xfinity": case "busch": case "nationwide": case "oreilly": series = SeriesId.Nxs; return true;
            case "truck": case "trucks": series = SeriesId.Truck; return true;
            default: series = default; return false;
        }
    }

    /// <summary>Historically correct series branding for a championship year.</summary>
    public static string OfficialName(SeriesId series, int year) => series switch
    {
        SeriesId.Cup => year switch
        {
            <= 1970 => "NASCAR Grand National Series",
            <= 2003 => "NASCAR Winston Cup Series",
            <= 2007 => "NASCAR Nextel Cup Series",
            <= 2016 => "NASCAR Sprint Cup Series",
            <= 2019 => "Monster Energy NASCAR Cup Series",
            _ => "NASCAR Cup Series",
        },
        SeriesId.Nxs => year switch
        {
            <= 2007 => "NASCAR Busch Series",
            <= 2014 => "NASCAR Nationwide Series",
            <= 2025 => "NASCAR Xfinity Series",
            _ => "NASCAR O'Reilly Auto Parts Series",
        },
        SeriesId.Truck => year switch
        {
            <= 1996 => "NASCAR SuperTruck Series",
            <= 2008 => "NASCAR Craftsman Truck Series",
            <= 2018 => "NASCAR Camping World Truck Series",
            2019 => "NASCAR Gander Outdoors Truck Series",
            2020 => "NASCAR Gander RV & Outdoors Truck Series",
            <= 2022 => "NASCAR Camping World Truck Series",
            _ => "NASCAR Craftsman Truck Series",
        },
        _ => throw new ArgumentOutOfRangeException(nameof(series)),
    };

    /// <summary>Short sponsor/era tag used in badges such as <c>CUP / 2016 SPRINT</c>.</summary>
    public static string EraTag(SeriesId series, int year) => series switch
    {
        SeriesId.Cup => year switch
        {
            <= 2003 => "WINSTON",
            <= 2007 => "NEXTEL",
            <= 2016 => "SPRINT",
            <= 2019 => "MONSTER",
            _ => "CUP",
        },
        SeriesId.Nxs => year switch
        {
            <= 2007 => "BUSCH",
            <= 2014 => "NATIONWIDE",
            <= 2025 => "XFINITY",
            _ => "O'REILLY",
        },
        SeriesId.Truck => year switch
        {
            <= 2008 => "CRAFTSMAN",
            <= 2018 => "CAMPING WORLD",
            <= 2020 => "GANDER",
            <= 2022 => "CAMPING WORLD",
            _ => "CRAFTSMAN",
        },
        _ => "",
    };

    public static string Badge(SeriesId series, int year) => $"{series.Code().ToUpperInvariant()} / {year} {EraTag(series, year)}";

    public static string ShortName(SeriesId series) => series switch
    {
        SeriesId.Cup => "Cup",
        SeriesId.Nxs => "NXS",
        SeriesId.Truck => "Truck",
        _ => series.ToString(),
    };
}
