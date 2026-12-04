using NR2003.SeasonManager.Core.Domain;

namespace NR2003.SeasonManager.Core.Rules;

/// <summary>
/// The nine locked historical presets. Every call builds fresh instances, so no caller can mutate a
/// shared preset. Each preset is its own rule definition: postseason logic is never borrowed from
/// another series.
/// </summary>
public static class RulesPresets
{
    public const string Cup2026Chase = "cup_2026_chase";
    public const string Nxs2026Chase = "nxs_2026_chase";
    public const string Truck2026Chase = "truck_2026_chase";
    public const string Cup2016Elimination = "cup_2016_elimination";
    public const string Nxs2016Elimination = "nxs_2016_elimination";
    public const string Truck2016Elimination = "truck_2016_elimination";
    public const string Cup2012Chase = "cup_2012_chase";
    public const string Nxs2012FullSeason = "nxs_2012_fullseason";
    public const string Truck2012FullSeason = "truck_2012_fullseason";

    public static IReadOnlyList<string> AllIds { get; } =
    [
        Cup2026Chase, Nxs2026Chase, Truck2026Chase,
        Cup2016Elimination, Nxs2016Elimination, Truck2016Elimination,
        Cup2012Chase, Nxs2012FullSeason, Truck2012FullSeason,
    ];

    public static IReadOnlyList<RulesetDefinition> All() => AllIds.Select(Get).ToList();

    public static bool IsPresetId(string id) => AllIds.Contains(id);

    public static RulesetDefinition Get(string id) => id switch
    {
        Cup2026Chase => Chase2026(SeriesId.Cup, id, races: 36, chaseRaces: 10, field: 16),
        Nxs2026Chase => Chase2026(SeriesId.Nxs, id, races: 33, chaseRaces: 9, field: 12),
        Truck2026Chase => Chase2026(SeriesId.Truck, id, races: 25, chaseRaces: 7, field: 10),
        Cup2016Elimination => Elimination2016(SeriesId.Cup, id, races: 36, fieldCap: 40,
            [Round("Round of 16", 3, 16, 2000), Round("Round of 12", 3, 12, 3000), Round("Round of 8", 3, 8, 4000), Round("Championship 4", 1, 4, 5000)]),
        Nxs2016Elimination => Elimination2016(SeriesId.Nxs, id, races: 33, fieldCap: 40,
            [Round("Round of 12", 3, 12, 2000), Round("Round of 8", 3, 8, 3000), Round("Championship 4", 1, 4, 4000)]),
        Truck2016Elimination => Elimination2016(SeriesId.Truck, id, races: 23, fieldCap: 32,
            [Round("Round of 8", 3, 8, 2000), Round("Round of 6", 3, 6, 3000), Round("Championship 4", 1, 4, 4000)]),
        Cup2012Chase => ClassicChase2012Cup(id),
        Nxs2012FullSeason => FullSeason2012(SeriesId.Nxs, id, races: 33, fieldCap: 43, winnerPoints: 43),
        Truck2012FullSeason => FullSeason2012(SeriesId.Truck, id, races: 22, fieldCap: 36, winnerPoints: 36),
        _ => throw new KeyNotFoundException($"No historical preset '{id}'."),
    };

    private static PlayoffRoundDefinition Round(string name, int races, int drivers, int reset) =>
        new() { Name = name, RaceCount = races, Drivers = drivers, ResetPoints = reset };

    private static readonly IReadOnlyList<TieBreakMethod> SeasonTieBreaks =
        [TieBreakMethod.MostWins, TieBreakMethod.FinishCountback, TieBreakMethod.BestFinishInMostRecentRace, TieBreakMethod.RegistrationOrder];

    private static readonly IReadOnlyList<TieBreakMethod> EliminationRoundTieBreaks =
        [TieBreakMethod.BestFinishInRound, TieBreakMethod.EarliestBestFinishInRound, TieBreakMethod.HigherChaseSeed, TieBreakMethod.RegistrationOrder];

    /// <summary>2026 Chase starting points: #1 2100, #2 2075, #3 2065, then 2060 decreasing by 5.</summary>
    public static IReadOnlyList<int> SeedTable2026(int field)
    {
        var table = new List<int>(field);
        for (var seed = 1; seed <= field; seed++)
        {
            table.Add(seed switch
            {
                1 => 2100,
                2 => 2075,
                3 => 2065,
                _ => 2060 - 5 * (seed - 4),
            });
        }
        return table;
    }

    private static RulesetDefinition Chase2026(SeriesId series, string id, int races, int chaseRaces, int field)
    {
        var name = $"2026 {SeriesInfo.OfficialName(series, 2026)} — Chase";
        return new RulesetDefinition
        {
            Id = id,
            Name = name,
            Version = 1,
            IsLocked = true,
            Series = series,
            Year = 2026,
            Mechanism = MechanismFamily.NonEliminationChase2026,
            StandardRaceCount = races,
            FieldCap = series == SeriesId.Truck ? 36 : 40,
            Explanation =
                $"{races} races: {races - chaseRaces} regular-season races, then a {chaseRaces}-race Chase for the top {field} " +
                "in regular-season driver points. No win-and-in, no eliminations, no Championship 4. " +
                $"Qualifiers reset by seed (#1 2100, #2 2075, #3 2065, #4 2060, then −5 per seed to #{field} {SeedTable2026(field)[^1]}) " +
                "and accumulate points through the final race. Highest points at season end is champion.\n" +
                "Race points: 1st 55, 2nd 35, 3rd 34 … 35th 2, 36th+ 1; stage 1 and stage 2 top-10 earn 10…1; fastest lap earns 1. " +
                "Maximum 76 per race. Stage and fastest-lap results are never invented: they must be entered or parsed.",
            FinishPoints = new FinishPointsRule { WinnerPoints = 55, SecondPlacePoints = 35, Decrement = 1, MinimumPoints = 1 },
            Bonuses = new BonusRule
            {
                WinBonus = 0,
                LedLapBonus = 0,
                MostLapsLedBonus = 0,
                StageCount = 2,
                StagePoints = [10, 9, 8, 7, 6, 5, 4, 3, 2, 1],
                FastestLapPoints = 1,
            },
            Postseason = new PostseasonRule
            {
                DisplayName = "Chase",
                Qualification = QualificationMode.PointsOnly,
                FieldSize = field,
                RaceCount = chaseRaces,
                Reset = new ResetRule { Kind = ResetKind.SeedTable, SeedTable = SeedTable2026(field) },
                ChampionMode = ChampionMode.HighestPoints,
            },
            StandingsTieBreaks = SeasonTieBreaks,
            RoundTieBreaks = SeasonTieBreaks,
            Sources =
            [
                "https://www.nascar.com/news-media/2026/01/12/nascar-returns-to-chase-championship-format-for-2026/",
                "https://www.nascar.com/news-media/2026/08/31/the-chase-101-how-nascars-new-championship-format-works/",
                "https://www.nascar.com/news-media/2025/02/04/nascar-unveils-xfinity-fastest-lap-for-2025-national-series-campaigns/amp/",
            ],
            Assumptions =
            [
                "Fastest-lap point is awarded only to a driver-points-eligible driver the user designates; it is never inferred from an NR2003 export.",
                "Tied most-laps-led is not used in 2026 scoring.",
                "Ties in the Chase standings use season wins, then finish count-back, then best finish in the most recent race.",
            ],
        };
    }

    private static RulesetDefinition Elimination2016(SeriesId series, string id, int races, int fieldCap, IReadOnlyList<PlayoffRoundDefinition> rounds)
    {
        var postRaces = rounds.Sum(r => r.RaceCount);
        var field = rounds[0].Drivers;
        var winner = series == SeriesId.Truck ? 32 : 40;
        var layout = string.Join(" / ", rounds.Select(r => r.RaceCount));
        var progression = string.Join(" → ", rounds.Select(r => r.Drivers));
        var resets = string.Join(" → ", rounds.Select(r => r.ResetPoints));
        var isNxs = series == SeriesId.Nxs;
        return new RulesetDefinition
        {
            Id = id,
            Name = $"2016 {SeriesInfo.OfficialName(series, 2016)} — Elimination Chase",
            Version = 1,
            IsLocked = true,
            Series = series,
            Year = 2016,
            Mechanism = MechanismFamily.EliminationPlayoffs2016,
            StandardRaceCount = races,
            FieldCap = fieldCap,
            Explanation =
                $"{races} races: {races - postRaces} regular season, then a {postRaces}-race elimination Chase ({progression}, rounds {layout}). " +
                "A regular-season win puts an otherwise eligible driver in the Chase if they are in the top 30 in driver points and attempted every race (or hold a waiver). " +
                (isNxs ? "Two Dash 4 Cash wins count as one win for Chase entry only (never as a race win or for seeding). " : "") +
                $"Chase drivers reset to 2,000 + 3 per regular-season win. Round resets: {resets}. " +
                "Winning a race in a round locks a still-active driver into the next round only; other spots go on round points. " +
                "The best finisher among the Championship 4 in the finale is champion.\n" +
                $"Race points: 1st {winner}, then −1 per position to 1; +3 win, +1 led a lap, +1 most laps led. No stage points.",
            FinishPoints = new FinishPointsRule { WinnerPoints = winner, SecondPlacePoints = winner - 1, Decrement = 1, MinimumPoints = 1 },
            Bonuses = new BonusRule { WinBonus = 3, LedLapBonus = 1, MostLapsLedBonus = 1 },
            Postseason = new PostseasonRule
            {
                DisplayName = series == SeriesId.Cup ? "Chase for the Sprint Cup" : "Chase",
                Qualification = QualificationMode.WinAndIn,
                FieldSize = field,
                RaceCount = postRaces,
                WinAndInMaxPointsRank = 30,
                RequireAllRacesAttempted = true,
                DashForCashCountsTowardEntry = isNxs,
                DashForCashWinsPerWinEquivalent = 2,
                Reset = new ResetRule { Kind = ResetKind.BasePlusWins, BasePoints = rounds[0].ResetPoints, PointsPerRegularSeasonWin = 3 },
                Rounds = rounds,
                ChampionMode = ChampionMode.BestFinishAmongFinalists,
            },
            StandingsTieBreaks = SeasonTieBreaks,
            RoundTieBreaks = EliminationRoundTieBreaks,
            Sources = series switch
            {
                SeriesId.Cup =>
                [
                    "https://www.nascar.com/news-media/2014/01/30/nascar-announces-chase-for-the-sprint-cup-format-change/",
                    "https://www.nascar.com/news-media/2016/02/11/nascar-announces-2016-competition-changes/amp/",
                ],
                _ =>
                [
                    "https://www.nascar.com/news-media/2016/01/19/chase-format-extended-to-xfinity-camping-world-truck-series/",
                    "https://www.nascar.com/news-media/2016/01/19/nascar-announces-innovations-for-xfinity-camping-world-truck-series/amp/",
                    "https://www.nascar.com/news-media/2016/01/19/xfinity-series-title-format-dash-4-cash-get-revamped/",
                    "https://www.nascar.com/news-media/2016/02/11/nascar-announces-2016-competition-changes/amp/",
                ],
            },
            Assumptions =
            [
                "Original 2016 top-30 points gate is used; the later top-20 rule is intentionally not applied.",
                "If more eligible winners than Chase spots: rank by win count, then regular-season points, then standings tie-breaks.",
                "Round ties: best finish in the round, then the earlier race in which it was achieved, then higher Chase seed.",
                "Tied most-laps-led: every tied driver receives the bonus.",
                "A race winner necessarily led the final lap and receives the led-a-lap bonus even if lap-leader data is missing.",
                "Eliminated drivers keep accumulating points without further resets and are ranked below all surviving contenders.",
                "2016 final-event participation restrictions for certain 2015 Cup Chase drivers are modelled as entry-specific overrides, never inferred from names.",
            ],
        };
    }

    private static RulesetDefinition ClassicChase2012Cup(string id) => new()
    {
        Id = id,
        Name = "2012 NASCAR Sprint Cup Series — Chase (Wild Card)",
        Version = 1,
        IsLocked = true,
        Series = SeriesId.Cup,
        Year = 2012,
        Mechanism = MechanismFamily.ClassicChase2012,
        StandardRaceCount = 36,
        FieldCap = 43,
        Explanation =
            "36 races: 26 regular season, then a continuous 10-race Chase for 12 drivers. The top 10 in points qualify automatically; " +
            "two wild cards go to drivers ranked 11th–20th with the most regular-season wins (points break ties; if too few winners, by points). " +
            "Drivers below 20th cannot take a wild card. All 12 reset to 2,000; only the top-10 automatic qualifiers add 3 per regular-season win. " +
            "No eliminations; most points after race 36 is champion.\n" +
            "Race points: 1st 43, 2nd 42 … 43rd 1; +3 win, +1 led a lap, +1 most laps led. No stages, no fastest lap.",
        FinishPoints = new FinishPointsRule { WinnerPoints = 43, SecondPlacePoints = 42, Decrement = 1, MinimumPoints = 1 },
        Bonuses = new BonusRule { WinBonus = 3, LedLapBonus = 1, MostLapsLedBonus = 1 },
        Postseason = new PostseasonRule
        {
            DisplayName = "Chase for the Sprint Cup",
            Qualification = QualificationMode.TopPlusWildcards,
            FieldSize = 12,
            RaceCount = 10,
            AutomaticQualifiers = 10,
            WildcardMinRank = 11,
            WildcardMaxRank = 20,
            WildcardCount = 2,
            Reset = new ResetRule { Kind = ResetKind.BasePlusWins, BasePoints = 2000, PointsPerRegularSeasonWin = 3, WinBonusOnlyForAutomaticQualifiers = true },
            ChampionMode = ChampionMode.HighestPoints,
        },
        StandingsTieBreaks = SeasonTieBreaks,
        RoundTieBreaks = SeasonTieBreaks,
        Sources =
        [
            "https://en.wikipedia.org/wiki/2012_NASCAR_Sprint_Cup_Series",
            "https://en.wikipedia.org/wiki/Chase_for_the_Sprint_Cup",
        ],
        Assumptions =
        [
            "Wild-card rank is the regular-season points rank among driver-points-eligible drivers.",
            "Tied most-laps-led: every tied driver receives the bonus.",
            "A race winner necessarily led the final lap and receives the led-a-lap bonus even if lap-leader data is missing.",
        ],
    };

    private static RulesetDefinition FullSeason2012(SeriesId series, string id, int races, int fieldCap, int winnerPoints) => new()
    {
        Id = id,
        Name = $"2012 {SeriesInfo.OfficialName(series, 2012)} — Full-Season Championship",
        Version = 1,
        IsLocked = true,
        Series = series,
        Year = 2012,
        Mechanism = MechanismFamily.FullSeasonClassic2012,
        StandardRaceCount = races,
        FieldCap = fieldCap,
        Explanation =
            $"{races}-race full-season championship. NO Chase in 2012 for this series. Most driver points after the final race is champion. " +
            $"Race points: 1st {winnerPoints}, 2nd {winnerPoints - 1} … to 1; +3 win, +1 led a lap, +1 most laps led. " +
            "First place always earns the fixed historical base, even in a smaller simulated field. Only drivers who declared this series for driver points score.",
        FinishPoints = new FinishPointsRule { WinnerPoints = winnerPoints, SecondPlacePoints = winnerPoints - 1, Decrement = 1, MinimumPoints = 1 },
        Bonuses = new BonusRule { WinBonus = 3, LedLapBonus = 1, MostLapsLedBonus = 1 },
        Postseason = null,
        StandingsTieBreaks = SeasonTieBreaks,
        RoundTieBreaks = SeasonTieBreaks,
        Sources =
        [
            series == SeriesId.Nxs ? "https://en.wikipedia.org/wiki/2012_NASCAR_Nationwide_Series" : "https://en.wikipedia.org/wiki/2012_NASCAR_Camping_World_Truck_Series",
        ],
        Assumptions =
        [
            "Tied most-laps-led: every tied driver receives the bonus.",
            "A race winner necessarily led the final lap and receives the led-a-lap bonus even if lap-leader data is missing.",
        ],
    };
}
