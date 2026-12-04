using System.Text;
using NR2003.SeasonManager.Core.Calculation;
using NR2003.SeasonManager.Core.Domain;
using NR2003.SeasonManager.Core.Rules;
using NR2003.SeasonManager.Infrastructure.Import;
using NR2003.SeasonManager.Infrastructure.Seasons;

namespace NR2003.SeasonManager.Infrastructure.Services;

public sealed record DemoSeasonSpec(string Name, SeriesId Series, int Year, string PresetId, int FieldSize, int RacesToImport, int Seed, SyntheticLayout Layout = SyntheticLayout.Classic);

/// <summary>
/// Creates clearly labelled DEMO seasons by generating SYNTHETIC NR2003-style HTML exports and pushing them
/// through the real import pipeline (parse → match → commit → recalculate). Real driver names/numbers come
/// from the historical catalog; every race result is fictional.
/// </summary>
public sealed class DemoSeeder(SeasonService seasons, ImportService imports)
{
    public static IReadOnlyList<DemoSeasonSpec> StandardDemos { get; } =
    [
        new("DEMO · 2016 Cup elimination (Round of 8)", SeriesId.Cup, 2016, RulesPresets.Cup2016Elimination, 40, 33, 2016),
        new("DEMO · 2026 O'Reilly chase (mid-season)", SeriesId.Nxs, 2026, RulesPresets.Nxs2026Chase, 38, 18, 2026, SyntheticLayout.Compact),
        new("DEMO · 2012 Truck full season (complete)", SeriesId.Truck, 2012, RulesPresets.Truck2012FullSeason, 32, 22, 2012),
    ];

    // Illustrative track pool (demo schedules are not historical calendars).
    private static readonly (string Track, int Laps)[] Tracks =
    [
        ("Daytona", 200), ("Atlanta", 325), ("Las Vegas", 267), ("Phoenix", 312), ("Fontana", 200), ("Martinsville", 500),
        ("Texas", 334), ("Bristol", 500), ("Richmond", 400), ("Talladega", 188), ("Kansas", 267), ("Dover", 400),
        ("Charlotte", 400), ("Pocono", 160), ("Michigan", 200), ("Sonoma", 110), ("Kentucky", 267), ("Loudon", 301),
        ("Indianapolis", 160), ("Watkins Glen", 90), ("Darlington", 367), ("Chicagoland", 267), ("Homestead", 267), ("Rockingham", 393),
    ];

    public IReadOnlyList<Guid> SeedStandardDemos(IProgress<string>? progress = null) =>
        StandardDemos.Select(s => Seed(s, progress)).ToList();

    public Guid Seed(DemoSeasonSpec spec, IProgress<string>? progress = null)
    {
        var rules = RulesPresets.Get(spec.PresetId);
        var rng = new Random(spec.Seed);
        var field = BuildField(spec, rng);
        var events = Enumerable.Range(0, rules.StandardRaceCount).Select(i =>
        {
            var t = Tracks[(i * 7 + spec.Seed) % Tracks.Length];
            var laps = spec.Series switch { SeriesId.Truck => Math.Max(60, t.Laps * 2 / 3), SeriesId.Nxs => Math.Max(70, t.Laps * 4 / 5), _ => t.Laps };
            return new NewScheduleEvent(t.Track, $"Demo Race {i + 1} at {t.Track}", new DateOnly(spec.Year, 2, 14).AddDays(7 * i), laps);
        }).ToList();

        var season = seasons.CreateSeason(new NewSeasonRequest
        {
            Name = spec.Name,
            Year = spec.Year,
            Series = spec.Series,
            Rules = rules,
            Events = events,
            Roster = field.Select(d => new NewRosterEntry(d.Name, d.CarNumber, d.Team)).ToList(),
            IsDemo = true,
            Notes = "DEMO SEASON: every race result here is SYNTHETIC (generated and imported through the normal NR2003 HTML pipeline). Driver names and numbers come from the historical catalog; the outcomes are fictional.",
        });

        var schedule = seasons.GetSchedule(season.Id);
        var dir = Path.Combine(seasons.Paths.SeasonDir(season.Id), "SyntheticExports");
        Directory.CreateDirectory(dir);
        for (var i = 0; i < Math.Min(spec.RacesToImport, schedule.Count); i++)
        {
            var ev = schedule[i];
            var race = SyntheticExportWriter.Simulate(field, ev.EventName, ev.Track, ev.Laps ?? 200, spec.Seed * 1000 + i);
            var html = SyntheticExportWriter.ToHtml(race, spec.Layout);
            var bytes = Encoding.UTF8.GetBytes(html);
            var path = Path.Combine(dir, $"race{ev.RaceIndex:D2}_{DriverNames.Slug(ev.Track)}_SYNTHETIC.html");
            File.WriteAllBytes(path, bytes);
            var preview = imports.Preview(season.Id, ev.Id, bytes, path);
            imports.Commit(preview, Decisions(rules, preview, rng));
            progress?.Report($"{spec.Name}: imported race {ev.RaceIndex}/{schedule.Count}");
        }
        return season.Id;
    }

    private static ImportDecisions Decisions(RulesetDefinition rules, ImportPreview preview, Random rng)
    {
        var rows = new Dictionary<int, RowDecision>();
        if (rules.Bonuses.UsesStages || rules.Bonuses.UsesFastestLap)
        {
            // NR2003 has no stages or fastest-lap flag: the demo supplies SYNTHETIC stage orders and a fastest lap,
            // exactly like a user would enter them in the import wizard.
            var ordered = preview.Rows.OrderBy(r => r.Row.Position ?? 999).ToList();
            List<int> StageOrder() => ordered.Select((r, i) => (r.Row.RowNumber, key: i + rng.NextDouble() * 12)).OrderBy(x => x.key).Select(x => x.RowNumber).ToList();
            var s1 = StageOrder();
            var s2 = StageOrder();
            var fastest = ordered.Take(8).ElementAt(rng.Next(Math.Min(8, ordered.Count))).Row.RowNumber;
            foreach (var r in ordered)
            {
                rows[r.Row.RowNumber] = new RowDecision
                {
                    Stage1Position = rules.Bonuses.UsesStages ? s1.IndexOf(r.Row.RowNumber) + 1 : null,
                    Stage2Position = rules.Bonuses.UsesStages && rules.Bonuses.StageCount >= 2 ? s2.IndexOf(r.Row.RowNumber) + 1 : null,
                    FastestLap = rules.Bonuses.UsesFastestLap && r.Row.RowNumber == fastest,
                };
            }
        }
        return new ImportDecisions
        {
            Rows = rows,
            StagesKnown = rules.Bonuses.UsesStages,
            FastestLapKnown = rules.Bonuses.UsesFastestLap,
            NewDriverEligibility = EligibilityStatus.Eligible,
            Reason = "Demo season: SYNTHETIC result generated by the demo seeder",
        };
    }

    private List<SyntheticDriver> BuildField(DemoSeasonSpec spec, Random rng)
    {
        var field = new List<SyntheticDriver>();
        var usedNumbers = new HashSet<string>();
        var usedNames = new HashSet<string>();
        foreach (var a in seasons.Catalog.TopRoster(spec.Series, spec.Year, spec.FieldSize * 2))
        {
            if (field.Count >= spec.FieldSize) break;
            if (!usedNumbers.Add(a.CarNumber) || !usedNames.Add(a.DriverKey)) continue;
            field.Add(new SyntheticDriver(a.DriverName, a.CarNumber, 0, a.Teams.FirstOrDefault()));
        }
        foreach (var s in seasons.Catalog.Seed.Where(s => s.Series == spec.Series && s.Year == spec.Year))
        {
            if (field.Count >= spec.FieldSize) break;
            if (!usedNames.Add(DriverNames.Normalize(s.DriverName)) || !usedNumbers.Add(s.CarNumber)) continue;
            field.Add(new SyntheticDriver(s.DriverName, s.CarNumber, 0));
        }
        var n = 1;
        while (field.Count < spec.FieldSize)
        {
            string num;
            do num = (n++ % 99 + 1).ToString(System.Globalization.CultureInfo.InvariantCulture); while (!usedNumbers.Add(num));
            field.Add(new SyntheticDriver($"Demo Driver {field.Count + 1}", num, 0, "Demo Racing"));
        }
        // Skill: earlier (more active) drivers are a little stronger; randomised so outcomes vary.
        return field.Select((d, i) => d with { Skill = 60 - i * 1.1 + rng.NextDouble() * 10 }).ToList();
    }
}
