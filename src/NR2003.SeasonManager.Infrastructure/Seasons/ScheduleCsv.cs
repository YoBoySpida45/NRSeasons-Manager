using System.Globalization;
using NR2003.SeasonManager.Infrastructure.Catalog;

namespace NR2003.SeasonManager.Infrastructure.Seasons;

/// <summary>
/// Simple schedule interchange: CSV with header <c>race,track,event,date,laps</c> (race/date/laps optional).
/// Rows are taken in file order unless every row has a race number, in which case they are sorted by it.
/// </summary>
public static class ScheduleCsv
{
    public const string Header = "race,track,event,date,laps";

    public static IReadOnlyList<NewScheduleEvent> Parse(string text, out IReadOnlyList<string> problems)
    {
        var errs = new List<string>();
        var rows = new List<(int? race, NewScheduleEvent ev)>();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        Dictionary<string, int>? cols = null;
        for (var n = 0; n < lines.Length; n++)
        {
            var line = lines[n].Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var cells = Csv.SplitLine(line);
            if (cols is null)
            {
                var lower = cells.Select(c => c.Trim().ToLowerInvariant()).ToList();
                if (lower.Contains("track"))
                {
                    cols = lower.Select((c, i) => (c, i)).GroupBy(x => x.c).ToDictionary(g => g.Key, g => g.First().i);
                    continue;
                }
                cols = new() { ["track"] = 0, ["event"] = 1 };
            }
            string? Cell(string name) => cols.TryGetValue(name, out var i) && i < cells.Count && cells[i].Trim().Length > 0 ? cells[i].Trim() : null;
            var track = Cell("track");
            if (track is null) { errs.Add($"Line {n + 1}: track is required."); continue; }
            var name = Cell("event") ?? Cell("name") ?? track;
            DateOnly? date = null;
            if (Cell("date") is string ds)
            {
                if (DateOnly.TryParse(ds, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) date = d;
                else errs.Add($"Line {n + 1}: date '{ds}' is not a valid date (use YYYY-MM-DD).");
            }
            int? laps = null;
            if (Cell("laps") is string ls)
            {
                if (int.TryParse(ls, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) && l > 0) laps = l;
                else errs.Add($"Line {n + 1}: laps '{ls}' is not a positive number.");
            }
            int? race = int.TryParse(Cell("race"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) ? r : null;
            rows.Add((race, new NewScheduleEvent(track, name, date, laps)));
        }
        if (rows.Count > 0 && rows.All(x => x.race is not null))
        {
            var dupes = rows.GroupBy(x => x.race).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            if (dupes.Count > 0) errs.Add($"Duplicate race numbers: {string.Join(", ", dupes)}.");
            rows = rows.OrderBy(x => x.race).ToList();
        }
        problems = errs;
        return rows.Select(x => x.ev).ToList();
    }

    public static string Write(IEnumerable<ScheduleEvent> events)
    {
        var sb = new System.Text.StringBuilder(Header).Append('\n');
        foreach (var e in events.OrderBy(e => e.RaceIndex))
            sb.Append(Csv.Line(e.RaceIndex, e.Track, e.EventName, e.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), e.Laps)).Append('\n');
        return sb.ToString();
    }
}
