using System.Globalization;
using System.IO.Compression;
using System.Text;
using NR2003.SeasonManager.Core.Domain;

namespace NR2003.SeasonManager.Infrastructure.Catalog;

/// <summary>One driver in one car at one race (race-level reference data).</summary>
public sealed record CatalogEntry(SeriesId Series, int Year, int Race, string CarNumber, string DriverName, string DriverKey, string? Team, string Source);

/// <summary>A (series, season, driver, car number) association with the races it covers.</summary>
public sealed record NumberAssociation
{
    public SeriesId Series { get; init; }
    public int Year { get; init; }
    public string DriverKey { get; init; } = "";
    public string DriverName { get; init; } = "";
    public string CarNumber { get; init; } = "";
    public int Races { get; init; }
    public IReadOnlyList<int> RaceIndexes { get; init; } = [];
    public IReadOnlyList<string> Teams { get; init; } = [];
    /// <summary>number_db, number_db+race_data, race_data, seed, race_data+seed (each may end in +seed).</summary>
    public string Source { get; init; } = "";
    /// <summary>researched (number database), high (race-level data), seed-only, user.</summary>
    public string Confidence { get; init; } = "";
    public string SourceUrl { get; init; } = "";
    /// <summary>Number font (team number art for a span of seasons) from the number database, when known.</summary>
    public string? FontId { get; init; }
    /// <summary>main / relief/part from the number database; empty when the row comes only from race data.</summary>
    public string Role { get; init; } = "";
    /// <summary>Starts in this car according to the number database (blank for most main drivers).</summary>
    public int? Starts { get; init; }
    public string? TeamGroup { get; init; }
    public string? Manufacturer { get; init; }
    public bool InNumberDatabase => Source.StartsWith("number_db", StringComparison.Ordinal);
    public bool IsMain => Role == "main";
    /// <summary>How much of the season this association covers, for ordering rosters (race count, else role / starts).</summary>
    public int Weight => Races > 0 ? Races : IsMain ? 30 : Starts ?? 0;
    public int FirstRace => RaceIndexes.Count == 0 ? 0 : RaceIndexes[0];
    public int LastRace => RaceIndexes.Count == 0 ? 0 : RaceIndexes[^1];
}

public sealed record SeedAssociation(SeriesId Series, int Year, string DriverName, string CarNumber, string SourceUrl, string Provenance);

public sealed record CatalogStats(int Entries, int Associations, int Drivers, int SeasonsCovered, int SeedRows, int SeedVerified, int SeedUnverified, IReadOnlyDictionary<string, int> AssociationsBySeries, int FirstYear, int LastYear,
    int NumberDbRows = 0, int NumberFonts = 0, int NumberFontCutouts = 0, int RaceDataOnly = 0);

/// <summary>
/// Read-only historical driver/number reference. Never the authority for scoring; numbers are always
/// associated with series + year (+ race), never permanently with a person.
/// </summary>
public sealed class DriverCatalog
{
    public const string RaceDataUrl = "https://kylegrealis.github.io/nascaR.data/";
    private readonly List<CatalogEntry> _entries;
    private readonly Dictionary<(SeriesId, int), List<NumberAssociation>> _bySeason = [];
    private readonly Dictionary<string, List<NumberAssociation>> _byDriver = [];
    private readonly Dictionary<string, string> _displayNames = [];
    private readonly Dictionary<string, string> _aliasToKey = [];
    private readonly List<SeedAssociation> _seed;
    private readonly int _seedVerified;

    public const string NumberDbSource = "data/numbers/" + NumberDatabase.DriverSeasonsFile;

    public DriverCatalog(IEnumerable<CatalogEntry> entries, IEnumerable<SeedAssociation> seed, IEnumerable<(string Alias, string Key)>? aliases = null, NumberDatabase? numbers = null)
    {
        _seed = seed.ToList();
        foreach (var (alias, key) in aliases ?? []) _aliasToKey[DriverNames.Normalize(alias)] = key;
        // race data spelled differently from the number database is re-keyed through the alias table
        _entries = entries.Select(e => _aliasToKey.TryGetValue(DriverNames.Normalize(e.DriverName), out var k) && k != e.DriverKey ? e with { DriverKey = k } : e).ToList();
        Numbers = (numbers ?? NumberDatabase.Empty).WithKeys(KeyFor);

        // 1. The researched number database is the primary source: driver, number, team and number font per season.
        foreach (var g in Numbers.Rows.GroupBy(r => (r.Series, r.Year, r.DriverKey, r.CarNumber)))
        {
            var first = g.OrderByDescending(r => r.IsMain).First();
            var starts = g.Where(r => r.Starts.HasValue).Select(r => r.Starts!.Value).ToList();
            Add(new NumberAssociation
            {
                Series = g.Key.Series,
                Year = g.Key.Year,
                DriverKey = g.Key.DriverKey,
                DriverName = first.DriverName,
                CarNumber = g.Key.CarNumber,
                Teams = g.Select(r => r.Team).Where(t => t.Length > 0).Distinct().ToList(),
                TeamGroup = first.TeamGroup,
                Manufacturer = first.Manufacturer,
                FontId = first.FontId,
                Role = g.Any(r => r.IsMain) ? "main" : "relief/part",
                Starts = starts.Count == 0 ? null : starts.Sum(),
                Source = "number_db",
                Confidence = "researched",
                SourceUrl = NumberDbSource,
            });
        }

        // 2. Race-level data adds the races each pairing covers, and pairings the number database does not list.
        var dbNames = Numbers.Rows.GroupBy(r => r.DriverKey).ToDictionary(g => g.Key, g => g.First().DriverName);
        foreach (var g in _entries.GroupBy(e => (e.Series, e.Year, e.DriverKey, e.CarNumber)))
        {
            var races = g.Select(e => e.Race).Distinct().OrderBy(x => x).ToList();
            var teams = g.Where(e => !string.IsNullOrWhiteSpace(e.Team)).Select(e => e.Team!).Distinct().ToList();
            var existing = Season(g.Key.Series, g.Key.Year).FirstOrDefault(a => a.DriverKey == g.Key.DriverKey && a.CarNumber == g.Key.CarNumber);
            if (existing is not null)
            {
                Replace(existing, existing with { Races = races.Count, RaceIndexes = races, Source = "number_db+race_data" });
                continue;
            }
            var name = dbNames.GetValueOrDefault(g.Key.DriverKey) ?? g.GroupBy(e => e.DriverName).OrderByDescending(x => x.Count()).First().Key;
            var font = Numbers.FindFont(g.Key.Series, g.Key.Year, g.Key.CarNumber, g.Key.DriverKey, teams.FirstOrDefault());
            Add(new NumberAssociation
            {
                Series = g.Key.Series,
                Year = g.Key.Year,
                DriverKey = g.Key.DriverKey,
                DriverName = name,
                CarNumber = g.Key.CarNumber,
                Races = races.Count,
                RaceIndexes = races,
                Teams = teams,
                FontId = font?.FontId,
                Source = "race_data",
                Confidence = "high",
                SourceUrl = RaceDataUrl,
            });
        }

        // 3. Merge the researched seed: verify against the data above; keep unverified rows, flagged.
        foreach (var s in _seed)
        {
            var key = KeyFor(s.DriverName);
            var list = Season(s.Series, s.Year);
            var match = list.FirstOrDefault(a => a.DriverKey == key && a.CarNumber == s.CarNumber);
            if (match is not null)
            {
                if (!match.Source.EndsWith("+seed", StringComparison.Ordinal)) Replace(match, match with { Source = match.Source + "+seed" });
                _seedVerified++;
                continue;
            }
            Add(new NumberAssociation
            {
                Series = s.Series,
                Year = s.Year,
                DriverKey = key,
                DriverName = s.DriverName,
                CarNumber = s.CarNumber,
                Races = 0,
                FontId = Numbers.FindFont(s.Series, s.Year, s.CarNumber, key)?.FontId,
                Source = "seed",
                Confidence = "seed-only",
                SourceUrl = s.SourceUrl,
            });
        }

        // display names: the number database spelling wins, then the most frequent race-data spelling
        foreach (var a in _byDriver.Values.SelectMany(x => x).OrderByDescending(a => a.InNumberDatabase))
            _displayNames.TryAdd(a.DriverKey, a.DriverName);
    }

    /// <summary>The researched driver / team / number / number-font database (2006–2026).</summary>
    public NumberDatabase Numbers { get; }

    private void Add(NumberAssociation a)
    {
        if (!_bySeason.TryGetValue((a.Series, a.Year), out var l)) _bySeason[(a.Series, a.Year)] = l = [];
        l.Add(a);
        if (!_byDriver.TryGetValue(a.DriverKey, out var d)) _byDriver[a.DriverKey] = d = [];
        d.Add(a);
    }

    private void Replace(NumberAssociation old, NumberAssociation updated)
    {
        var l = _bySeason[(old.Series, old.Year)];
        l[l.IndexOf(old)] = updated;
        var d = _byDriver[old.DriverKey];
        d[d.IndexOf(old)] = updated;
    }

    /// <summary>Canonical key for a display name, honoring known aliases (e.g. "Gio Ruggiero").</summary>
    public string KeyFor(string displayName)
    {
        var n = DriverNames.Normalize(displayName);
        return _aliasToKey.TryGetValue(n, out var k) ? k : DriverNames.Slug(displayName);
    }

    public IReadOnlyList<CatalogEntry> Entries => _entries;
    public IReadOnlyList<SeedAssociation> Seed => _seed;

    public IReadOnlyList<NumberAssociation> Season(SeriesId series, int year) =>
        _bySeason.TryGetValue((series, year), out var l) ? l : [];

    public IReadOnlyList<NumberAssociation> ForDriver(string driverKey) =>
        _byDriver.TryGetValue(driverKey, out var l) ? l.OrderBy(a => a.Year).ThenBy(a => a.Series).ThenBy(a => a.FirstRace).ToList() : [];

    public IReadOnlyList<NumberAssociation> ByNumber(SeriesId series, int year, string carNumber) =>
        Season(series, year).Where(a => a.CarNumber == carNumber).OrderByDescending(a => a.IsMain).ThenByDescending(a => a.Weight).ToList();

    public string? DisplayName(string driverKey) => _displayNames.GetValueOrDefault(driverKey);

    /// <summary>
    /// Number for a driver in a series/year: an exact race association first, then the most frequent
    /// number that season. Returns null when the catalog has nothing (caller falls back to manual input).
    /// </summary>
    public NumberAssociation? ResolveNumber(SeriesId series, int year, string driverKey, int? raceIndex = null)
    {
        var mine = Season(series, year).Where(a => a.DriverKey == driverKey).ToList();
        if (mine.Count == 0) return null;
        if (raceIndex is int r)
        {
            var exact = mine.FirstOrDefault(a => a.RaceIndexes.Contains(r));
            if (exact is not null) return exact;
        }
        return mine.OrderByDescending(a => a.Weight).ThenByDescending(a => a.InNumberDatabase).First();
    }

    /// <summary>Most active drivers of a series/season (used for rosters and demo seasons).</summary>
    public IReadOnlyList<NumberAssociation> TopRoster(SeriesId series, int year, int count) =>
        Season(series, year)
            .GroupBy(a => a.DriverKey)
            .Select(g => g.OrderByDescending(a => a.IsMain).ThenByDescending(a => a.Weight).ThenByDescending(a => a.InNumberDatabase).First() with { Races = g.Sum(x => x.Races) })
            .OrderByDescending(a => a.Weight).ThenByDescending(a => a.IsMain).ThenBy(a => a.DriverName, StringComparer.Ordinal)
            .Take(count)
            .ToList();

    public IReadOnlyList<(string Key, string Name)> SearchDrivers(string query, int max = 50)
    {
        var q = DriverNames.Normalize(query);
        return _displayNames
            .Where(kv => q.Length == 0 || DriverNames.Normalize(kv.Value).Contains(q, StringComparison.Ordinal))
            .OrderBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase)
            .Take(max)
            .Select(kv => (kv.Key, kv.Value))
            .ToList();
    }

    public CatalogStats Stats()
    {
        var all = _bySeason.Values.SelectMany(x => x).ToList();
        var years = _bySeason.Keys.Select(k => k.Item2).ToList();
        return new CatalogStats(
            _entries.Count,
            all.Count,
            all.Select(a => a.DriverKey).Distinct().Count(),
            _bySeason.Keys.Count,
            _seed.Count,
            _seedVerified,
            _seed.Count - _seedVerified,
            all.GroupBy(a => a.Series.Code()).ToDictionary(g => g.Key, g => g.Count()),
            years.Count == 0 ? 0 : years.Min(),
            years.Count == 0 ? 0 : years.Max(),
            Numbers.Rows.Count,
            Numbers.Fonts.Count,
            Numbers.Fonts.Count(f => f.HasCutout),
            all.Count(a => !a.InNumberDatabase && a.Source.StartsWith("race_data", StringComparison.Ordinal)));
    }

    // ------------------------------------------------------------------ loading

    private static DriverCatalog? _embedded;
    private static readonly Lock EmbeddedLock = new();

    /// <summary>Loads the catalog shipped inside the assembly (works fully offline).</summary>
    public static DriverCatalog LoadEmbedded()
    {
        lock (EmbeddedLock)
        {
            if (_embedded is not null) return _embedded;
            var asm = typeof(DriverCatalog).Assembly;
            var entries = new List<CatalogEntry>();
            var aliases = new List<(string, string)>();
            using (var s = asm.GetManifestResourceStream("Catalog.driver_number_catalog.csv.gz"))
            {
                if (s is not null)
                {
                    using var gz = new GZipStream(s, CompressionMode.Decompress);
                    using var reader = new StreamReader(gz, Encoding.UTF8);
                    (entries, aliases) = ReadCatalogCsv(reader);
                }
            }
            List<SeedAssociation> seed;
            using (var s = asm.GetManifestResourceStream("Catalog.nr2003_driver_number_seed.csv")!)
            using (var reader = new StreamReader(s, Encoding.UTF8))
                seed = ReadSeedCsv(reader);
            aliases.AddRange(ReadNameAliases());
            return _embedded = new DriverCatalog(entries, seed, aliases, LoadEmbeddedNumbers());
        }
    }

    /// <summary>name_aliases.csv (alias,driver): other spellings of number-database drivers, keyed to the database spelling.</summary>
    public static List<(string Alias, string Key)> ReadNameAliases()
    {
        using var s = typeof(DriverCatalog).Assembly.GetManifestResourceStream("Numbers.name_aliases.csv");
        if (s is null) return [];
        using var reader = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var list = new List<(string, string)>();
        reader.ReadLine();
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var f = Csv.SplitLine(line);
            if (f.Count >= 2 && f[0].Trim().Length > 0) list.Add((f[0].Trim(), DriverNames.Slug(f[1])));
        }
        return list;
    }

    /// <summary>Loads the number database shipped inside the assembly (empty if the resources are missing).</summary>
    public static NumberDatabase LoadEmbeddedNumbers()
    {
        var asm = typeof(DriverCatalog).Assembly;
        using var seasons = asm.GetManifestResourceStream("Numbers." + NumberDatabase.DriverSeasonsFile);
        using var fonts = asm.GetManifestResourceStream("Numbers." + NumberDatabase.FontsFile);
        if (seasons is null || fonts is null) return NumberDatabase.Empty;
        using var artwork = asm.GetManifestResourceStream("Numbers." + NumberDatabase.ArtworkFile);
        using var manifest = asm.GetManifestResourceStream("Numbers." + NumberDatabase.ArtManifestFile);
        using var sr = new StreamReader(seasons, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        using var fr = new StreamReader(fonts, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        using var ar = artwork is null ? null : new StreamReader(artwork, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        using var mr = manifest is null ? null : new StreamReader(manifest, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return NumberDatabase.Read(sr, fr, DriverNames.Slug, ar, mr);
    }

    /// <summary>Catalog CSV: series_id,season,race,car_number,driver_name,driver_key,team,source. Lines starting with "alias," define aliases.</summary>
    public static (List<CatalogEntry> Entries, List<(string Alias, string Key)> Aliases) ReadCatalogCsv(TextReader reader)
    {
        var entries = new List<CatalogEntry>();
        var aliases = new List<(string, string)>();
        var header = reader.ReadLine();
        if (header is null) return (entries, aliases);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length == 0) continue;
            var f = Csv.SplitLine(line);
            if (f[0] == "alias") { aliases.Add((f[1], f[2])); continue; }
            if (f.Count < 8) continue;
            entries.Add(new CatalogEntry(
                SeriesInfo.Parse(f[0]),
                int.Parse(f[1], CultureInfo.InvariantCulture),
                int.Parse(f[2], CultureInfo.InvariantCulture),
                f[3],                // car number stays text: "00", "07" ...
                f[4],
                f[5],
                f[6].Length == 0 ? null : f[6],
                f[7]));
        }
        return (entries, aliases);
    }

    public static List<SeedAssociation> ReadSeedCsv(TextReader reader)
    {
        var list = new List<SeedAssociation>();
        var header = Csv.SplitLine(reader.ReadLine() ?? "").Select(h => h.Trim().TrimStart('\uFEFF')).ToList();
        int Col(string n) => header.FindIndex(h => h.Equals(n, StringComparison.OrdinalIgnoreCase));
        int cs = Col("series_id"), cy = Col("season_year"), cd = Col("driver_name"), cn = Col("car_number"), cu = Col("source_url"), cp = Col("provenance");
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var f = Csv.SplitLine(line);
            list.Add(new SeedAssociation(SeriesInfo.Parse(f[cs]), int.Parse(f[cy], CultureInfo.InvariantCulture), f[cd], f[cn].Trim(), cu >= 0 ? f[cu] : "", cp >= 0 ? f[cp] : ""));
        }
        return list;
    }
}

/// <summary>Minimal RFC-4180 CSV helpers (values are always kept as text).</summary>
public static class Csv
{
    public static List<string> SplitLine(string line)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuotes)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') inQuotes = false;
                else sb.Append(c);
            }
            else if (c == '"') inQuotes = true;
            else if (c == ',') { result.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        result.Add(sb.ToString());
        return result;
    }

    public static string Escape(string? v)
    {
        v ??= "";
        return v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : v;
    }

    public static string Line(params object?[] values) =>
        string.Join(',', values.Select(v => Escape(Convert.ToString(v, CultureInfo.InvariantCulture))));
}
