using NR2003.SeasonManager.Core.Domain;
using NR2003.SeasonManager.Core.Rules;
using NR2003.SeasonManager.Infrastructure.Import;
using NR2003.SeasonManager.Infrastructure.Seasons;
using NR2003.SeasonManager.Core.Calculation;
using NR2003.SeasonManager.Tests.Support;

namespace NR2003.SeasonManager.Tests.Infrastructure;

/// <summary>
/// A real NR2003 export ("NASCAR Racing 2003 Season EXPORTED STANDINGS"): practice, qualifying, happy hour and the
/// race ("Session: Race" → "OFFICIAL STANDINGS", columns F S # DRIVER INTERVAL LAPS LED POINTS STATUS) plus a
/// penalties table, all on one Latin-1 page with unclosed &lt;TR&gt; tags.
/// </summary>
public class RealExportTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly Lazy<NR2003.SeasonManager.Infrastructure.Catalog.DriverCatalog> Catalog = new(NR2003.SeasonManager.Infrastructure.Catalog.DriverCatalog.LoadEmbedded);
    private const string File_ = "real_nr2003_cup_2026_daytona.html";
    private static byte[] Bytes() => File.ReadAllBytes(TestEnv.Fixture("Parser", File_));
    private static ParsedExport Parse() => Nr2003ResultsParser.Parse(ImportService.DecodeHtml(Bytes()), File_);

    [Fact]
    public void The_race_session_is_found_among_practice_qualifying_and_happy_hour()
    {
        var p = Parse();
        foreach (var i in p.Issues) output.WriteLine($"{i.Code}: {i.Message}");
        Assert.True(p.Success, string.Join(" ", p.Errors.Select(e => e.Message)));
        Assert.Equal(SessionKind.Race, p.Session);
        Assert.Contains("Session: Race", p.FormatName, StringComparison.Ordinal);
        Assert.Equal("DAYTONA INTERNATIONAL SPEEDWAY", p.Track);
        Assert.Equal(20, p.TotalLaps);
        Assert.Equal(43, p.Rows.Count);
        Assert.True(p.HasLapsLed);
        Assert.True(p.HasPositions);
        Assert.Equal(Enumerable.Range(1, 43), p.Rows.Select(r => r.Position!.Value));

        var winner = p.Rows[0];
        Assert.Equal(("9", "Chase Elliott", 2, 20, 1, "Running", 180), (winner.CarNumber, winner.DriverName, winner.StartPosition!.Value, winner.Laps!.Value, winner.LapsLed!.Value, winner.Status, winner.ExportPoints!.Value));
        // "7*" marks the most laps led in NR2003's export
        Assert.Equal(7, p.Rows.Single(r => r.DriverName == "John Hunter Nemechek").LapsLed);
        Assert.Equal("Fuel Lk", p.Rows.Single(r => r.CarNumber == "41").Status);
        Assert.Equal(17, p.Rows.Single(r => r.CarNumber == "11").Laps);
        // the qualifying / practice tables are recognised and not used
        Assert.Contains(p.Candidates, c => c.Kind == SessionKind.Qualifying);
        Assert.Equal(2, p.Candidates.Count(c => c.Kind == SessionKind.Practice));
        Assert.DoesNotContain(p.Errors, _ => true);
    }

    [Fact]
    public void Imports_into_a_2026_Cup_season_and_scores_with_the_season_rules()
    {
        using var env = new TestEnv(Catalog.Value);
        var rules = RulesPresets.Get(RulesPresets.Cup2026Chase);
        var roster = env.Services.Catalog.TopRoster(SeriesId.Cup, 2026, 40);
        var season = env.Services.Seasons.CreateSeason(new NewSeasonRequest
        {
            Name = "2026 Cup",
            Year = 2026,
            Series = SeriesId.Cup,
            Rules = rules,
            Events = Enumerable.Range(1, rules.StandardRaceCount).Select(i => new NewScheduleEvent(i == 1 ? "Daytona International Speedway" : $"Track {i}", $"Race {i}", null, 200)).ToList(),
            Roster = roster.Select(a => new NewRosterEntry(a.DriverName, a.CarNumber, a.Teams.FirstOrDefault())).ToList(),
        });
        var ev = env.Services.Seasons.GetSchedule(season.Id)[0];
        var preview = env.Services.Imports.Preview(season.Id, ev.Id, Bytes(), File_);
        foreach (var w in preview.Warnings) output.WriteLine("warning: " + w);
        foreach (var e in preview.Errors) output.WriteLine("error: " + e);
        foreach (var r in preview.Rows) output.WriteLine($"{r.Row.Position,2} #{r.Row.CarNumber,-3} {r.Row.DriverName,-24} -> {r.Match.Best.DisplayName} ({r.Match.Best.Kind} {r.Match.Best.Confidence:P0}) pts={r.PreviewScore?.Total} pairing={r.Pairing?.Status}");
        Assert.True(preview.CanCommit, string.Join(" ", preview.Errors));

        // export spellings of roster drivers match without review
        string MatchFor(string exported) => preview.Rows.Single(r => r.Row.DriverName == exported).Match.Best.DisplayName;
        Assert.Equal("A. J. Allmendinger", MatchFor("Aj Allmendinger"));
        Assert.Equal("Chase Elliott", MatchFor("Chase Elliott"));
        Assert.Equal(MatchKind.New, preview.Rows.Single(r => r.Row.DriverName == "Mark Intimicock").Match.Best.Kind);

        env.Services.Imports.Commit(preview);
                var sheet = env.Services.Seasons.GetResult(season.Id).Races.Single(r => r.RaceIndex == 1);
        var win = sheet.Scores.Single(r => r.FinishPosition == 1);
        // 2026 Cup: 55 for the win (40 + bonus) under the season's own rules, not NR2003's 180
        Assert.True(win.IsRaceWinner);
        Assert.Equal(rules.FinishPoints.PointsFor(1) + win.WinBonus + win.LedLapBonus + win.MostLapsLedBonus + win.StagePoints + win.FastestLapPoints, win.Total - win.ManualAdjustment - win.PenaltyAdjustment);
        Assert.True(win.Total < 100);
        var mostLed = sheet.Scores.Single(r => r.LapsLed == 7);
        Assert.True(mostLed.MostLapsLedBonus > 0 || rules.Bonuses.MostLapsLedBonus == 0);
        Assert.Equal(43, sheet.Scores.Count);
    }
}
