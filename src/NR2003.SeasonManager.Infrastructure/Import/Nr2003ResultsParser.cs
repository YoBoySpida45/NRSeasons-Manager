using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using NR2003.SeasonManager.Core.Domain;

namespace NR2003.SeasonManager.Infrastructure.Import;

public enum ResultColumn
{
    Position,
    Start,
    Car,
    Driver,
    Laps,
    LapsLed,
    Status,
    Time,
    Points,
    Team,
    Make,
    Other,
}

public enum SessionKind
{
    Unknown,
    Race,
    Qualifying,
    Practice,
    Standings,
    EntryList,
}

public sealed record ParsedResultRow
{
    public int RowNumber { get; init; }
    public int? Position { get; init; }
    public int? StartPosition { get; init; }
    public string CarNumber { get; init; } = "";
    public string DriverName { get; init; } = "";
    public int? Laps { get; init; }
    public int? LapsLed { get; init; }
    public string Status { get; init; } = "";
    public string? Time { get; init; }
    public int? ExportPoints { get; init; }
    public string? Team { get; init; }
    public IReadOnlyList<string> RawCells { get; init; } = [];
    public bool Truncated { get; init; }
}

public sealed record ParseIssue(string Code, string Message, bool IsError, int? Row = null);

public sealed record TableCandidate(int TableIndex, string Context, double Score, SessionKind Kind, IReadOnlyList<string> Headers, int Rows, string Verdict);

public sealed record ParsedExport
{
    public bool Success { get; init; }
    public string FormatName { get; init; } = "";
    public double Confidence { get; init; }
    public SessionKind Session { get; init; }
    public string? Title { get; init; }
    public string? Track { get; init; }
    public string? SeriesHint { get; init; }
    public int? TotalLaps { get; init; }
    public IReadOnlyList<string> Headers { get; init; } = [];
    public IReadOnlyDictionary<int, ResultColumn> ColumnMap { get; init; } = new Dictionary<int, ResultColumn>();
    public IReadOnlyList<ParsedResultRow> Rows { get; init; } = [];
    public IReadOnlyList<ParseIssue> Issues { get; init; } = [];
    public IReadOnlyList<TableCandidate> Candidates { get; init; } = [];
    public bool HasLapsLed => ColumnMap.Values.Contains(ResultColumn.LapsLed);
    public bool HasPositions => ColumnMap.Values.Contains(ResultColumn.Position);
    public IEnumerable<ParseIssue> Errors => Issues.Where(i => i.IsError);
    public IEnumerable<ParseIssue> Warnings => Issues.Where(i => !i.IsError);
}

/// <summary>
/// Heuristic parser for NR2003 "race results" HTML exports. NR2003 has no CSV/JSON results export, and
/// templates vary (extra tables, spacing, entities, localized headings, old styles), so the parser scores
/// every table by headings and content, picks the race-results table, and reports everything it could not
/// understand instead of inventing data.
/// </summary>
public static class Nr2003ResultsParser
{
    private static readonly (ResultColumn Column, string[] Names)[] Synonyms =
    [
        (ResultColumn.LapsLed, ["laps led", "lapsled", "led", "ll", "laps lead", "lead laps", "led laps", "voltas lideradas", "tours menes"]),
        (ResultColumn.Position, ["f", "pos", "fin", "finish", "fin pos", "finpos", "position", "place", "p", "pl", "rank", "finish pos", "pos.", "platz", "posicion", "position finale"]),
        (ResultColumn.Start, ["s", "st", "start", "grid", "qual", "started", "start pos", "sp", "st pos", "qualified", "starting position"]),
        (ResultColumn.Car, ["car", "#", "no", "num", "number", "car #", "car no", "car number", "cr", "car#", "nr", "numero"]),
        (ResultColumn.Driver, ["driver", "name", "driver name", "drivers", "pilot", "fahrer", "piloto", "pilote"]),
        (ResultColumn.Laps, ["laps", "lap", "laps completed", "completed", "lps", "laps run", "runde", "vueltas", "tours"]),
        (ResultColumn.Status, ["status", "reason", "condition", "running", "out", "state", "retired", "reason out", "estado"]),
        (ResultColumn.Time, ["time", "interval", "behind", "gap", "diff", "margin", "race time", "time/behind", "time behind"]),
        (ResultColumn.Points, ["pts", "points", "pnts", "pts.", "punkte", "puntos"]),
        (ResultColumn.Team, ["team", "owner", "sponsor", "team name"]),
        (ResultColumn.Make, ["make", "car make", "manufacturer", "mfr"]),
    ];

    public static ResultColumn ClassifyHeader(string header)
    {
        var h = NormalizeHeader(header);
        if (h.Length == 0) return ResultColumn.Other;
        foreach (var (col, names) in Synonyms)
            if (names.Contains(h)) return col;
        if (h.Contains("led", StringComparison.Ordinal)) return ResultColumn.LapsLed;
        if (h.Contains("driver", StringComparison.Ordinal)) return ResultColumn.Driver;
        if (h.StartsWith("car", StringComparison.Ordinal)) return ResultColumn.Car;
        if (h.StartsWith("lap", StringComparison.Ordinal)) return ResultColumn.Laps;
        if (h.StartsWith("fin", StringComparison.Ordinal)) return ResultColumn.Position;
        return ResultColumn.Other;
    }

    private static string NormalizeHeader(string s) =>
        Regex.Replace(Clean(s).ToLowerInvariant().Replace(":", "", StringComparison.Ordinal), @"\s+", " ").Trim();

    private static string Clean(string? s) =>
        Regex.Replace((s ?? "").Replace(' ', ' ').Replace('\t', ' '), @"\s+", " ").Trim();

    public static ParsedExport ParseFile(string path) => Parse(File.ReadAllText(path), Path.GetFileName(path));

    public static ParsedExport Parse(string html, string? fileName = null)
    {
        var issues = new List<ParseIssue>();
        if (string.IsNullOrWhiteSpace(html))
            return Fail("empty", "The file is empty.", issues);
        if (!html.Contains("<table", StringComparison.OrdinalIgnoreCase))
            return Fail("no-table", "Unsupported format: no HTML table was found. Export the RACE RESULTS page from NR2003 (Standings/Results screen → Export) as HTML.", issues);

        var doc = new HtmlParser().ParseDocument(html);
        var title = Clean(doc.Title);
        var bodyText = Clean(doc.Body?.TextContent);
        var tables = doc.QuerySelectorAll("table").ToList();

        var candidates = new List<(TableCandidate Info, IElement Table, int HeaderRow, List<List<string>> Rows, Dictionary<int, ResultColumn> Map)>();
        for (var t = 0; t < tables.Count; t++)
        {
            var table = tables[t];
            if (table.QuerySelector("table") is not null) continue; // layout wrapper; inner tables are scored on their own
            var rows = table.QuerySelectorAll("tr").Where(tr => ReferenceEquals(tr.Closest("table"), table))
                .Select(tr => tr.Children.Where(c => c.LocalName is "td" or "th").Select(c => Clean(c.TextContent)).ToList())
                .Where(r => r.Count > 0 && r.Any(c => c.Length > 0))
                .ToList();
            if (rows.Count == 0) continue;

            var headerRow = -1;
            Dictionary<int, ResultColumn> map = [];
            for (var i = 0; i < Math.Min(rows.Count, 4); i++)
            {
                var m = new Dictionary<int, ResultColumn>();
                for (var c = 0; c < rows[i].Count; c++)
                {
                    var col = ClassifyHeader(rows[i][c]);
                    if (col != ResultColumn.Other && !m.ContainsValue(col)) m[c] = col;
                }
                if (m.Count >= 2 && m.ContainsValue(ResultColumn.Driver)) { headerRow = i; map = m; break; }
            }

            var context = ContextFor(table);
            var (kind, contextScore) = ClassifyContext(context);
            double score = contextScore;
            var verdict = new List<string>();
            if (headerRow < 0)
            {
                verdict.Add("no recognizable header row with a Driver column");
                score -= 20;
            }
            else
            {
                score += 6; // driver
                if (map.ContainsValue(ResultColumn.Position)) score += 3; else verdict.Add("no position column");
                if (map.ContainsValue(ResultColumn.Car)) score += 2; else verdict.Add("no car column");
                if (map.ContainsValue(ResultColumn.Laps)) score += 2;
                if (map.ContainsValue(ResultColumn.LapsLed)) score += 2;
                if (map.ContainsValue(ResultColumn.Status)) score += 2;
                var dataRows = rows.Count - headerRow - 1;
                if (dataRows >= 3) score += 1;
                var headersText = string.Join(" ", rows[headerRow]).ToLowerInvariant();
                if (kind == SessionKind.Unknown)
                {
                    if (!map.ContainsValue(ResultColumn.Laps) && Regex.IsMatch(headersText, @"\b(speed|mph|best|lap time|best lap|qual time)\b")) { kind = SessionKind.Qualifying; score -= 6; verdict.Add("looks like qualifying/practice (speed/best-lap columns)"); }
                    else if (!map.ContainsValue(ResultColumn.Laps) && map.ContainsValue(ResultColumn.Points) && Regex.IsMatch(headersText, @"\b(behind|starts|wins|top 5|top5)\b")) { kind = SessionKind.Standings; score -= 6; verdict.Add("looks like championship standings"); }
                    else if (map.ContainsValue(ResultColumn.Laps) || map.ContainsValue(ResultColumn.Status)) kind = SessionKind.Race;
                }
            }
            candidates.Add((new TableCandidate(t, context, score, kind, headerRow >= 0 ? rows[headerRow] : [], rows.Count, string.Join("; ", verdict)), table, headerRow, rows, map));
        }

        var infos = candidates.Select(c => c.Info).ToList();
        var best = candidates.Where(c => c.HeaderRow >= 0).OrderByDescending(c => c.Info.Score).FirstOrDefault();
        if (best.Table is null)
            return Fail("no-results-table", "Unsupported format: none of the tables has a recognizable results header (Pos/Fin, Car/#, Driver, Laps, Led, Status). Nothing was imported.", issues, infos, title);

        if (best.Info.Kind is SessionKind.Qualifying or SessionKind.Practice or SessionKind.Standings or SessionKind.EntryList)
        {
            var what = best.Info.Kind switch
            {
                SessionKind.Qualifying => "a QUALIFYING export",
                SessionKind.Practice => "a PRACTICE / HAPPY HOUR export",
                SessionKind.Standings => "a POINTS STANDINGS export",
                _ => "an ENTRY LIST export",
            };
            return Fail("wrong-session", $"This file looks like {what}, not race results. In NR2003 open the race's Results, choose the Race session and export that HTML.", issues, infos, title);
        }

        // ---- rows
        var header = best.Rows[best.HeaderRow];
        var columns = best.Map;
        var parsed = new List<ParsedResultRow>();
        var rowNo = 0;
        for (var i = best.HeaderRow + 1; i < best.Rows.Count; i++)
        {
            var cells = best.Rows[i];
            if (cells.Count >= 2 && columns.All(kv => kv.Key < cells.Count && ClassifyHeader(cells[kv.Key]) == kv.Value)) continue; // repeated header
            if (cells.All(c => c.Length == 0)) continue;
            rowNo++;
            string Cell(ResultColumn col)
            {
                var idx = columns.FirstOrDefault(kv => kv.Value == col);
                return columns.ContainsValue(col) && idx.Key < cells.Count ? cells[idx.Key] : "";
            }
            var truncated = cells.Count < header.Count;
            var driver = Cell(ResultColumn.Driver);
            if (driver.Length == 0)
            {
                if (cells.Count == 1 || cells.Count(c => c.Length > 0) <= 1) continue; // spacer / footer row
                issues.Add(new ParseIssue("row-no-driver", $"Row {rowNo} has no driver name and was skipped: [{string.Join(" | ", cells)}]", false, rowNo));
                continue;
            }
            if (truncated) issues.Add(new ParseIssue("row-truncated", $"Row {rowNo} ({driver}) is truncated: {cells.Count} of {header.Count} cells.", false, rowNo));

            var posText = Cell(ResultColumn.Position);
            int? pos = ParseInt(posText);
            if (columns.ContainsValue(ResultColumn.Position) && pos is null)
                issues.Add(new ParseIssue("row-bad-position", $"Row {rowNo} ({driver}) has an unreadable position '{posText}'.", false, rowNo));

            parsed.Add(new ParsedResultRow
            {
                RowNumber = rowNo,
                Position = pos,
                StartPosition = ParseInt(Cell(ResultColumn.Start)),
                CarNumber = DriverNames.CarNumber(Cell(ResultColumn.Car)),
                DriverName = Clean(driver),
                Laps = ParseInt(Cell(ResultColumn.Laps)),
                LapsLed = ParseInt(Cell(ResultColumn.LapsLed)),
                Status = Cell(ResultColumn.Status),
                Time = NullIfEmpty(Cell(ResultColumn.Time)),
                ExportPoints = ParseInt(Cell(ResultColumn.Points)),
                Team = NullIfEmpty(Cell(ResultColumn.Team)),
                RawCells = cells,
                Truncated = truncated,
            });
        }

        if (!columns.ContainsValue(ResultColumn.Position))
        {
            issues.Add(new ParseIssue("no-position-column", "No finishing-position column: positions were taken from row order. Check the preview carefully.", false));
            parsed = parsed.Select((r, i) => r with { Position = i + 1 }).ToList();
        }
        if (!columns.ContainsValue(ResultColumn.Car))
            issues.Add(new ParseIssue("no-car-column", "No car-number column: drivers will be matched by name only and number art will use the roster number.", false));
        if (!columns.ContainsValue(ResultColumn.LapsLed))
            issues.Add(new ParseIssue("no-laps-led", "No laps-led column: led-a-lap and most-laps-led bonuses are unknown and must be entered (or the race stays provisional).", false));
        foreach (var unknown in header.Select((h, i) => (h, i)).Where(x => !columns.ContainsKey(x.i) && x.h.Length > 0))
            issues.Add(new ParseIssue("unrecognized-column", $"Column '{unknown.h}' was not recognized and is kept only as a raw cell.", false));

        Validate(parsed, issues);

        var totalLaps = parsed.Select(r => r.Laps ?? 0).DefaultIfEmpty(0).Max();
        var lapsFromText = Regex.Match(bodyText, @"(\d{1,4})\s+laps\b", RegexOptions.IgnoreCase);
        var track = DetectTrack(doc, title);
        // Only the title and headings: driver names in the tables (e.g. Kyle Busch) must not look like a series name.
        var headings = string.Join(" ", doc.QuerySelectorAll("h1,h2,h3,h4,h5,h6").Select(h => h.TextContent));
        var seriesHint = DetectSeries(title + " " + headings);

        var confidence = Math.Clamp(best.Info.Score / 22.0, 0, 1);
        if (parsed.Count < 2) { issues.Add(new ParseIssue("too-few-rows", "The race table has fewer than two result rows.", true)); }
        var second = candidates.Where(c => !ReferenceEquals(c.Table, best.Table) && c.HeaderRow >= 0).OrderByDescending(c => c.Info.Score).FirstOrDefault();
        if (second.Table is not null && Math.Abs(second.Info.Score - best.Info.Score) < 3)
        {
            issues.Add(new ParseIssue("ambiguous-table", $"Two tables look like results (#{best.Info.TableIndex + 1} chosen over #{second.Info.TableIndex + 1}). Confirm the preview.", false));
            confidence *= 0.8;
        }

        return new ParsedExport
        {
            Success = !issues.Any(i => i.IsError),
            FormatName = $"NR2003 HTML results (table {best.Info.TableIndex + 1} of {tables.Count}{(best.Info.Context.Length > 0 ? $", \"{Truncate(best.Info.Context, 40)}\"" : "")})",
            Confidence = Math.Round(confidence, 2),
            Session = SessionKind.Race,
            Title = title,
            Track = track,
            SeriesHint = seriesHint,
            TotalLaps = totalLaps > 0 ? totalLaps : (lapsFromText.Success ? int.Parse(lapsFromText.Groups[1].Value, CultureInfo.InvariantCulture) : null),
            Headers = header,
            ColumnMap = columns,
            Rows = parsed,
            Issues = issues,
            Candidates = infos,
        };
    }

    public static void Validate(IReadOnlyList<ParsedResultRow> rows, List<ParseIssue> issues)
    {
        foreach (var g in rows.Where(r => r.Position is not null).GroupBy(r => r.Position))
            if (g.Count() > 1) issues.Add(new ParseIssue("duplicate-position", $"Position {g.Key} appears {g.Count()} times ({string.Join(", ", g.Select(r => r.DriverName))}).", true));
        var positions = rows.Where(r => r.Position is not null).Select(r => r.Position!.Value).OrderBy(x => x).ToList();
        for (var expected = 1; expected <= (positions.Count == 0 ? 0 : positions[^1]); expected++)
            if (!positions.Contains(expected)) issues.Add(new ParseIssue("missing-position", $"No driver is classified in position {expected}.", false));
        foreach (var g in rows.Where(r => r.CarNumber.Length > 0).GroupBy(r => r.CarNumber))
            if (g.Count() > 1) issues.Add(new ParseIssue("duplicate-car", $"Car #{g.Key} appears {g.Count()} times ({string.Join(", ", g.Select(r => r.DriverName))}).", false));
        foreach (var g in rows.GroupBy(r => DriverNames.Normalize(r.DriverName)))
            if (g.Count() > 1) issues.Add(new ParseIssue("duplicate-driver", $"Driver '{g.First().DriverName}' appears {g.Count()} times.", true));
        var maxLaps = rows.Select(r => r.Laps ?? 0).DefaultIfEmpty(0).Max();
        var totalLed = rows.Sum(r => r.LapsLed ?? 0);
        if (maxLaps > 0 && totalLed > maxLaps) issues.Add(new ParseIssue("led-exceeds-laps", $"Laps led add up to {totalLed}, more than the {maxLaps}-lap race distance.", false));
        foreach (var r in rows.Where(r => r.LapsLed is int l && r.Laps is int c && l > c))
            issues.Add(new ParseIssue("led-exceeds-completed", $"{r.DriverName} led {r.LapsLed} laps but completed only {r.Laps}.", false, r.RowNumber));
        foreach (var r in rows.Where(r => r.Position is null))
            issues.Add(new ParseIssue("missing-row-position", $"{r.DriverName} has no finishing position.", true, r.RowNumber));
    }

    private static ParsedExport Fail(string code, string message, List<ParseIssue> issues, IReadOnlyList<TableCandidate>? candidates = null, string? title = null)
    {
        issues.Add(new ParseIssue(code, message, true));
        return new ParsedExport { Success = false, FormatName = "Unsupported", Issues = issues, Candidates = candidates ?? [], Title = title };
    }

    private static int? ParseInt(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var m = Regex.Match(s, @"-?\d+");
        return m.Success && int.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;
    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    /// <summary>Text near the table: caption, preceding headings / bold text, up to a few siblings back.</summary>
    private static string ContextFor(IElement table)
    {
        var parts = new List<string>();
        var caption = table.QuerySelector("caption");
        if (caption is not null) parts.Add(Clean(caption.TextContent));
        IElement? node = table;
        var hops = 0;
        while (node is not null && hops < 6 && parts.Sum(p => p.Length) < 200)
        {
            var prev = node.PreviousElementSibling;
            while (prev is not null && hops < 6)
            {
                if (prev.LocalName == "table") { hops = 6; break; }
                var text = Clean(prev.TextContent);
                if (text.Length > 0)
                {
                    parts.Add(text.Length > 120 ? text[^120..] : text);
                    hops++;
                    // NR2003's own export puts "OFFICIAL STANDINGS" under "Session: Race": keep going to the session heading
                    if (Regex.IsMatch(prev.LocalName, "^h[1-6]$") && !Regex.IsMatch(text, @"^(un)?official (standings|results)$", RegexOptions.IgnoreCase)) { hops = 6; break; }
                }
                prev = prev.PreviousElementSibling;
            }
            node = node.ParentElement;
            if (node?.LocalName is "body" or "html") break;
        }
        return string.Join(" | ", parts);
    }

    private static (SessionKind Kind, double Score) ClassifyContext(string context)
    {
        var c = context.ToLowerInvariant();
        // Only the nearest heading counts most: the first part is closest to the table.
        var first = c.Split('|').FirstOrDefault()?.Trim() ?? "";
        bool Has(string s, string p) => Regex.IsMatch(s, p);
        // NR2003's own "EXPORTED STANDINGS" page: every table follows a "Session: Practice / Qualifying / Happy Hour / Race" heading
        var session = c.Split('|').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith("session:", StringComparison.Ordinal));
        if (session is not null)
        {
            if (Has(session, @"session:\s*race\b")) return (SessionKind.Race, 10);
            if (Has(session, @"qualif")) return (SessionKind.Qualifying, -12);
            if (Has(session, @"practice|happy hour|warm ?up")) return (SessionKind.Practice, -12);
        }
        if (Has(first, @"qualif|qualy|time trial")) return (SessionKind.Qualifying, -12);
        if (Has(first, @"practice|happy hour|warm ?up|final practice")) return (SessionKind.Practice, -12);
        if (Has(first, @"standings|championship points|point standings|points standings")) return (SessionKind.Standings, -10);
        if (Has(first, @"entry list|entries|entrants")) return (SessionKind.EntryList, -10);
        if (Has(first, @"race results?|final results?|race classification|results? - race|official results|unofficial results|race$|^race\b|session: race|corrida|rennen|carrera|course")) return (SessionKind.Race, 8);
        if (Has(c, @"race results?|final results?|session: race")) return (SessionKind.Race, 4);
        if (Has(c, @"qualif")) return (SessionKind.Unknown, -2);
        return (SessionKind.Unknown, 0);
    }

    private static string? DetectTrack(IDocument doc, string title)
    {
        var candidates = doc.QuerySelectorAll("h1,h2,h3,h4,b,strong,td,p,div").Select(e => Clean(e.TextContent)).Prepend(title);
        foreach (var t in candidates)
        {
            var m = Regex.Match(t, @"(?:Track|Circuit|Venue)\s*[:\-]\s*([^|\n]{3,60})", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value.Trim();
        }
        foreach (var t in candidates)
        {
            if (t.Length > 80) continue;
            var m = Regex.Match(t, @"([A-Z][\w'.&\- ]{2,50}(?:Speedway|Raceway|Motor Speedway|International Speedway|Superspeedway|Motorplex|Raceway Park|Road Course|Speedpark|Short Track|Oval|Circuit|Glen|Point))", RegexOptions.None);
            if (m.Success) return m.Groups[1].Value.Trim();
        }
        return null;
    }

    private static string? DetectSeries(string text)
    {
        var t = text.ToLowerInvariant();
        if (Regex.IsMatch(t, @"\btruck series|craftsman truck|camping world truck|gander (rv|outdoors) truck|\btrucks?\b")) return "truck";
        if (Regex.IsMatch(t, @"busch (grand national )?series|busch grand national|nationwide series|xfinity series|o'?reilly (auto parts )?series|\bnxs\b")) return "nxs";
        if (Regex.IsMatch(t, @"winston cup|nextel cup|sprint cup|cup series|\bcup\b")) return "cup";
        return null;
    }
}
