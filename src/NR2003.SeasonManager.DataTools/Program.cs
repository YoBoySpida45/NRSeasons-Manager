using System.Globalization;
using System.IO.Compression;
using System.Text;
using NR2003.SeasonManager.Core.Domain;
using NR2003.SeasonManager.Core.Rules;
using NR2003.SeasonManager.Infrastructure.Catalog;
using NR2003.SeasonManager.Infrastructure.Imaging;
using NR2003.SeasonManager.Infrastructure.Import;
using Parquet.Serialization;

namespace NR2003.SeasonManager.DataTools;

/// <summary>
/// Offline data-preparation tool. Commands:
///   catalog  --source-dir DIR --seed CSV --aliases CSV --out GZ --report MD [--from 2007 --to 2026]
///   numbers  --out DIR [--fonts-csv CSV]                  (Assets/NumberFonts: one transparent PNG per number font)
///   numbersreport --out MD                                (coverage of the number database and its merge with race data)
///   samples  --out DIR                                    (SYNTHETIC NR2003-style HTML samples)
///   rulesdoc --out MD                                     (preset reference generated from the locked definitions)
/// Source files: {cup,nxs,truck}_series.parquet (or .csv) from nascaR.data (https://kylegrealis.github.io/nascaR.data/).
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0) { Console.WriteLine("usage: catalog | numbers | samples (see Program.cs header)"); return 2; }
        var opts = ParseOpts(args.Skip(1).ToArray());
        try
        {
            return args[0] switch
            {
                "catalog" => await CatalogCommand.Run(opts),
                "numbers" => NumbersCommand.Run(opts),
                "numbersreport" => NumbersReportCommand.Run(opts),
                "samples" => SamplesCommand.Run(opts),
                "rulesdoc" => RulesDocCommand.Run(opts),
                _ => Fail($"unknown command {args[0]}"),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static int Fail(string m) { Console.Error.WriteLine(m); return 2; }

    private static Dictionary<string, string> ParseOpts(string[] a)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < a.Length; i++)
            if (a[i].StartsWith("--", StringComparison.Ordinal)) d[a[i][2..]] = i + 1 < a.Length && !a[i + 1].StartsWith("--", StringComparison.Ordinal) ? a[++i] : "true";
        return d;
    }

    public static string Req(this Dictionary<string, string> o, string k) => o.TryGetValue(k, out var v) ? v : throw new ArgumentException($"--{k} is required");
}

public sealed record RaceRow(SeriesId Series, int Season, int Race, string Track, string RaceName, int? Finish, string Car, string Driver, string Team, string Status);

public static class CatalogCommand
{
    public const string SourceName = "nascaR.data";

    public static async Task<int> Run(Dictionary<string, string> o)
    {
        var dir = o.Req("source-dir");
        var from = int.Parse(o.GetValueOrDefault("from", "2007"), CultureInfo.InvariantCulture);
        var to = int.Parse(o.GetValueOrDefault("to", "2026"), CultureInfo.InvariantCulture);
        var rows = new List<RaceRow>();
        foreach (var s in Enum.GetValues<SeriesId>())
            rows.AddRange((await ReadSeries(dir, s)).Where(r => r.Season >= from && r.Season <= to));
        Console.WriteLine($"read {rows.Count} result rows {from}-{to}");

        var seed = DriverCatalog.ReadSeedCsv(new StreamReader(o.Req("seed"), Encoding.UTF8));
        var aliasRows = ReadAliases(o.GetValueOrDefault("aliases", ""));
        // driver keys are slugs ("jimmie-johnson"), identical to DriverCatalog.KeyFor and the PNG folder names
        var aliasMap = aliasRows.DistinctBy(a => DriverNames.Normalize(a.Alias)).ToDictionary(a => DriverNames.Normalize(a.Alias), a => DriverNames.Slug(a.Canonical));
        string Key(string name) => aliasMap.TryGetValue(DriverNames.Normalize(name), out var k) ? k : DriverNames.Slug(name);

        // one entry per (series, season, race, car, driver)
        var entries = rows
            .Where(r => r.Car.Length > 0 && r.Driver.Length > 0)
            .GroupBy(r => (r.Series, r.Season, r.Race, r.Car, Key(r.Driver)))
            .Select(g => new CatalogEntry(g.Key.Series, g.Key.Season, g.Key.Race, g.Key.Car, g.First().Driver, g.Key.Item5, g.First().Team.Length == 0 ? null : g.First().Team, SourceName))
            .OrderBy(e => e.Series).ThenBy(e => e.Year).ThenBy(e => e.Race).ThenBy(e => e.CarNumber.Length).ThenBy(e => e.CarNumber, StringComparer.Ordinal)
            .ToList();
        var skipped = rows.Count(r => r.Car.Length == 0 || r.Driver.Length == 0);

        var outPath = o.Req("out");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        using (var fs = File.Create(outPath))
        using (var gz = new GZipStream(fs, CompressionLevel.SmallestSize))
        using (var w = new StreamWriter(gz, new UTF8Encoding(false)))
        {
            w.Write("series_id,season,race,car_number,driver_name,driver_key,team,source\n");
            foreach (var e in entries)
                w.Write(Csv.Line(e.Series.Code(), e.Year, e.Race, e.CarNumber, e.DriverName, e.DriverKey, e.Team, e.Source) + "\n");
            foreach (var a in aliasRows)
                w.Write(Csv.Line("alias", a.Alias, DriverNames.Slug(a.Canonical)) + "\n");
        }

        var aliasTuples = aliasRows.Select(a => (a.Alias, DriverNames.Slug(a.Canonical))).ToList();
        var catalog = new DriverCatalog(entries, seed, aliasTuples);
        var report = BuildReport(rows, entries, seed, catalog, aliasRows, skipped, from, to, o.GetValueOrDefault("source-desc", dir));
        File.WriteAllText(o.Req("report"), report.Markdown, new UTF8Encoding(false));
        if (o.TryGetValue("discrepancies", out var dpath))
            File.WriteAllText(dpath, report.DiscrepancyCsv, new UTF8Encoding(false));
        Console.WriteLine(report.Summary);
        return 0;
    }

    private static List<(string Alias, string Canonical, string Reason)> ReadAliases(string path)
    {
        var list = new List<(string, string, string)>();
        if (path.Length == 0 || !File.Exists(path)) return list;
        foreach (var line in File.ReadAllLines(path).Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
            var f = Csv.SplitLine(line);
            list.Add((f[0], f[1], f.Count > 2 ? f[2] : ""));
        }
        return list;
    }

    public static async Task<List<RaceRow>> ReadSeries(string dir, SeriesId s)
    {
        var name = s switch { SeriesId.Cup => "cup", SeriesId.Nxs => "nxs", _ => "truck" };
        var csv = Path.Combine(dir, $"{name}_series.csv");
        var parquet = Path.Combine(dir, $"{name}_series.parquet");
        var list = new List<RaceRow>();
        if (File.Exists(csv))
        {
            using var r = new StreamReader(csv, Encoding.UTF8);
            var header = Csv.SplitLine(r.ReadLine()!);
            int C(string n) => header.FindIndex(h => h.Trim('"').Equals(n, StringComparison.OrdinalIgnoreCase));
            int cs = C("Season"), cr = C("Race"), ct = C("Track"), cn = C("Name"), cf = C("Finish"), cc = C("Car"), cd = C("Driver"), ctm = C("Team"), cst = C("Status");
            string? line;
            while ((line = r.ReadLine()) is not null)
            {
                var f = Csv.SplitLine(line);
                list.Add(new RaceRow(s, int.Parse(f[cs], CultureInfo.InvariantCulture), int.Parse(f[cr], CultureInfo.InvariantCulture), f[ct], f[cn],
                    int.TryParse(f[cf], out var fin) ? fin : null, CarNumber(f[cc]), Clean(f[cd]), Clean(f[ctm]), f[cst]));
            }
        }
        else if (File.Exists(parquet))
        {
            await using var fs = File.OpenRead(parquet);
            var data = await ParquetSerializer.DeserializeUntypedAsync(fs);
            foreach (var d in data.Data)
            {
                string Str(string k) => d.TryGetValue(k, out var v) && v is not null ? v.ToString() ?? "" : "";
                int? Int(string k) => d.TryGetValue(k, out var v) && v is not null ? Convert.ToInt32(v, CultureInfo.InvariantCulture) : null;
                if (Int("Season") is not int season || Int("Race") is not int race) continue;
                list.Add(new RaceRow(s, season, race, Str("Track"), Str("Name"), Int("Finish"), CarNumber(Str("Car")), Clean(Str("Driver")), Clean(Str("Team")), Str("Status")));
            }
        }
        else throw new FileNotFoundException($"Neither {csv} nor {parquet} exists.");
        return list;
    }

    private static string Clean(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    private static string CarNumber(string s) => DriverNames.CarNumber(s.Trim().Trim('"'));

    private sealed record Report(string Markdown, string DiscrepancyCsv, string Summary);

    private static Report BuildReport(List<RaceRow> rows, List<CatalogEntry> entries, List<SeedAssociation> seed, DriverCatalog catalog,
        List<(string Alias, string Canonical, string Reason)> aliases, int skipped, int from, int to, string sourceDesc)
    {
        var md = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        var stats = catalog.Stats();
        md.AppendLine("# Driver-number catalog build report");
        md.AppendLine();
        md.AppendLine($"Generated by `NR2003.SeasonManager.DataTools catalog` from {SourceName} ({DriverCatalog.RaceDataUrl}) race-by-race results, seasons {from}–{to}.");
        md.AppendLine($"Source files: `{sourceDesc}`.");
        md.AppendLine();
        md.AppendLine("## Totals");
        md.AppendLine();
        md.AppendLine($"| Measure | Count |\n|---|---:|");
        md.AppendLine($"| Result rows read ({from}–{to}) | {rows.Count.ToString("N0", inv)} |");
        md.AppendLine($"| Rows skipped (missing car or driver) | {skipped.ToString("N0", inv)} |");
        md.AppendLine($"| Catalog entries (series × season × race × car × driver) | {entries.Count.ToString("N0", inv)} |");
        md.AppendLine($"| Driver–number–season associations | {stats.Associations.ToString("N0", inv)} |");
        md.AppendLine($"| Distinct drivers | {stats.Drivers.ToString("N0", inv)} |");
        md.AppendLine($"| Series-seasons covered | {stats.SeasonsCovered} of {3 * (to - from + 1)} |");
        md.AppendLine($"| Curated aliases | {aliases.Count} |");
        md.AppendLine($"| Seed rows | {stats.SeedRows} |");
        md.AppendLine($"| Seed rows confirmed by race data | {stats.SeedVerified} |");
        md.AppendLine($"| Seed rows NOT confirmed (kept as seed-only) | {stats.SeedUnverified} |");
        md.AppendLine();
        md.AppendLine("## Per series and season");
        md.AppendLine();
        md.AppendLine("| Series | Season | Races | Result rows | Drivers | Associations | Drivers with >1 number | Numbers used by >1 driver |");
        md.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var s in Enum.GetValues<SeriesId>())
            for (var y = from; y <= to; y++)
            {
                var sr = rows.Where(r => r.Series == s && r.Season == y).ToList();
                var assoc = catalog.Season(s, y).Where(a => a.Source.Contains("race_data", StringComparison.Ordinal)).ToList();
                if (sr.Count == 0) { md.AppendLine($"| {SeriesInfo.ShortName(s)} | {y} | 0 | 0 | 0 | 0 | 0 | 0 |"); continue; }
                md.AppendLine($"| {SeriesInfo.ShortName(s)} | {y} | {sr.Select(r => r.Race).Distinct().Count()} | {sr.Count} | {assoc.Select(a => a.DriverKey).Distinct().Count()} | {assoc.Count} | {assoc.GroupBy(a => a.DriverKey).Count(g => g.Count() > 1)} | {assoc.GroupBy(a => a.CarNumber).Count(g => g.Count() > 1)} |");
            }
        md.AppendLine();

        // seed reconciliation
        var disc = new StringBuilder("series_id,season_year,driver_name,seed_car_number,race_data_numbers,race_data_races,classification,note\n");
        md.AppendLine("## Seed reconciliation");
        md.AppendLine();
        md.AppendLine("Every seed row is kept. A row is **confirmed** when the race data has the same driver in the same number in that series and season. Otherwise the seed value is kept as a separate `seed-only` association and the difference is listed here (seed values are never overwritten and race data is never discarded).");
        md.AppendLine();
        md.AppendLine("| Series | Season | Driver (seed) | Seed # | Race-data number(s) (races) | Classification |");
        md.AppendLine("|---|---:|---|---|---|---|");
        var classes = new Dictionary<string, int>();
        foreach (var sd in seed.OrderBy(x => x.Series).ThenBy(x => x.Year).ThenBy(x => x.DriverName, StringComparer.Ordinal))
        {
            var key = catalog.KeyFor(sd.DriverName);
            var hits = catalog.Season(sd.Series, sd.Year).Where(a => a.DriverKey == key && a.Source.Contains("race_data", StringComparison.Ordinal)).ToList();
            string cls, note;
            if (hits.Any(h => h.CarNumber == sd.CarNumber))
            {
                var other = hits.Where(h => h.CarNumber != sd.CarNumber).ToList();
                cls = other.Count == 0 ? "confirmed" : "confirmed-plus-other-numbers";
                note = other.Count == 0 ? "" : "driver also raced other numbers that season";
            }
            else if (hits.Count > 0) { cls = "number-differs"; note = "race data shows a different number for this driver and season"; }
            else
            {
                var anySeries = Enum.GetValues<SeriesId>().Where(x => catalog.Season(x, sd.Year).Any(a => a.DriverKey == key && a.Source.Contains("race_data", StringComparison.Ordinal))).ToList();
                cls = anySeries.Count > 0 ? "driver-in-other-series" : "driver-not-found";
                note = anySeries.Count > 0 ? $"found in {string.Join("/", anySeries.Select(SeriesInfo.ShortName))} that season" : "no race-data entry under this name (check spelling/alias)";
            }
            classes[cls] = classes.GetValueOrDefault(cls) + 1;
            var nums = string.Join("; ", hits.OrderByDescending(h => h.Races).Select(h => $"#{h.CarNumber} ({h.Races})"));
            disc.Append(Csv.Line(sd.Series.Code(), sd.Year, sd.DriverName, sd.CarNumber, string.Join("|", hits.Select(h => h.CarNumber)), string.Join("|", hits.Select(h => h.Races)), cls, note)).Append('\n');
            if (cls != "confirmed")
                md.AppendLine($"| {SeriesInfo.ShortName(sd.Series)} | {sd.Year} | {sd.DriverName} | #{sd.CarNumber} | {(nums.Length == 0 ? "—" : nums)} | {cls}{(note.Length > 0 ? ": " + note : "")} |");
        }
        md.AppendLine();
        md.AppendLine("Classification counts: " + string.Join(", ", classes.OrderBy(k => k.Key).Select(k => $"{k.Key} = {k.Value}")) + ".");
        md.AppendLine();
        md.AppendLine("## Curated aliases");
        md.AppendLine();
        md.AppendLine("| Alias | Canonical | Reason |\n|---|---|---|");
        foreach (var a in aliases) md.AppendLine($"| {a.Alias} | {a.Canonical} | {a.Reason} |");
        md.AppendLine();
        md.AppendLine("## Provenance and licence");
        md.AppendLine();
        md.AppendLine("* Race results: nascaR.data by Kyle Grealis (GPL-3 package; data compiled with permission from DriverAverages.com). The app ships only the derived factual driver ↔ car-number ↔ race association table, with this attribution; rebuild it any time with DataTools.");
        md.AppendLine("* Seed: `data/seed/nr2003_driver_number_seed.csv` (230 researched rows supplied with the project, source URLs preserved per row).");
        md.AppendLine("* Car numbers are stored as text everywhere, so 0, 00, 01, 07 and 08 stay distinct.");

        var summary = $"entries={entries.Count} associations={stats.Associations} drivers={stats.Drivers} seasons={stats.SeasonsCovered} seed={stats.SeedRows} confirmed={stats.SeedVerified} seed-only={stats.SeedUnverified} :: " +
                      string.Join(", ", classes.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value}"));
        return new Report(md.ToString(), disc.ToString(), summary);
    }
}

public static class NumbersCommand
{
    /// <summary>
    /// Builds Assets/NumberFonts: one transparent PNG per number font (the team cutout or the team's real design
    /// when there is one, otherwise generated Classic art), plus the fonts CSV and a README.
    /// </summary>
    public static int Run(Dictionary<string, string> o)
    {
        var numbers = DriverCatalog.LoadEmbeddedNumbers();
        if (numbers.Fonts.Count == 0) throw new InvalidOperationException("The number database is not embedded.");
        var outDir = o.Req("out");
        var svc = new NumberLogoService(Path.Combine(Path.GetTempPath(), "nr2003-numbers-cache"), Path.Combine(Path.GetTempPath(), "nr2003-numbers-user"), null, numbers);
        var n = svc.ExportFonts(numbers.Fonts, outDir, NumberStyle.Classic, overwrite: true);
        var cutouts = numbers.Fonts.Count(f => f.HasCutout && NumberLogoService.EmbeddedCutout(f.FontId) is not null);
        var real = numbers.Fonts.Count(f => !f.HasCutout && numbers.FindArt(f.Series, f.ArtYearHint(numbers) ?? f.FirstYear, f.CarNumber, f.TeamGroup, f, allowBorrowed: false) is not null);
        if (o.TryGetValue("fonts-csv", out var csv)) File.Copy(csv, Path.Combine(outDir, NumberDatabase.FontsFile), overwrite: true);
        File.WriteAllText(Path.Combine(outDir, "README.txt"), $"""
            NR2003 Season Manager — number fonts
            ====================================
            One transparent PNG per number font (FONT_ID.png). A number font is one team's car number look for a span of
            seasons ({NumberDatabase.FontsFile}); every driver who ran that car in those seasons shows this art.

            {cutouts} files are transparent team number cutouts listed in the fonts CSV (whatthelogo.com) and {real} are the
            team's real design from The Asphalt Archives or a Big Evil Racing number set (each font's first season with art;
            the app picks the image for each season itself). Trademarks of their owners, included for personal use; see
            THIRD_PARTY_NOTICES.md. The other {n - cutouts - real} are ORIGINAL generated numerals in the team's accent colour.

            To use real art: drop a PNG named FONT_ID.png into %LOCALAPPDATA%\NR2003SeasonManager\UserNumberArt\Fonts\
            (or use "Use my artwork…" on the Drivers & Numbers > Number fonts tab). Replacing a file in this folder also
            works for the Classic style, but is undone when you update the app.
            """, Encoding.UTF8);
        Console.WriteLine($"fonts={numbers.Fonts.Count} written={n} cutouts={cutouts} real={real} out={outDir}");
        return 0;
    }
}

/// <summary>Writes docs/NUMBER_DATABASE_REPORT.md: coverage of the number database and how it merges with race data.</summary>
public static class NumbersReportCommand
{
    public static int Run(Dictionary<string, string> o)
    {
        var catalog = DriverCatalog.LoadEmbedded();
        var db = catalog.Numbers;
        var st = catalog.Stats();
        var sb = new StringBuilder();
        sb.AppendLine("# Number database report");
        sb.AppendLine();
        sb.AppendLine($"Generated by `NR2003.SeasonManager.DataTools numbersreport` from `data/numbers/{NumberDatabase.DriverSeasonsFile}` and `data/numbers/{NumberDatabase.FontsFile}` (supplied by the project owner).");
        sb.AppendLine();
        sb.AppendLine("| | Count |");
        sb.AppendLine("|---|---:|");
        sb.AppendLine($"| Driver-season-number rows | {db.Rows.Count:N0} |");
        sb.AppendLine($"| Main-driver rows / relief-part-time rows | {db.Rows.Count(r => r.IsMain):N0} / {db.Rows.Count(r => !r.IsMain):N0} |");
        sb.AppendLine($"| Distinct drivers | {db.Rows.Select(r => r.DriverKey).Distinct().Count():N0} |");
        sb.AppendLine($"| Number fonts | {db.Fonts.Count:N0} |");
        sb.AppendLine($"| Fonts with a transparent cutout (bundled) | {db.Fonts.Count(f => f.HasCutout)} |");
        sb.AppendLine($"| Seasons | {db.FirstYear}–{db.LastYear} |");
        sb.AppendLine($"| Catalog associations after merging race data | {st.Associations:N0} |");
        sb.AppendLine($"| …of which only in race data (no number-database row) | {st.RaceDataOnly:N0} |");
        sb.AppendLine();
        sb.AppendLine("## Rows per series and season");
        sb.AppendLine();
        var years = Enumerable.Range(db.FirstYear, db.LastYear - db.FirstYear + 1).ToList();
        sb.AppendLine("| Year | Cup | NXS (O'Reilly column) | Truck |");
        sb.AppendLine("|---|---:|---:|---:|");
        foreach (var y in years)
            sb.AppendLine($"| {y} | {db.Season(SeriesId.Cup, y).Count} | {db.Season(SeriesId.Nxs, y).Count} | {db.Season(SeriesId.Truck, y).Count} |");
        sb.AppendLine();
        sb.AppendLine("## Fonts with cutouts");
        sb.AppendLine();
        sb.AppendLine("| Font | Label | Source | Notes |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var f in db.Fonts.Where(f => f.HasCutout))
            sb.AppendLine($"| {f.FontId} | {f.Label} | {f.CutoutUrl} | {f.StyleNotes} |");
        sb.AppendLine();
        AppendArtCoverage(sb, db, years);
        sb.AppendLine("## Driver names in the number database that race data spells differently");
        sb.AppendLine();
        sb.AppendLine("Same series, season and number, a name the number database does not use. These are usually the same person (the");
        sb.AppendLine("number database spelling is shown in the app); add an alias in `data/catalog/aliases.csv` to merge them.");
        sb.AppendLine();
        var raceOnly = Enum.GetValues<SeriesId>().SelectMany(s => years.SelectMany(y => catalog.Season(s, y))).Where(a => a.Source == "race_data").ToList();
        var pairs = new List<string>();
        foreach (var a in raceOnly)
        {
            var db1 = db.ForNumber(a.Series, a.Year, a.CarNumber).Where(r => DriverNames.Similarity(r.DriverName, a.DriverName) >= 0.8).ToList();
            foreach (var r in db1) pairs.Add($"| {a.Year} | {SeriesInfo.ShortName(a.Series)} | #{a.CarNumber} | {r.DriverName} | {a.DriverName} |");
        }
        sb.AppendLine("| Year | Series | # | Number database | Race data |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var p in pairs.Distinct()) sb.AppendLine(p);
        if (pairs.Count == 0) sb.AppendLine("| – | – | – | none | – |");
        var outPath = o.Req("out");
        File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
        Console.WriteLine($"rows={db.Rows.Count} fonts={db.Fonts.Count} spelling-differences={pairs.Distinct().Count()} -> {outPath}");
        return 0;
    }

    /// <summary>Which art each car of each season resolves to (no user art), plus what the artwork CSV added.</summary>
    private static void AppendArtCoverage(StringBuilder sb, NumberDatabase db, List<int> years)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "nr2003-artreport-" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new NumberLogoService(Path.Combine(tmp, "cache"), Path.Combine(tmp, "user"), null, db);
            sb.AppendLine("## Real number art");
            sb.AppendLine();
            sb.AppendLine($"{db.Artworks.Count:N0} images are shipped (embedded) and listed in `data/numbers/{NumberDatabase.ArtManifestFile}`:");
            foreach (var g in db.Artworks.GroupBy(a => a.SourceLabel).OrderByDescending(g => g.Count()))
                sb.AppendLine($"- {g.Key}: {g.Count():N0} ({string.Join(", ", g.GroupBy(a => SeriesInfo.ShortName(a.Series)).Select(x => $"{x.Key} {x.Count()}"))})");
            sb.AppendLine();
            sb.AppendLine("Each car of each season (series + number, the main driver's row) resolves to: **season** = the archive's image for that");
            sb.AppendLine("season, **cutout** = the fonts CSV cutout, **team** = the same team's design of the number (nearest year), **other team** =");
            sb.AppendLine("another team's image of the same number (Settings can turn this off), **generated** = no real image at all.");
            sb.AppendLine();
            sb.AppendLine("| Year | Series | Cars | Season | Cutout | Team | Other team | Generated |");
            sb.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|");
            var totals = new Dictionary<NumberArtKind, int>();
            var missing = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var y in years)
                foreach (var s in Enum.GetValues<SeriesId>())
                {
                    var cars = db.Season(s, y).GroupBy(r => r.CarNumber).Select(g => g.OrderByDescending(r => r.IsMain).First()).ToList();
                    var kinds = cars.Select(r => (r, k: svc.Get(new(s, y, r.DriverName, r.CarNumber, r.Team, r.DriverKey)).Kind)).ToList();
                    foreach (var (r, k) in kinds)
                    {
                        totals[k] = totals.GetValueOrDefault(k) + 1;
                        if (k is NumberArtKind.GeneratedFont or NumberArtKind.GeneratedDriver or NumberArtKind.Fallback) missing.Add($"{SeriesInfo.ShortName(s)} #{r.CarNumber}");
                    }
                    int C(params NumberArtKind[] ks) => kinds.Count(x => ks.Contains(x.k));
                    sb.AppendLine($"| {y} | {SeriesInfo.ShortName(s)} | {cars.Count} | {C(NumberArtKind.SeasonArt)} | {C(NumberArtKind.Cutout)} | {C(NumberArtKind.TeamArt)} | {C(NumberArtKind.BorrowedArt)} | {C(NumberArtKind.GeneratedFont, NumberArtKind.GeneratedDriver, NumberArtKind.Fallback)} |");
                }
            var all = totals.Values.Sum();
            var real = all - totals.Where(t => t.Key is NumberArtKind.GeneratedFont or NumberArtKind.GeneratedDriver or NumberArtKind.Fallback).Sum(t => t.Value);
            sb.AppendLine();
            sb.AppendLine($"**{real:N0} of {all:N0} car-seasons ({100.0 * real / Math.Max(1, all):F1}%) show real art**; {totals.GetValueOrDefault(NumberArtKind.BorrowedArt):N0} of them borrow another team's image of the number.");
            sb.AppendLine();
            sb.AppendLine("Numbers with no real image in any season or series (generated art):");
            sb.AppendLine();
            sb.AppendLine(missing.Count == 0 ? "- none" : "- " + string.Join(", ", missing.Where(m => !db.Artworks.Any(a => a.CarNumber == m.Split('#')[1]))));
            sb.AppendLine();
            sb.AppendLine("## Added from the number-artwork CSV");
            sb.AppendLine();
            sb.AppendLine($"`data/numbers/{NumberDatabase.ArtworkFile}` lists {db.Designs.Count} designs. Those whose car (series, number, team, year) the fonts CSV");
            sb.AppendLine("does not have became new fonts (ART-…); their candidate drivers fill seasons in which the driver-seasons CSV has no driver for");
            sb.AppendLine("that number (marked as unverified candidates in the app). Candidates for seasons the driver-seasons CSV already covers are not used.");
            sb.AppendLine();
            sb.AppendLine("| Font | Label | Seasons | Candidates |");
            sb.AppendLine("|---|---|---|---|");
            foreach (var f in db.Fonts.Where(f => f.FromArtworkCsv)) sb.AppendLine($"| {f.FontId} | {f.Label} | {f.Seasons.Replace(";", ", ", StringComparison.Ordinal)} | {f.MainDrivers} |");
            sb.AppendLine();
            sb.AppendLine("| Year | Series | # | Candidate driver | Team | Role |");
            sb.AppendLine("|---|---|---|---|---|---|");
            foreach (var r in db.Rows.Where(r => r.IsCandidate).OrderBy(r => r.Series).ThenBy(r => r.Year))
                sb.AppendLine($"| {r.Year} | {SeriesInfo.ShortName(r.Series)} | #{r.CarNumber} | {r.DriverName} | {r.Team} | {(r.IsMain ? "full-time candidate" : "partial")} |");
            sb.AppendLine();
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}

public static class SamplesCommand
{
    public static int Run(Dictionary<string, string> o)
    {
        var outDir = o.Req("out");
        Directory.CreateDirectory(outDir);
        var catalog = DriverCatalog.LoadEmbedded();
        var count = 0;
        foreach (var id in RulesPresets.AllIds)
        {
            var rules = RulesPresets.Get(id);
            var size = rules.Series switch { SeriesId.Cup => 40, SeriesId.Nxs => 38, _ => 32 };
            var roster = catalog.TopRoster(rules.Series, rules.Year, size * 2);
            var field = new List<SyntheticDriver>();
            var used = new HashSet<string>();
            foreach (var a in roster)
            {
                if (field.Count >= size) break;
                if (!used.Add(a.CarNumber)) continue;
                field.Add(new SyntheticDriver(a.DriverName, a.CarNumber, 60 - field.Count, a.Teams.FirstOrDefault()));
            }
            while (field.Count < size) field.Add(new SyntheticDriver($"Sample Driver {field.Count + 1}", (field.Count + 100).ToString(CultureInfo.InvariantCulture), 10));
            var layout = ((count + count / 3) % 3) switch { 0 => SyntheticLayout.Classic, 1 => SyntheticLayout.Compact, _ => SyntheticLayout.NoLapsLed };
            var race = SyntheticExportWriter.Simulate(field, $"SYNTHETIC {rules.Year} {SeriesInfo.ShortName(rules.Series)} Sample 300", "Sample Speedway", 200, rules.Year + count);
            var file = Path.Combine(outDir, $"SYNTHETIC_{rules.Series.Code()}_{rules.Year}_{layout.ToString().ToLowerInvariant()}.html");
            File.WriteAllText(file, SyntheticExportWriter.ToHtml(race, layout), new UTF8Encoding(false));
            count++;
        }
        File.WriteAllText(Path.Combine(outDir, "README.txt"),
            "Every SYNTHETIC_*.html file in this folder is SYNTHETIC TEST DATA generated by NR2003 Season Manager DataTools.\n" +
            "They imitate the general layout of NR2003 HTML result exports for testing the importer.\n" +
            "They are NOT real NR2003 exports and NOT real race results. Driver names/numbers come from the historical catalog; finishing orders are random.\n\n" +
            "REAL_nr2003_export_cup_2026_daytona.html is a real \"EXPORTED STANDINGS\" page saved by NR2003 itself (a user's\n" +
            "fictional 2026 Cup race at Daytona, 20 laps): practice, qualifying, happy hour, race and penalties on one page.\n" +
            "The importer uses only the \"Session: Race\" table.\n");
        Console.WriteLine($"samples={count} -> {outDir}");
        return 0;
    }
}

/// <summary>Writes the preset reference section of RULES_AND_SOURCES.md straight from the locked preset definitions.</summary>
public static class RulesDocCommand
{
    public static int Run(Dictionary<string, string> o)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!-- generated by: dotnet run --project src/NR2003.SeasonManager.DataTools -- rulesdoc --out docs/PRESETS.md -->");
        sb.AppendLine("# Locked historical presets (generated from the code)");
        sb.AppendLine();
        sb.AppendLine("Every value below is read from `RulesPresets` at generation time. The SHA-256 is the hash stored in each season's rules snapshot; Rules Audit compares the two.");
        foreach (var r in RulesPresets.All())
        {
            sb.AppendLine();
            sb.AppendLine($"## {r.Name}");
            sb.AppendLine();
            sb.AppendLine($"* Id: `{r.Id}` · series `{r.Series.Code()}` · year {r.Year} · mechanism {r.Mechanism} · {r.StandardRaceCount} races");
            sb.AppendLine($"* Snapshot SHA-256: `{r.ComputeHash()}`");
            var f = r.FinishPoints;
            var table = Enumerable.Range(1, 43).Select(f.PointsFor).ToList();
            sb.AppendLine($"* Finishing points (P1–P43): {string.Join(", ", table)}");
            var b = r.Bonuses;
            var bonus = new List<string>();
            if (b.WinBonus != 0) bonus.Add($"win +{b.WinBonus}");
            if (b.LedLapBonus != 0) bonus.Add($"led a lap +{b.LedLapBonus}");
            if (b.MostLapsLedBonus != 0) bonus.Add($"most laps led +{b.MostLapsLedBonus}");
            if (b.StageCount > 0) bonus.Add($"{b.StageCount} stages paying {string.Join("/", b.StagePoints)} (P1 down)");
            if (b.FastestLapPoints != 0) bonus.Add($"fastest lap +{b.FastestLapPoints}");
            sb.AppendLine($"* Bonuses: {(bonus.Count == 0 ? "none" : string.Join(" · ", bonus))}");
            if (r.Postseason is { } p)
            {
                sb.AppendLine($"* Postseason: {p.DisplayName} · {p.FieldSize} drivers · {p.RaceCount} races · qualification {p.Qualification} · reset {p.Reset.Kind} · champion {p.ChampionMode}");
                if (p.Reset.SeedTable.Count > 0) sb.AppendLine($"* Seed reset table: {string.Join(", ", p.Reset.SeedTable)}");
                if (p.Reset.BasePoints > 0) sb.AppendLine($"* Reset base {p.Reset.BasePoints} + {p.Reset.PointsPerRegularSeasonWin} per regular-season win");
                foreach (var rd in p.Rounds) sb.AppendLine($"  * {rd.Name}: {rd.RaceCount} race(s), {rd.Drivers} drivers, reset to {rd.ResetPoints}");
            }
            else sb.AppendLine("* Postseason: none (full-season points champion)");
            sb.AppendLine($"* Standings tie-breaks: {string.Join(" → ", r.StandingsTieBreaks)}");
            if (r.RoundTieBreaks.Count > 0) sb.AppendLine($"* Round tie-breaks: {string.Join(" → ", r.RoundTieBreaks)}");
            sb.AppendLine();
            foreach (var l in r.Explanation.Split('\n', StringSplitOptions.RemoveEmptyEntries)) sb.AppendLine("> " + l.Trim());
            if (r.Assumptions.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Assumptions / NR2003 adaptations:");
                foreach (var a in r.Assumptions) sb.AppendLine($"* {a}");
            }
            sb.AppendLine();
            sb.AppendLine("Sources:");
            foreach (var s in r.Sources) sb.AppendLine($"* {s}");
        }
        File.WriteAllText(o.Req("out"), sb.ToString(), new UTF8Encoding(false));
        Console.WriteLine($"wrote {o["out"]}");
        return 0;
    }
}
