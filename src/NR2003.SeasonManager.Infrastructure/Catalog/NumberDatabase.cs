using System.Globalization;
using System.Text;
using NR2003.SeasonManager.Core.Domain;

namespace NR2003.SeasonManager.Infrastructure.Catalog;

/// <summary>
/// One "number font": the look of one car number for one team over a span of seasons
/// (row of nascar_number_fonts_2006-2026.csv). Every driver who ran that car in those seasons shares it.
/// </summary>
public sealed record NumberFont
{
    public SeriesId Series { get; init; }
    public string CarNumber { get; init; } = "";
    public string FontId { get; init; } = "";
    public string Label { get; init; } = "";
    public string TeamGroup { get; init; } = "";
    public IReadOnlyList<string> TeamNames { get; init; } = [];
    public IReadOnlyList<string> Manufacturers { get; init; } = [];
    public int FirstYear { get; init; }
    public int LastYear { get; init; }
    public string Seasons { get; init; } = "";
    public string MainDrivers { get; init; } = "";
    public string ReliefDrivers { get; init; } = "";
    public string? CutoutUrl { get; init; }
    public string? CutoutSource { get; init; }
    public string? HiResSourcePage { get; init; }
    public string? StyleNotes { get; init; }
    public bool HasCutout => !string.IsNullOrWhiteSpace(CutoutUrl);
    public bool Covers(int year) => year >= FirstYear && year <= LastYear;
    /// <summary>Seasons the cutout fits: the era of the driver its style notes name (narrowed by "fits 2006–2007").</summary>
    public IReadOnlyList<(int From, int To)> CutoutYears { get; init; } = [];
    public bool CutoutFits(int year) => HasCutout && (CutoutYears.Count == 0 ? Covers(year) : CutoutYears.Any(r => year >= r.From && year <= r.To));
    public string CutoutYearsText => string.Join(", ", CutoutYears.Select(r => r.From == r.To ? $"{r.From}" : $"{r.From}–{r.To}"));
}

/// <summary>One driver in one car for one season (row of nascar_number_driver_seasons_2006-2026.csv).</summary>
public sealed record DriverSeasonNumber
{
    public SeriesId Series { get; init; }
    public int Year { get; init; }
    public string CarNumber { get; init; } = "";
    public string FontId { get; init; } = "";
    public string DriverName { get; init; } = "";
    public string DriverKey { get; init; } = "";
    /// <summary>True for the season's main driver of the car; false for relief / part-time drivers.</summary>
    public bool IsMain { get; init; }
    /// <summary>Starts in this car (given for relief / part-time drivers; usually blank for the main driver).</summary>
    public int? Starts { get; init; }
    public string Team { get; init; } = "";
    public string TeamGroup { get; init; } = "";
    public string Manufacturer { get; init; } = "";
    public string Role => IsMain ? "main" : "relief/part";
}

/// <summary>
/// The researched driver / team / number / number-font database for 2006–2026 supplied by the project owner.
/// It is the primary reference for which driver ran which number for which team in a season, and which
/// number art ("font") that car used.
/// </summary>
public sealed class NumberDatabase
{
    public const string DriverSeasonsFile = "nascar_number_driver_seasons_2006-2026.csv";
    public const string FontsFile = "nascar_number_fonts_2006-2026.csv";

    private readonly Dictionary<string, NumberFont> _fonts;
    private readonly Dictionary<(SeriesId, int), List<DriverSeasonNumber>> _bySeason = [];

    public NumberDatabase(IEnumerable<DriverSeasonNumber> rows, IEnumerable<NumberFont> fonts)
    {
        Rows = rows.ToList();
        Fonts = fonts.ToList();
        _fonts = Fonts.GroupBy(f => f.FontId, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var r in Rows)
        {
            if (!_bySeason.TryGetValue((r.Series, r.Year), out var l)) _bySeason[(r.Series, r.Year)] = l = [];
            l.Add(r);
        }
    }

    public static NumberDatabase Empty { get; } = new([], []);

    /// <summary>The same data with driver keys recomputed (the catalog applies its alias table).</summary>
    public NumberDatabase WithKeys(Func<string, string> keyFor) =>
        new(Rows.Select(r => r with { DriverKey = keyFor(r.DriverName) }), Fonts);

    public IReadOnlyList<DriverSeasonNumber> Rows { get; }
    public IReadOnlyList<NumberFont> Fonts { get; }
    public int FirstYear => Rows.Count == 0 ? 0 : Rows.Min(r => r.Year);
    public int LastYear => Rows.Count == 0 ? 0 : Rows.Max(r => r.Year);

    public NumberFont? Font(string? fontId) => fontId is not null && _fonts.TryGetValue(fontId, out var f) ? f : null;

    public IReadOnlyList<DriverSeasonNumber> Season(SeriesId series, int year) =>
        _bySeason.TryGetValue((series, year), out var l) ? l : [];

    public IReadOnlyList<DriverSeasonNumber> ForDriver(SeriesId series, int year, string driverKey) =>
        Season(series, year).Where(r => r.DriverKey == driverKey).ToList();

    public IReadOnlyList<DriverSeasonNumber> ForNumber(SeriesId series, int year, string carNumber)
    {
        var n = DriverNames.CarNumber(carNumber);
        return Season(series, year).Where(r => r.CarNumber == n).ToList();
    }

    /// <summary>
    /// The number font a car used: the season row for this number (the same driver first, then the same team,
    /// then the main driver), else a font of the same series + number whose seasons cover the year.
    /// </summary>
    public NumberFont? FindFont(SeriesId series, int year, string carNumber, string? driverKey = null, string? team = null)
    {
        var n = DriverNames.CarNumber(carNumber);
        if (n.Length == 0) return null;
        var rows = ForNumber(series, year, n);
        var row = rows.FirstOrDefault(r => driverKey is not null && r.DriverKey == driverKey)
                  ?? rows.FirstOrDefault(r => TeamMatches(team, r))
                  ?? rows.FirstOrDefault(r => r.IsMain)
                  ?? rows.FirstOrDefault();
        if (row is not null) return Font(row.FontId);
        var spans = Fonts.Where(f => f.Series == series && f.CarNumber == n && f.Covers(year)).ToList();
        return spans.FirstOrDefault(f => TeamMatches(team, f)) ?? spans.FirstOrDefault();
    }

    // ------------------------------------------------------------------ team matching

    private static readonly string[] TeamNoise = ["racing", "motorsports", "motorsport", "racing team", "team", "inc", "llc", "enterprises", "the"];

    /// <summary>Lower-case alphanumeric tokens of a team name without generic words ("Racing", "Inc.").</summary>
    public static string NormalizeTeam(string? team)
    {
        if (string.IsNullOrWhiteSpace(team)) return "";
        var sb = new StringBuilder();
        foreach (var ch in team.ToLowerInvariant().Replace("&", " and ", StringComparison.Ordinal))
            sb.Append(char.IsLetterOrDigit(ch) ? ch : ' ');
        var tokens = sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => !TeamNoise.Contains(t)).ToList();
        return string.Join(' ', tokens);
    }

    /// <summary>True when two team names plausibly name the same organisation (equal, or one contains the other).</summary>
    public static bool SameTeam(string? a, string? b)
    {
        var x = NormalizeTeam(a);
        var y = NormalizeTeam(b);
        if (x.Length == 0 || y.Length == 0) return false;
        if (x == y) return true;
        return (x.Length >= 3 && y.Contains(x, StringComparison.Ordinal)) || (y.Length >= 3 && x.Contains(y, StringComparison.Ordinal));
    }

    public static bool TeamMatches(string? team, DriverSeasonNumber row) => SameTeam(team, row.Team) || SameTeam(team, row.TeamGroup);

    public static bool TeamMatches(string? team, NumberFont font) => SameTeam(team, font.TeamGroup) || font.TeamNames.Any(t => SameTeam(team, t));

    // ------------------------------------------------------------------ loading

    /// <summary>Maps the CSV's series labels ("Cup", "O'Reilly" for every Busch/Nationwide/Xfinity season, "Truck").</summary>
    public static SeriesId ParseSeries(string s)
    {
        var t = s.Trim().ToLowerInvariant().Replace("'", "", StringComparison.Ordinal).Replace("’", "", StringComparison.Ordinal);
        return SeriesInfo.TryParse(t, out var id) ? id : throw new FormatException($"Unknown series '{s}' in the number database.");
    }

    /// <summary>Reads both CSVs. Driver keys are produced by <paramref name="keyFor"/> so they agree with the catalog.</summary>
    public static NumberDatabase Read(TextReader driverSeasons, TextReader fonts, Func<string, string> keyFor)
    {
        var fontList = new List<NumberFont>();
        foreach (var f in ReadRows(fonts))
        {
            fontList.Add(new NumberFont
            {
                Series = ParseSeries(f["series"]),
                CarNumber = DriverNames.CarNumber(f["number"]),
                FontId = f["font_id"].Trim(),
                Label = f["font_label"],
                TeamGroup = f["team_group"],
                TeamNames = SplitList(f["team_names_used"]),
                Manufacturers = SplitList(f["manufacturers"]),
                FirstYear = Int(f["first_year"]) ?? 0,
                LastYear = Int(f["last_year"]) ?? 0,
                Seasons = f["seasons"],
                MainDrivers = f["main_drivers"],
                ReliefDrivers = f["relief_drivers_year_starts"],
                CutoutUrl = Blank(f.GetValueOrDefault("transparent_cutout_url")),
                CutoutSource = Blank(f.GetValueOrDefault("cutout_source")),
                HiResSourcePage = Blank(f.GetValueOrDefault("hi_res_source_page_unverified")),
                StyleNotes = Blank(f.GetValueOrDefault("style_notes")),
            });
            fontList[^1] = fontList[^1] with { CutoutYears = fontList[^1].HasCutout ? CutoutEra(fontList[^1].MainDrivers, fontList[^1].StyleNotes) : [] };
        }
        var rows = new List<DriverSeasonNumber>();
        foreach (var r in ReadRows(driverSeasons))
        {
            var name = r["driver"].Trim();
            if (name.Length == 0) continue;
            rows.Add(new DriverSeasonNumber
            {
                Series = ParseSeries(r["series"]),
                Year = Int(r["year"]) ?? throw new FormatException($"Bad year '{r["year"]}'"),
                CarNumber = DriverNames.CarNumber(r["number"]),
                FontId = r["font_id"].Trim(),
                DriverName = name,
                DriverKey = keyFor(name),
                IsMain = r["role"].Trim().Equals("main", StringComparison.OrdinalIgnoreCase),
                Starts = Int(r["starts_in_car"]),
                Team = r["team"].Trim(),
                TeamGroup = r["team_group"].Trim(),
                Manufacturer = r["manufacturer"].Trim(),
            });
        }
        return new NumberDatabase(rows, fontList);
    }

    private static readonly System.Text.RegularExpressions.Regex DriverSpan = new(@"([^;()]+?)\s*\(([^)]*)\)", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex YearRange = new(@"(\d{4})(?:\s*[–-]\s*(\d{4}))?", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex ExplicitFit = new(@"(?:fits|so)\s+(\d{4})\s*[–-]\s*(\d{4})", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// The seasons a font's cutout fits. main_drivers reads "Kasey Kahne (2006–2010); Marcos Ambrose (2011–2014)";
    /// the cutout belongs to the main driver its style notes name (else the first one listed), and an explicit
    /// "fits 2006–2007" / "so 2006–2007" in the notes narrows that further.
    /// </summary>
    public static IReadOnlyList<(int From, int To)> CutoutEra(string mainDrivers, string? notes)
    {
        var drivers = DriverSpan.Matches(mainDrivers)
            .Select(m => (Name: m.Groups[1].Value.Trim(), Years: YearRange.Matches(m.Groups[2].Value)
                .Select(y => (From: int.Parse(y.Groups[1].Value, CultureInfo.InvariantCulture), To: int.Parse(y.Groups[2].Success ? y.Groups[2].Value : y.Groups[1].Value, CultureInfo.InvariantCulture))).ToList()))
            .Where(d => d.Years.Count > 0).ToList();
        if (drivers.Count == 0) return [];
        var n = notes ?? "";
        static string Surname(string name) => name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => t.Length > 3 && t != "Jr.").LastOrDefault() ?? name;
        int Mention(string name)
        {
            var i = n.IndexOf(name, StringComparison.OrdinalIgnoreCase);
            return i >= 0 ? i : n.IndexOf(Surname(name), StringComparison.OrdinalIgnoreCase);
        }
        // the driver the notes mention first (e.g. "#19 style used by Jeremy Mayfield; may not match Elliott Sadler's")
        var pick = drivers.Select(d => (d, At: Mention(d.Name))).Where(x => x.At >= 0).OrderBy(x => x.At).Select(x => x.d).FirstOrDefault();
        var years = (pick.Name is null ? drivers[0] : pick).Years;
        if (ExplicitFit.Match(n) is { Success: true } fit)
        {
            int a = int.Parse(fit.Groups[1].Value, CultureInfo.InvariantCulture), b = int.Parse(fit.Groups[2].Value, CultureInfo.InvariantCulture);
            List<(int From, int To)> Narrow(List<(int From, int To)> ys) => ys.Select(r => (From: Math.Max(r.From, a), To: Math.Min(r.To, b))).Where(r => r.From <= r.To).ToList();
            var narrowed = Narrow(years);
            // the explicit years win over a name match (e.g. "Dale Jr. ... (fits 2006–2007); the 2008 Martin #8 may differ")
            if (narrowed.Count == 0) narrowed = drivers.Select(d => Narrow(d.Years)).FirstOrDefault(x => x.Count > 0) ?? [(a, b)];
            years = narrowed;
        }
        return years;
    }

    private static IEnumerable<Dictionary<string, string>> ReadRows(TextReader reader)
    {
        var headerLine = reader.ReadLine();
        if (headerLine is null) yield break;
        var header = Csv.SplitLine(headerLine).Select(h => h.Trim().TrimStart('﻿').ToLowerInvariant()).ToList();
        string? line;
        while ((line = ReadRecord(reader)) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var f = Csv.SplitLine(line);
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < header.Count; i++) d[header[i]] = i < f.Count ? f[i] : "";
            yield return d;
        }
    }

    /// <summary>Reads one CSV record, joining physical lines while a quoted field is open.</summary>
    private static string? ReadRecord(TextReader reader)
    {
        var line = reader.ReadLine();
        if (line is null) return null;
        while (line.Count(c => c == '"') % 2 == 1)
        {
            var next = reader.ReadLine();
            if (next is null) break;
            line += "\n" + next;
        }
        return line;
    }

    private static IReadOnlyList<string> SplitList(string s) =>
        s.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static int? Int(string? s) => int.TryParse(s?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
