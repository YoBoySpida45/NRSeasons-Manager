using NR2003.SeasonManager.Core.Calculation;
using NR2003.SeasonManager.Core.Rules;

namespace NR2003.SeasonManager.Tests.Support;

/// <summary>Builds synthetic seasons for rules tests. Drivers are referred to by 1-based number.</summary>
public sealed class SeasonSim
{
    public RulesetDefinition Rules { get; set; }
    public List<ParticipantInput> Drivers { get; } = [];
    public List<ScheduledRaceInput> Schedule { get; } = [];
    public List<RaceResultInput> Results { get; } = [];
    public List<PenaltyInput> Penalties { get; } = [];
    public List<ManualBonusInput> Bonuses { get; } = [];

    public SeasonSim(string presetId, int drivers = 20, int? races = null) : this(RulesPresets.Get(presetId), drivers, races) { }

    public SeasonSim(RulesetDefinition rules, int drivers = 20, int? races = null)
    {
        Rules = rules;
        for (var i = 1; i <= drivers; i++)
            Drivers.Add(new ParticipantInput { DriverId = DeterministicGuid(i), DisplayName = $"Driver {i}", Eligibility = EligibilityStatus.Eligible, RegistrationOrder = i });
        var n = races ?? rules.StandardRaceCount;
        for (var r = 1; r <= n; r++) Schedule.Add(new ScheduledRaceInput(DeterministicGuid(1000 + r), r, $"Race {r}", $"Track {r}"));
    }

    public static Guid DeterministicGuid(int i) => new($"00000000-0000-0000-0000-{i:D12}");

    public Guid D(int number) => Drivers[number - 1].DriverId;
    public int N(Guid id) => Drivers.FindIndex(d => d.DriverId == id) + 1;

    public void Update(int number, Func<ParticipantInput, ParticipantInput> change) => Drivers[number - 1] = change(Drivers[number - 1]);

    /// <summary>Default order: driver 1 wins, driver 2 second, … for all drivers.</summary>
    public IReadOnlyList<int> DefaultOrder() => Enumerable.Range(1, Drivers.Count).ToList();

    /// <summary>Moves the given drivers to the front (in order) and keeps everyone else in default order.</summary>
    public IReadOnlyList<int> Front(params int[] first) => first.Concat(DefaultOrder().Except(first)).ToList();
    /// <summary>Moves the given drivers to the back.</summary>
    public IReadOnlyList<int> Back(IReadOnlyList<int> order, params int[] last) => order.Except(last).Concat(last).ToList();

    public void Race(int raceIndex, IReadOnlyList<int>? order = null, bool lapsLedKnown = true, bool stagesKnown = true, bool fastestKnown = true,
        Func<int, RaceEntryInput, RaceEntryInput>? tweak = null, IEnumerable<int>? absent = null)
    {
        order ??= DefaultOrder();
        var skip = absent?.ToHashSet() ?? [];
        var entries = new List<RaceEntryInput>();
        var pos = 0;
        foreach (var d in order)
        {
            if (skip.Contains(d)) continue;
            pos++;
            var e = new RaceEntryInput
            {
                DriverId = D(d),
                CarNumber = d.ToString(),
                FinishPosition = pos,
                LapsCompleted = 200,
                LapsLed = lapsLedKnown ? (pos == 1 ? 150 : pos == 2 ? 50 : 0) : null,
                Status = "Running",
            };
            if (tweak is not null) e = tweak(d, e);
            entries.Add(e);
        }
        Results.RemoveAll(r => r.RaceIndex == raceIndex);
        Results.Add(new RaceResultInput
        {
            EventId = Schedule[raceIndex - 1].EventId,
            RaceIndex = raceIndex,
            TotalLaps = 200,
            LapsLedKnown = lapsLedKnown,
            StagesKnown = stagesKnown,
            FastestLapKnown = fastestKnown,
            Entries = entries,
        });
    }

    public void Races(int from, int to, IReadOnlyList<int>? order = null)
    {
        for (var r = from; r <= to; r++) Race(r, order);
    }

    public SeasonCalcInput Input() => new()
    {
        Rules = Rules,
        Schedule = Schedule.ToList(),
        Results = Results.ToList(),
        Participants = Drivers.ToList(),
        Penalties = Penalties.ToList(),
        ManualBonuses = Bonuses.ToList(),
    };

    public ChampionshipResult Calc() => RulesEngineFactory.Calculate(Input());
}

public static class ResultExtensions
{
    public static StandingRow Row(this ChampionshipResult r, Guid id) => r.Current.Rows.Single(x => x.DriverId == id);
    public static DriverRaceScore Score(this ChampionshipResult r, int race, Guid id) => r.Races.Single(x => x.RaceIndex == race).Scores.Single(s => s.DriverId == id);
    public static ChaseSeedResult? Seed(this ChampionshipResult r, Guid id) => r.Chase?.Seeds.SingleOrDefault(s => s.DriverId == id);
}
