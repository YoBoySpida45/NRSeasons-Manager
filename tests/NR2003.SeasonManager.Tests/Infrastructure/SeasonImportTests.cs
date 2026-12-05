using System.Text;
using NR2003.SeasonManager.Core.Calculation;
using NR2003.SeasonManager.Core.Domain;
using NR2003.SeasonManager.Core.Rules;
using NR2003.SeasonManager.Infrastructure.Catalog;
using NR2003.SeasonManager.Infrastructure.Import;
using NR2003.SeasonManager.Infrastructure.Persistence;
using NR2003.SeasonManager.Infrastructure.Seasons;
using NR2003.SeasonManager.Tests.Support;

namespace NR2003.SeasonManager.Tests.Infrastructure;

public class SeasonImportTests
{
    private static readonly string[] Numbers = ["00", "01", "07", "08", "48", "24", "88", "11", "2", "9", "14", "18"];

    private static List<SyntheticDriver> Field() =>
        Numbers.Select((n, i) => new SyntheticDriver($"Test Driver {(char)('A' + i)}", n, 50 - i * 2)).ToList();

    private static Season NewSeason(TestEnv env, string presetId, SeriesId series, int year, int races = 0, string name = "Test")
    {
        var rules = RulesPresets.Get(presetId);
        var count = races > 0 ? races : rules.StandardRaceCount;
        return env.Services.Seasons.CreateSeason(new NewSeasonRequest
        {
            Name = name,
            Year = year,
            Series = series,
            Rules = rules,
            Events = Enumerable.Range(1, count).Select(i => new NewScheduleEvent($"Track {i}", $"Race {i}", null, 200)).ToList(),
            Roster = Field().Select(d => new NewRosterEntry(d.Name, d.CarNumber)).ToList(),
        });
    }

    private static byte[] Html(int seed, IReadOnlyList<SyntheticDriver>? field = null, SyntheticLayout layout = SyntheticLayout.Classic) =>
        Encoding.UTF8.GetBytes(SyntheticExportWriter.ToHtml(SyntheticExportWriter.Simulate(field ?? Field(), $"Race {seed}", "Track", 200, seed), layout));

    private static ImportCommitResult Import(TestEnv env, Guid seasonId, int raceIndex, byte[] bytes, ImportDecisions? d = null)
    {
        var ev = env.Services.Seasons.GetSchedule(seasonId).Single(e => e.RaceIndex == raceIndex);
        var p = env.Services.Imports.Preview(seasonId, ev.Id, bytes, $"race{raceIndex}.html");
        return env.Services.Imports.Commit(p, d);
    }

    [Fact]
    public void Migrations_apply_once_and_are_idempotent()
    {
        using var env = new TestEnv();
        Assert.Equal(0, env.Services.Database.Migrate());
        using var c = env.Services.Database.Open();
        var v = Convert.ToInt32(Database.Scalar(c, null, "SELECT MAX(version) FROM schema_version"));
        Assert.Equal(Database.EmbeddedMigrations().Max(m => m.Version), v);
    }

    [Fact]
    public void Same_file_twice_is_idempotent_and_requires_explicit_choice()
    {
        using var env = new TestEnv();
        var s = NewSeason(env, RulesPresets.Cup2016Elimination, SeriesId.Cup, 2016);
        var bytes = Html(1);
        Import(env, s.Id, 1, bytes);
        var before = env.Services.Seasons.GetResult(s.Id).Current.Rows.Select(r => (r.DriverId, r.Points)).ToList();

        var ev1 = env.Services.Seasons.GetSchedule(s.Id)[0];
        var again = env.Services.Imports.Preview(s.Id, ev1.Id, bytes, "copy.html");
        Assert.Equal(DuplicateStatus.SameFileSameEvent, again.Duplicate);
        var ex = Assert.Throws<ImportException>(() => env.Services.Imports.Commit(again));
        Assert.Equal(DuplicateStatus.SameFileSameEvent, ex.Duplicate);

        // same bytes on a different race → must be explicit reassignment
        var ev2 = env.Services.Seasons.GetSchedule(s.Id)[1];
        var other = env.Services.Imports.Preview(s.Id, ev2.Id, bytes, "copy.html");
        Assert.Equal(DuplicateStatus.SameFileOtherEvent, other.Duplicate);
        Assert.Throws<ImportException>(() => env.Services.Imports.Commit(other));

        var after = env.Services.Seasons.GetResult(s.Id).Current.Rows.Select(r => (r.DriverId, r.Points)).ToList();
        Assert.Equal(before, after);
        Assert.Single(env.Services.Seasons.GetImportedFiles(s.Id));
        Assert.Single(env.Services.Seasons.GetRevisions(s.Id));
    }

    [Fact]
    public void Stored_copy_is_byte_identical_and_original_untouched()
    {
        using var env = new TestEnv();
        var s = NewSeason(env, RulesPresets.Truck2012FullSeason, SeriesId.Truck, 2012);
        var bytes = Html(5);
        var src = Path.Combine(env.Root, "export.html");
        File.WriteAllBytes(src, bytes);
        var ev = env.Services.Seasons.GetSchedule(s.Id)[0];
        env.Services.Imports.Commit(env.Services.Imports.Preview(s.Id, ev.Id, src));
        var rec = env.Services.Seasons.GetImportedFiles(s.Id).Single();
        Assert.Equal(ImportService.Sha256Hex(bytes), rec.Sha256);
        Assert.Equal(bytes, File.ReadAllBytes(rec.StoredPath));
        Assert.Equal(bytes, File.ReadAllBytes(src));
    }

    [Fact]
    public void Replacing_a_race_creates_revision_and_recalculates_later_standings()
    {
        using var env = new TestEnv();
        var s = NewSeason(env, RulesPresets.Truck2012FullSeason, SeriesId.Truck, 2012);
        for (var i = 1; i <= 3; i++) Import(env, s.Id, i, Html(i * 11));
        var r1 = env.Services.Seasons.GetResult(s.Id);
        var winner1 = r1.Races.Single(r => r.RaceIndex == 1).Scores.Single(x => x.FinishPosition == 1).DriverId;

        // corrected export for race 1 (different outcome)
        var res = Import(env, s.Id, 1, Html(999), new ImportDecisions { Mode = ImportMode.ReplaceWithRevision, Reason = "Corrected export" });
        Assert.Equal(2, res.RevisionNumber);
        var r2 = env.Services.Seasons.GetResult(s.Id);
        var winner2 = r2.Races.Single(r => r.RaceIndex == 1).Scores.Single(x => x.FinishPosition == 1).DriverId;
        Assert.Equal(3, r2.Snapshots.Count(sn => sn.AfterRaceIndex > 0));
        // totals equal the sum of active-revision race points
        foreach (var row in r2.Current.Rows)
            Assert.Equal(r2.Races.SelectMany(x => x.Scores).Where(x => x.DriverId == row.DriverId).Sum(x => x.Total), row.Points);
        var revs = env.Services.Seasons.GetRevisions(s.Id, env.Services.Seasons.GetSchedule(s.Id)[0].Id);
        Assert.Equal(2, revs.Count);
        Assert.Single(revs, r => r.IsActive);
        _ = winner1; _ = winner2;

        // roll back to revision 1 restores the original standings
        env.Services.Imports.ActivateRevision(s.Id, revs.Single(r => r.RevisionNumber == 1).EventId, revs.Single(r => r.RevisionNumber == 1).Id);
        var r3 = env.Services.Seasons.GetResult(s.Id);
        Assert.Equal(r1.Current.Rows.Select(x => (x.DriverId, x.Points)), r3.Current.Rows.Select(x => (x.DriverId, x.Points)));
    }

    [Fact]
    public void Seasons_are_isolated_from_each_other()
    {
        using var env = new TestEnv();
        var cup = NewSeason(env, RulesPresets.Cup2016Elimination, SeriesId.Cup, 2016, name: "Cup 2016");
        var truck = NewSeason(env, RulesPresets.Truck2026Chase, SeriesId.Truck, 2026, name: "Truck 2026");
        Import(env, cup.Id, 1, Html(1));
        Import(env, cup.Id, 2, Html(2));
        var truckBefore = env.Services.Seasons.GetResult(truck.Id);
        Assert.All(truckBefore.Current.Rows, r => Assert.Equal(0, r.Points));
        Import(env, truck.Id, 1, Html(3), new ImportDecisions { StagesKnown = false });
        Assert.Equal(2, env.Services.Seasons.GetResult(cup.Id).Races.Count(r => r.Scores.Count > 0));
        Assert.Single(env.Services.Seasons.GetResult(truck.Id).Races, r => r.Scores.Count > 0);
        // participants are per-season even when names coincide
        var cupIds = env.Services.Seasons.GetParticipants(cup.Id).Select(p => p.Id).ToHashSet();
        Assert.DoesNotContain(env.Services.Seasons.GetParticipants(truck.Id), p => cupIds.Contains(p.Id));
        // the snapshot of each season keeps its own rules
        Assert.Equal(RulesPresets.Cup2016Elimination, env.Services.Seasons.GetRulesSnapshot(cup.Id).RulesetId);
        Assert.Equal(RulesPresets.Truck2026Chase, env.Services.Seasons.GetRulesSnapshot(truck.Id).RulesetId);
        env.Services.Seasons.DeleteSeason(cup.Id);
        Assert.Single(env.Services.Seasons.ListSeasons());
        Assert.Single(env.Services.Seasons.GetResult(truck.Id).Races, r => r.Scores.Count > 0);
    }

    [Fact]
    public void Leading_zero_numbers_survive_html_sqlite_and_png_paths()
    {
        using var env = new TestEnv();
        var s = NewSeason(env, RulesPresets.Truck2012FullSeason, SeriesId.Truck, 2012);
        Import(env, s.Id, 1, Html(42));
        var numbers = env.Services.Seasons.GetEntryNumbers(s.Id).Values.ToHashSet();
        foreach (var n in new[] { "00", "01", "07", "08" }) Assert.Contains(n, numbers);
        var roster = env.Services.Seasons.GetParticipants(s.Id);
        Assert.Contains(roster, p => p.DefaultCarNumber == "07");
        var logo = env.Services.NumberLogos.Get(new(SeriesId.Truck, 2012, "Test Driver C", "07"));
        Assert.EndsWith(Path.Combine("truck", "2012", "test-driver-c", "07.png"), logo.Path);
        Assert.True(File.Exists(logo.Path));
    }

    [Fact]
    public void Driver_changes_car_within_a_season_keeps_event_numbers()
    {
        using var env = new TestEnv();
        var s = NewSeason(env, RulesPresets.Truck2012FullSeason, SeriesId.Truck, 2012);
        Import(env, s.Id, 1, Html(1));
        var field2 = Field().Select(d => d.Name == "Test Driver A" ? d with { CarNumber = "99" } : d).ToList();
        var ev2 = env.Services.Seasons.GetSchedule(s.Id)[1];
        var preview = env.Services.Imports.Preview(s.Id, ev2.Id, Html(2, field2), "r2.html");
        Assert.Contains(preview.Warnings, w => w.Contains("#99"));
        env.Services.Imports.Commit(preview);
        var a = env.Services.Seasons.GetParticipants(s.Id).Single(p => p.DisplayName == "Test Driver A");
        var nums = env.Services.Seasons.GetEntryNumbers(s.Id);
        var sched = env.Services.Seasons.GetSchedule(s.Id);
        Assert.Equal("00", nums[(sched[0].Id, a.DriverId)]);
        Assert.Equal("99", nums[(sched[1].Id, a.DriverId)]);
        Assert.Equal(12, env.Services.Seasons.GetParticipants(s.Id).Count); // not duplicated
    }

    [Fact]
    public void Unknown_driver_is_added_as_new_with_needs_review_and_never_merged()
    {
        using var env = new TestEnv();
        var s = NewSeason(env, RulesPresets.Truck2012FullSeason, SeriesId.Truck, 2012);
        var field = Field();
        field[3] = field[3] with { Name = "Completely Different Person" };
        var ev = env.Services.Seasons.GetSchedule(s.Id)[0];
        var preview = env.Services.Imports.Preview(s.Id, ev.Id, Html(3, field), "r.html");
        var row = preview.Rows.Single(r => r.Row.DriverName == "Completely Different Person");
        Assert.Equal(MatchKind.New, row.Match.Best.Kind);
        env.Services.Imports.Commit(preview);
        var p = env.Services.Seasons.GetParticipants(s.Id).Single(x => x.DisplayName == "Completely Different Person");
        Assert.Equal(EligibilityStatus.NeedsReview, p.Eligibility);
        Assert.Equal(13, env.Services.Seasons.GetParticipants(s.Id).Count);
    }

    [Fact]
    public void Fuzzy_name_is_suggested_but_not_auto_merged()
    {
        using var env = new TestEnv();
        var s = NewSeason(env, RulesPresets.Truck2012FullSeason, SeriesId.Truck, 2012);
        var field = Field();
        field[0] = field[0] with { Name = "Test Drivr A" };
        var ev = env.Services.Seasons.GetSchedule(s.Id)[0];
        var preview = env.Services.Imports.Preview(s.Id, ev.Id, Html(3, field), "r.html");
        var row = preview.Rows.Single(r => r.Row.DriverName == "Test Drivr A");
        Assert.Equal(MatchKind.New, row.Match.Best.Kind);
        Assert.True(row.Match.NeedsReview);
        Assert.Contains(row.Match.Candidates, c => c.Kind == MatchKind.Fuzzy && c.DisplayName == "Test Driver A");
        // user accepts the suggestion → alias stored → next import matches automatically
        env.Services.Imports.Commit(preview, new ImportDecisions { Rows = new Dictionary<int, RowDecision> { [row.Row.RowNumber] = new() { AcceptSuggestion = true } } });
        Assert.Equal(12, env.Services.Seasons.GetParticipants(s.Id).Count);
        var ev2 = env.Services.Seasons.GetSchedule(s.Id)[1];
        var p2 = env.Services.Imports.Preview(s.Id, ev2.Id, Html(4, field), "r2.html");
        Assert.Equal(MatchKind.RosterAlias, p2.Rows.Single(r => r.Row.DriverName == "Test Drivr A").Match.Best.Kind);
    }

    [Fact]
    public void Same_number_different_drivers_across_years_in_catalog()
    {
        var entries = new List<CatalogEntry>
        {
            new(SeriesId.Cup, 2016, 1, "88", "Dale Earnhardt Jr.", "dale earnhardt jr", "Hendrick", "test"),
            new(SeriesId.Cup, 2018, 1, "88", "Alex Bowman", "alex bowman", "Hendrick", "test"),
            new(SeriesId.Cup, 2016, 2, "88", "Alex Bowman", "alex bowman", "Hendrick", "test"),
        };
        var cat = new DriverCatalog(entries, []);
        Assert.Equal(["Alex Bowman", "Dale Earnhardt Jr."], cat.ByNumber(SeriesId.Cup, 2016, "88").Select(a => a.DriverName).Order().ToArray());
        Assert.Equal(["Alex Bowman"], cat.ByNumber(SeriesId.Cup, 2018, "88").Select(a => a.DriverName).ToArray());
        Assert.Equal(2, cat.ResolveNumber(SeriesId.Cup, 2016, "alex bowman", 2)!.RaceIndexes.Single());
    }

    private static NumberDatabase TinyNumberDb()
    {
        DriverSeasonNumber Row(string name, string number, string team, string font) => new()
        {
            Series = SeriesId.Cup, Year = 2016, CarNumber = number, DriverName = name, DriverKey = DriverNames.Slug(name),
            IsMain = true, Team = team, TeamGroup = team, FontId = font, Manufacturer = "Chevrolet",
        };
        NumberFont Font(string id, string number, string team) => new()
        {
            Series = SeriesId.Cup, CarNumber = number, FontId = id, Label = $"#{number} {team}", TeamGroup = team, TeamNames = [team], FirstYear = 2016, LastYear = 2016,
        };
        return new NumberDatabase(
            [Row("Test Driver A", "00", "Alpha Racing", "F00"), Row("Test Driver B", "10", "Beta Racing", "F10"), Row("Real Driver X", "48", "Hendrick Motorsports", "F48")],
            [Font("F00", "00", "Alpha Racing"), Font("F10", "10", "Beta Racing"), Font("F48", "48", "Hendrick Motorsports")]);
    }

    [Fact]
    public void Quick_assign_pairs_rows_with_the_number_database()
    {
        using var env = new TestEnv(new DriverCatalog([], [], null, TinyNumberDb()));
        var s = NewSeason(env, RulesPresets.Cup2016Elimination, SeriesId.Cup, 2016);
        var ev = env.Services.Seasons.GetSchedule(s.Id)[0];
        var preview = env.Services.Imports.Preview(s.Id, ev.Id, Html(3), "race1.html");
        ImportRowPreview RowOf(string name) => preview.Rows.Single(r => r.Row.DriverName == name);

        Assert.Equal(PairingStatus.Match, RowOf("Test Driver A").Pairing!.Status);
        var b = RowOf("Test Driver B").Pairing!;   // exported in #01, the database has B in #10
        Assert.Equal(PairingStatus.Mismatch, b.Status);
        Assert.Equal((PairingKind.DriversNumber, "10"), (b.Best!.Kind, b.Best.CarNumber));
        var e = RowOf("Test Driver E").Pairing!;   // exported in #48, which is Real Driver X's car
        Assert.Equal(PairingStatus.DriverNotListed, e.Status);
        Assert.Equal((PairingKind.NumbersDriver, "Real Driver X"), (e.Best!.Kind, e.Best.DriverName));
        Assert.Equal(PairingStatus.NotInDatabase, RowOf("Test Driver C").Pairing!.Status);

        var decisions = new ImportDecisions
        {
            Rows = new Dictionary<int, RowDecision>
            {
                [RowOf("Test Driver B").Row.RowNumber] = new() { PairCarNumber = b.Best.CarNumber, PairTeam = b.Best.Team },
                [RowOf("Test Driver E").Row.RowNumber] = new() { PairDriverName = e.Best.DriverName, PairCarNumber = e.Best.CarNumber, PairTeam = e.Best.Team },
            },
        };
        var commit = env.Services.Imports.Commit(preview, decisions);

        var roster = env.Services.Seasons.GetParticipants(s.Id);
        var pb = roster.Single(p => p.DisplayName == "Test Driver B");
        Assert.Equal(("10", "Beta Racing"), (pb.DefaultCarNumber, pb.Team));
        var px = roster.Single(p => p.DisplayName == "Real Driver X");
        Assert.Equal(("48", "Hendrick Motorsports"), (px.DefaultCarNumber, px.Team));
        var results = env.Services.Seasons.GetRevisionResults(commit.RevisionId);
        Assert.Equal("10", results.Single(r => r.DriverId == pb.DriverId).CarNumber);
        var xr = results.Single(r => r.DriverId == px.DriverId);
        Assert.Equal(("48", "Test Driver E", "imported+user"), (xr.CarNumber, xr.RawDriverName, xr.DataOrigin));
        var pe = roster.Single(p => p.DisplayName == "Test Driver E");
        Assert.DoesNotContain(results, r => r.DriverId == pe.DriverId);
        // the export's spelling becomes an alias, so the next import matches Real Driver X directly
        Assert.Contains(env.Services.Seasons.GetAliases([px.DriverId]), a => a.Alias == "Test Driver E");
    }

    [Fact]
    public void Correction_creates_user_revision_and_recalculates()
    {
        using var env = new TestEnv();
        var s = NewSeason(env, RulesPresets.Truck2012FullSeason, SeriesId.Truck, 2012);
        Import(env, s.Id, 1, Html(8));
        var ev = env.Services.Seasons.GetSchedule(s.Id)[0];
        var res = env.Services.Seasons.GetResult(s.Id);
        var winner = res.Races[0].Scores.Single(x => x.FinishPosition == 1);
        env.Services.Imports.ApplyCorrection(s.Id, ev.Id, [new ResultCorrection { DriverId = winner.DriverId, Disqualified = true }], "Post-race DQ");
        var after = env.Services.Seasons.GetResult(s.Id);
        var dq = after.Races[0].Scores.Single(x => x.DriverId == winner.DriverId);
        Assert.True(dq.Disqualified);
        Assert.Equal(12, dq.OfficialPosition);
        Assert.Equal(0, dq.Total);
        Assert.True(after.Races[0].Scores.Single(x => x.FinishPosition == 2).IsRaceWinner);
        Assert.Equal(2, env.Services.Seasons.GetRevisions(s.Id, ev.Id).Count);
        Assert.Contains(env.Services.Seasons.GetAudit(s.Id), a => a.Explanation.Contains("Post-race DQ"));
    }

    [Fact]
    public void Locked_preset_snapshot_cannot_be_tampered()
    {
        using var env = new TestEnv();
        var rules = RulesPresets.Get(RulesPresets.Cup2016Elimination) with { FinishPoints = RulesPresets.Get(RulesPresets.Cup2016Elimination).FinishPoints with { WinnerPoints = 99 } };
        Assert.Throws<SeasonValidationException>(() => env.Services.Seasons.CreateSeason(new NewSeasonRequest
        {
            Name = "Tampered", Year = 2016, Series = SeriesId.Cup, Rules = rules,
            Events = Enumerable.Range(1, 36).Select(i => new NewScheduleEvent($"T{i}", $"R{i}")).ToList(),
        }));
    }

    [Fact]
    public void Demo_seeder_runs_through_the_real_pipeline()
    {
        using var env = new TestEnv();
        var spec = new NR2003.SeasonManager.Infrastructure.Services.DemoSeasonSpec("DEMO test", SeriesId.Nxs, 2026, RulesPresets.Nxs2026Chase, 20, 4, 7, SyntheticLayout.Compact);
        var id = env.Services.Demo.Seed(spec);
        var r = env.Services.Seasons.GetResult(id);
        Assert.Equal(4, r.Races.Count(x => x.Scores.Count > 0));
        Assert.All(r.Races.Where(x => x.Scores.Count > 0), x => Assert.False(x.Provisional, string.Join(";", x.ProvisionalReasons)));
        Assert.True(env.Services.Seasons.GetSeason(id).IsDemo);
        Assert.Equal(20, env.Services.Seasons.GetParticipants(id).Count);
    }
}
