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
    /// <summary>True for fonts added from the number-artwork CSV (cars the fonts CSV does not list).</summary>
    public bool FromArtworkCsv => FontId.StartsWith("ART-", StringComparison.Ordinal);

    /// <summary>A season of this font that has real art (for showing the font without a season), or null.</summary>
    public int? ArtYearHint(NumberDatabase db) =>
        db.ArtForFont(this).SelectMany(a => a.Years).Where(Covers).Order().Cast<int?>().FirstOrDefault();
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
    /// <summary>"seasons" (the driver-seasons CSV) or "artwork_csv" (a candidate from the number-artwork CSV, unverified).</summary>
    public string Source { get; init; } = SeasonsSource;
    public bool IsCandidate => Source == ArtworkCsvSource;
    public string Role => IsCandidate ? "candidate" : IsMain ? "main" : "relief/part";

    public const string SeasonsSource = "seasons";
    public const string ArtworkCsvSource = "artwork_csv";
}

/// <summary>One researched number design (row of nascar_number_artwork_partial_2007-2026.csv).</summary>
public sealed record NumberDesign
{
    public string RecordId { get; init; } = "";
    public SeriesId Series { get; init; }
    public string CarNumber { get; init; } = "";
    public string Team { get; init; } = "";
    public int ReferenceYear { get; init; }
    public string Label { get; init; } = "";
    public string Candidates { get; init; } = "";
    public string AssignmentStatus { get; init; } = "";
    public string? DirectPngUrl { get; init; }
    public string? ArtworkSourceUrl { get; init; }
    public string? NumberSetArchiveUrl { get; init; }
    public string? SeasonArtworkIndex { get; init; }
    public string? DriverReferenceUrl { get; init; }
    public string AssetStatus { get; init; } = "";
    public string? Notes { get; init; }
    /// <summary>The number font this design belongs to (an existing font, or one added for it: ART-...).</summary>
    public string FontId { get; init; } = "";
}

/// <summary>One real number image shipped with the app (row of number_art_manifest.csv, PNG embedded as NumberArt.ID.png).</summary>
public sealed record NumberArtwork
{
    public string ArtId { get; init; } = "";
    public SeriesId Series { get; init; }
    public string CarNumber { get; init; } = "";
    public string Team { get; init; } = "";
    /// <summary>Year the design is labelled with (file name / number-set title).</summary>
    public int DesignYear { get; init; }
    /// <summary>Seasons a season-by-season archive shows this image for (empty for number sets).</summary>
    public IReadOnlyList<int> Seasons { get; init; } = [];
    public string Variant { get; init; } = "";
    /// <summary>asphaltarchives, bigevilracing or artwork_csv.</summary>
    public string Source { get; init; } = "";
    public string Title { get; init; } = "";
    public string ImageUrl { get; init; } = "";
    public string PageUrl { get; init; } = "";

    public string SourceLabel => Source switch
    {
        "asphaltarchives" => "The Asphalt Archives",
        "bigevilracing" => "Big Evil Racing number set",
        "artwork_csv" => "Number-artwork CSV",
        _ => Source,
    };

    /// <summary>Years this image is known for: its archive seasons, else its design year.</summary>
    public IEnumerable<int> Years => Seasons.Count > 0 ? Seasons : [DesignYear];

    public string YearsText => Seasons.Count == 0 ? DesignYear.ToString(CultureInfo.InvariantCulture) : SpanText(Seasons);

    internal static string SpanText(IEnumerable<int> years)
    {
        var parts = new List<string>();
        foreach (var run in years.Distinct().Order().Aggregate(new List<List<int>>(), (acc, y) =>
                 {
                     if (acc.Count > 0 && acc[^1][^1] == y - 1) acc[^1].Add(y); else acc.Add([y]);
                     return acc;
                 }))
            parts.Add(run.Count == 1 ? $"{run[0]}" : $"{run[0]}–{run[^1]}");
        return string.Join(", ", parts);
    }
}

/// <summary>How a real number image was chosen for a car.</summary>
public enum ArtMatch
{
    /// <summary>The archive shows this image for this car number in this exact season.</summary>
    Season,
    /// <summary>The same team's design of this number (the nearest design year).</summary>
    Team,
    /// <summary>Another team's art for the same number (only when the car's own is missing).</summary>
    Borrowed,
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
    public const string ArtworkFile = "nascar_number_artwork_partial_2007-2026.csv";
    public const string ArtManifestFile = "number_art_manifest.csv";

    private readonly Dictionary<string, NumberFont> _fonts;
    private readonly Dictionary<(SeriesId, int), List<DriverSeasonNumber>> _bySeason = [];
    private readonly Dictionary<(SeriesId, string), List<NumberArtwork>> _artByNumber = [];
    private readonly Dictionary<string, List<NumberArtwork>> _artByBareNumber = [];

    public NumberDatabase(IEnumerable<DriverSeasonNumber> rows, IEnumerable<NumberFont> fonts, IEnumerable<NumberDesign>? designs = null, IEnumerable<NumberArtwork>? artworks = null)
    {
        Rows = rows.ToList();
        Fonts = fonts.ToList();
        Designs = (designs ?? []).ToList();
        Artworks = (artworks ?? []).ToList();
        _fonts = Fonts.GroupBy(f => f.FontId, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var r in Rows)
        {
            if (!_bySeason.TryGetValue((r.Series, r.Year), out var l)) _bySeason[(r.Series, r.Year)] = l = [];
            l.Add(r);
        }
        foreach (var a in Artworks)
        {
            if (!_artByNumber.TryGetValue((a.Series, a.CarNumber), out var l)) _artByNumber[(a.Series, a.CarNumber)] = l = [];
            l.Add(a);
            if (!_artByBareNumber.TryGetValue(a.CarNumber, out var b)) _artByBareNumber[a.CarNumber] = b = [];
            b.Add(a);
        }
    }

    public static NumberDatabase Empty { get; } = new([], []);

    /// <summary>The same data with driver keys recomputed (the catalog applies its alias table).</summary>
    public NumberDatabase WithKeys(Func<string, string> keyFor) =>
        new(Rows.Select(r => r with { DriverKey = keyFor(r.DriverName) }), Fonts, Designs, Artworks);

    public IReadOnlyList<DriverSeasonNumber> Rows { get; }
    public IReadOnlyList<NumberFont> Fonts { get; }
    /// <summary>Designs from the number-artwork CSV.</summary>
    public IReadOnlyList<NumberDesign> Designs { get; }
    /// <summary>Real number images shipped with the app.</summary>
    public IReadOnlyList<NumberArtwork> Artworks { get; }

    public IReadOnlyList<NumberArtwork> ArtFor(SeriesId series, string carNumber) =>
        _artByNumber.TryGetValue((series, DriverNames.CarNumber(carNumber)), out var l) ? l : [];

    public IReadOnlyList<NumberDesign> DesignsFor(NumberFont font) => Designs.Where(d => d.FontId == font.FontId).ToList();

    /// <summary>
    /// Real images of a font's car: archive images for seasons the font covers, and the team's number-set /
    /// CSV designs dated inside the font's seasons; failing both, the team's designs of the number from any year.
    /// </summary>
    public IReadOnlyList<NumberArtwork> ArtForFont(NumberFont font)
    {
        var all = ArtFor(font.Series, font.CarNumber);
        var mine = all.Where(a => a.Seasons.Count > 0 ? a.Seasons.Any(font.Covers) : TeamMatches(a.Team, font) && font.Covers(a.DesignYear)).ToList();
        if (mine.Count == 0) mine = all.Where(a => TeamMatches(a.Team, font)).ToList();
        return mine.OrderBy(a => a.Years.Min()).ThenBy(a => a.Variant, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The real image for a car: the archive's image for this exact season; else the team's design of this number
    /// nearest the season (latest at or before it, else the next one; designs inside the font's seasons first);
    /// else, when <paramref name="allowBorrowed"/>, another team's image of the same number (same series first).
    /// </summary>
    public (NumberArtwork Art, ArtMatch Match)? FindArt(SeriesId series, int year, string carNumber, string? team, NumberFont? font, bool allowBorrowed = true)
    {
        var n = DriverNames.CarNumber(carNumber);
        if (n.Length == 0) return null;
        var list = ArtFor(series, n);
        bool TeamOk(NumberArtwork a) => (font is not null && TeamMatches(a.Team, font)) || SameTeam(a.Team, team);
        static int SourceRank(NumberArtwork a) => a.Source switch { "asphaltarchives" => 0, "artwork_csv" => 1, _ => 2 };
        static int VariantRank(NumberArtwork a) => a.Variant.Length == 0 ? 0 : a.Variant.Contains("prelim", StringComparison.OrdinalIgnoreCase) ? 2 : 1;

        // a number belongs to one car per season, so the archive's image for this season is the car's art
        var exact = list.Where(a => a.Seasons.Contains(year)).OrderByDescending(TeamOk).ThenBy(VariantRank).ThenBy(SourceRank).FirstOrDefault();
        if (exact is not null) return (exact, ArtMatch.Season);

        // distance: designs at or before the season first (nearest), then later ones
        static int Distance(NumberArtwork a, int y)
        {
            var before = a.Years.Where(x => x <= y).DefaultIfEmpty(int.MinValue).Max();
            return before != int.MinValue ? y - before : 1000 + a.Years.Min() - y;
        }
        var own = list.Where(TeamOk)
            .OrderByDescending(a => font is not null && a.Years.Any(font.Covers))
            .ThenBy(a => Distance(a, year)).ThenBy(VariantRank).ThenBy(SourceRank).FirstOrDefault();
        if (own is not null) return (own, ArtMatch.Team);
        if (!allowBorrowed) return null;

        var other = list.OrderBy(a => Math.Abs(a.Years.OrderBy(x => Math.Abs(x - year)).First() - year)).ThenBy(VariantRank).ThenBy(SourceRank).FirstOrDefault()
                    ?? (_artByBareNumber.TryGetValue(n, out var any) ? any.OrderBy(a => Math.Abs(a.Years.OrderBy(x => Math.Abs(x - year)).First() - year)).ThenBy(VariantRank).ThenBy(SourceRank).FirstOrDefault() : null);
        return other is null ? null : (other, ArtMatch.Borrowed);
    }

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
        var paren = t.IndexOf('(', StringComparison.Ordinal);
        if (paren > 0) t = t[..paren].Trim(); // "O'Reilly (Busch/Nationwide/Xfinity)"
        return SeriesInfo.TryParse(t, out var id) ? id : throw new FormatException($"Unknown series '{s}' in the number database.");
    }

    /// <summary>
    /// A shared entry such as "8/33" (two RCR cars whose drivers swap) is one row per real number, each with its own
    /// font id, so "8/33" never collapses into car "833". A plain number passes through unchanged.
    /// </summary>
    internal static IEnumerable<(string Number, string FontId)> SplitShared(string rawNumber, string rawFontId)
    {
        var fontId = rawFontId.Trim();
        var parts = rawNumber.Split(['/', '&'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(DriverNames.CarNumber).Where(n => n.Length > 0).Distinct().ToList();
        if (parts.Count <= 1) { yield return (DriverNames.CarNumber(rawNumber), fontId); yield break; }
        foreach (var n in parts) yield return (n, $"{fontId}:{n}");
    }

    /// <summary>
    /// Reads the CSVs. Driver keys are produced by <paramref name="keyFor"/> so they agree with the catalog.
    /// <paramref name="artwork"/> (number-artwork CSV) adds designs, fonts for cars the fonts CSV lacks and candidate
    /// drivers for seasons where the driver-seasons CSV has no row for that number; <paramref name="artManifest"/>
    /// lists the real number images shipped with the app.
    /// </summary>
    public static NumberDatabase Read(TextReader driverSeasons, TextReader fonts, Func<string, string> keyFor, TextReader? artwork = null, TextReader? artManifest = null)
    {
        var fontList = new List<NumberFont>();
        foreach (var f in ReadRows(fonts))
        foreach (var (number, fontId) in SplitShared(f["number"], f["font_id"]))
        {
            fontList.Add(new NumberFont
            {
                Series = ParseSeries(f["series"]),
                CarNumber = number,
                FontId = fontId,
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
            foreach (var (number, fontId) in SplitShared(r["number"], r["font_id"]))
            rows.Add(new DriverSeasonNumber
            {
                Series = ParseSeries(r["series"]),
                Year = Int(r["year"]) ?? throw new FormatException($"Bad year '{r["year"]}'"),
                CarNumber = number,
                FontId = fontId,
                DriverName = name,
                DriverKey = keyFor(name),
                IsMain = r["role"].Trim().Equals("main", StringComparison.OrdinalIgnoreCase),
                Starts = Int(r["starts_in_car"]),
                Team = r["team"].Trim(),
                TeamGroup = r["team_group"].Trim(),
                Manufacturer = r["manufacturer"].Trim(),
            });
        }
        var designs = new List<NumberDesign>();
        if (artwork is not null) AddArtworkCsv(ReadRows(artwork).ToList(), fontList, rows, designs, keyFor);
        var art = new List<NumberArtwork>();
        if (artManifest is not null)
            foreach (var a in ReadRows(artManifest))
                art.Add(new NumberArtwork
                {
                    ArtId = a["art_id"].Trim(),
                    Series = ParseSeries(a["series"]),
                    CarNumber = DriverNames.CarNumber(a["number"]),
                    Team = a["team"].Trim(),
                    DesignYear = Int(a["design_year"]) ?? 0,
                    Seasons = a["seasons"].Split(';', StringSplitOptions.RemoveEmptyEntries).Select(x => Int(x)).OfType<int>().ToList(),
                    Variant = a["variant"].Trim(),
                    Source = a["source"].Trim(),
                    Title = a["title"].Trim(),
                    ImageUrl = a["image_url"].Trim(),
                    PageUrl = a["page_url"].Trim(),
                });
        return new NumberDatabase(rows, fontList, designs, art);
    }

    private static readonly System.Text.RegularExpressions.Regex CandidateSpan = new(@"([^;()]+?)\s*\(([^)]*)\)", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>"Regan Smith (2008)", "David Reutimann (2007; 2009–2011)", "Kyle Busch (2023–2025, partial 2026)" → name, year, partial.</summary>
    public static IEnumerable<(string Name, int Year, bool Partial)> ParseCandidates(string text)
    {
        foreach (System.Text.RegularExpressions.Match m in CandidateSpan.Matches(text))
        {
            var name = m.Groups[1].Value.Trim().TrimStart(',', ';').Trim();
            if (name.Length == 0) continue;
            foreach (var part in m.Groups[2].Value.Split([';', ','], StringSplitOptions.RemoveEmptyEntries))
            {
                var partial = part.Contains("partial", StringComparison.OrdinalIgnoreCase);
                foreach (System.Text.RegularExpressions.Match y in YearRange.Matches(part))
                {
                    var a = int.Parse(y.Groups[1].Value, CultureInfo.InvariantCulture);
                    var b = y.Groups[2].Success ? int.Parse(y.Groups[2].Value, CultureInfo.InvariantCulture) : a;
                    for (var year = a; year <= b && b - a < 40; year++) yield return (name, year, partial);
                }
            }
        }
    }

    private static void AddArtworkCsv(List<Dictionary<string, string>> records, List<NumberFont> fonts, List<DriverSeasonNumber> rows, List<NumberDesign> designs, Func<string, string> keyFor)
    {
        var seasonNumbers = rows.Select(r => (r.Series, r.Year, r.CarNumber)).ToHashSet();
        var parsed = records.Select(r => new NumberDesign
        {
            RecordId = r["record_id"].Trim(),
            Series = ParseSeries(r["series"]),
            CarNumber = DriverNames.CarNumber(r["number"]),
            Team = r["team"].Trim(),
            ReferenceYear = Int(r["artwork_reference_year"]) ?? 0,
            Label = r["design_label"].Trim(),
            Candidates = r["candidate_full_time_driver_assignments"].Trim(),
            AssignmentStatus = r["driver_assignment_status"].Trim(),
            DirectPngUrl = Blank(r.GetValueOrDefault("direct_png_url")),
            ArtworkSourceUrl = Blank(r.GetValueOrDefault("artwork_source_or_lookup_url")),
            NumberSetArchiveUrl = Blank(r.GetValueOrDefault("number_set_archive_url")),
            SeasonArtworkIndex = Blank(r.GetValueOrDefault("cup_season_artwork_index")),
            DriverReferenceUrl = Blank(r.GetValueOrDefault("driver_reference_or_lookup_url")),
            AssetStatus = r.GetValueOrDefault("asset_status")?.Trim() ?? "",
            Notes = Blank(r.GetValueOrDefault("notes")),
        }).Where(d => d.CarNumber.Length > 0 && d.ReferenceYear > 0).ToList();

        NumberFont? Covering(SeriesId series, string number, string team, int year) =>
            fonts.FirstOrDefault(f => f.Series == series && f.CarNumber == number && f.Covers(year) && TeamMatches(team, f));

        // designs whose car (series + number + team + year) the fonts CSV does not have become new fonts, one per team and number
        foreach (var g in parsed.Where(d => Covering(d.Series, d.CarNumber, d.Team, d.ReferenceYear) is null)
                     .GroupBy(d => (d.Series, d.CarNumber, Team: NormalizeTeam(d.Team))))
        {
            var years = g.SelectMany(d => ParseCandidates(d.Candidates).Select(c => c.Year).Append(d.ReferenceYear))
                .Where(y => y >= 2006 && y <= 2026 && Covering(g.Key.Series, g.Key.CarNumber, g.First().Team, y) is null)
                .Append(g.Min(d => d.ReferenceYear)).Distinct().Order().ToList();
            var first = g.OrderBy(d => d.ReferenceYear).First();
            var code = g.Key.Series switch { SeriesId.Cup => "CUP", SeriesId.Nxs => "OREILLY", _ => "TRUCK" };
            var initials = new string(first.Team.Split([' ', '/', '-'], StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).Select(w => char.ToUpperInvariant(w[0])).Take(5).ToArray());
            fonts.Add(new NumberFont
            {
                Series = g.Key.Series,
                CarNumber = g.Key.CarNumber,
                FontId = $"ART-{code}-{g.Key.CarNumber}-{initials}-{years[0]}",
                Label = $"#{g.Key.CarNumber} {first.Team} {NumberArtwork.SpanText(years)}",
                TeamGroup = first.Team,
                TeamNames = g.Select(d => d.Team).Distinct().ToList(),
                FirstYear = years[0],
                LastYear = years[^1],
                Seasons = string.Join(";", years),
                MainDrivers = string.Join("; ", g.Select(d => d.Candidates).Where(c => c.Length > 0).Distinct()),
                StyleNotes = $"Added from the number-artwork CSV ({string.Join(", ", g.Select(d => d.RecordId))}); not in the fonts CSV."
                             + (string.Join(" ", g.Select(d => d.Notes).OfType<string>().Distinct()) is { Length: > 0 } n ? " " + n : ""),
            });
        }

        foreach (var d in parsed)
        {
            var font = Covering(d.Series, d.CarNumber, d.Team, d.ReferenceYear);
            designs.Add(d with { FontId = font?.FontId ?? "" });
            // candidate drivers fill seasons in which the driver-seasons CSV lists no driver for this number
            foreach (var (name, year, partial) in ParseCandidates(d.Candidates))
            {
                if (year < 2006 || year > 2026 || seasonNumbers.Contains((d.Series, year, d.CarNumber))) continue;
                if (rows.Any(r => r.Series == d.Series && r.Year == year && r.CarNumber == d.CarNumber && r.DriverKey == keyFor(name))) continue;
                rows.Add(new DriverSeasonNumber
                {
                    Series = d.Series,
                    Year = year,
                    CarNumber = d.CarNumber,
                    FontId = (Covering(d.Series, d.CarNumber, d.Team, year) ?? font)?.FontId ?? "",
                    DriverName = name,
                    DriverKey = keyFor(name),
                    IsMain = !partial,
                    Team = d.Team,
                    TeamGroup = d.Team,
                    Source = DriverSeasonNumber.ArtworkCsvSource,
                });
            }
        }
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
