using NR2003.SeasonManager.Core.Rules;

namespace NR2003.SeasonManager.Core.Calculation;

public enum EligibilityStatus
{
    /// <summary>Declared this series for driver championship points.</summary>
    Eligible,
    /// <summary>Not eligible for driver points in this series (e.g. a Cup regular in an NXS race).</summary>
    Ineligible,
    /// <summary>Unknown; scored as eligible but flagged provisional until a user confirms.</summary>
    NeedsReview,
}

public sealed record ParticipantInput
{
    public Guid DriverId { get; init; }
    public string DisplayName { get; init; } = "";
    public EligibilityStatus Eligibility { get; init; } = EligibilityStatus.NeedsReview;
    /// <summary>Order of registration; used only as the final, explicitly labelled non-sporting tie fallback.</summary>
    public int RegistrationOrder { get; init; }
    /// <summary>Approved waiver for missed races (2016 attempt-every-race requirement).</summary>
    public bool AttemptWaiver { get; init; }
    /// <summary>2016 NXS Dash 4 Cash bonus wins (entry qualification only; never a race win).</summary>
    public int DashForCashWins { get; init; }
    /// <summary>Explicitly barred from the postseason (penalty or manual ruling).</summary>
    public bool ChaseIneligible { get; init; }
}

public sealed record ScheduledRaceInput(Guid EventId, int RaceIndex, string Name, string Track);

public sealed record RaceEntryInput
{
    public Guid DriverId { get; init; }
    /// <summary>Car number as text: "00", "01" and "07" are distinct from "0", "1" and "7".</summary>
    public string CarNumber { get; init; } = "";
    public int FinishPosition { get; init; }
    public int? StartPosition { get; init; }
    public int? LapsCompleted { get; init; }
    public int? LapsLed { get; init; }
    public string Status { get; init; } = "Running";
    public int? Stage1Position { get; init; }
    public int? Stage2Position { get; init; }
    public bool FastestLap { get; init; }
    public bool Disqualified { get; init; }
    /// <summary>User-supplied "led at least one lap" when the export lacks lap-leader data.</summary>
    public bool? LedLapOverride { get; init; }
    /// <summary>User-supplied "led the most laps" when the export lacks lap-leader data.</summary>
    public bool? MostLapsLedOverride { get; init; }
    /// <summary>Entry-specific eligibility override (e.g. 2016 finale restriction); null = use participant status.</summary>
    public bool? PointsEligibleOverride { get; init; }
    public string? EligibilityOverrideReason { get; init; }
}

public sealed record RaceResultInput
{
    public Guid EventId { get; init; }
    public int RaceIndex { get; init; }
    public int? TotalLaps { get; init; }
    /// <summary>True when the source provided a laps-led column (or the user completed the data).</summary>
    public bool LapsLedKnown { get; init; }
    public bool StagesKnown { get; init; }
    public bool FastestLapKnown { get; init; }
    public IReadOnlyList<RaceEntryInput> Entries { get; init; } = [];
}

public sealed record PenaltyInput
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid DriverId { get; init; }
    /// <summary>Race at which the penalty takes effect (applied after that race's points).</summary>
    public int RaceIndex { get; init; }
    public int PointsDeducted { get; init; }
    /// <summary>The win at <see cref="RaceIndex"/> no longer counts for postseason eligibility or seeding.</summary>
    public bool RemoveWinEligibility { get; init; }
    public bool ChaseIneligible { get; init; }
    public string Reason { get; init; } = "";
}

public sealed record ManualBonusInput
{
    public Guid DriverId { get; init; }
    public int RaceIndex { get; init; }
    public int Points { get; init; }
    public string Reason { get; init; } = "";
}

public sealed record SeasonCalcInput
{
    public required RulesetDefinition Rules { get; init; }
    public required IReadOnlyList<ScheduledRaceInput> Schedule { get; init; }
    public IReadOnlyList<RaceResultInput> Results { get; init; } = [];
    public IReadOnlyList<ParticipantInput> Participants { get; init; } = [];
    public IReadOnlyList<PenaltyInput> Penalties { get; init; } = [];
    public IReadOnlyList<ManualBonusInput> ManualBonuses { get; init; } = [];
}

// ---------------------------------------------------------------- outputs

public sealed record DriverRaceScore
{
    public Guid DriverId { get; init; }
    public string CarNumber { get; init; } = "";
    public int FinishPosition { get; init; }
    /// <summary>Position after disqualified entries are moved to the rear.</summary>
    public int OfficialPosition { get; init; }
    public bool PointsEligible { get; init; }
    public bool IsRaceWinner { get; init; }
    /// <summary>An eligible, non-encumbered win that counts for postseason entry/seeding/advancement.</summary>
    public bool CountsAsChampionshipWin { get; init; }
    public bool Disqualified { get; init; }
    public int? LapsLed { get; init; }
    public int? LapsCompleted { get; init; }
    public string Status { get; init; } = "";
    public int BasePoints { get; init; }
    public int WinBonus { get; init; }
    public int LedLapBonus { get; init; }
    public int MostLapsLedBonus { get; init; }
    public int Stage1Points { get; init; }
    public int Stage2Points { get; init; }
    public int FastestLapPoints { get; init; }
    public int ManualAdjustment { get; init; }
    public int PenaltyAdjustment { get; init; }
    public bool Provisional { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = [];

    public int StagePoints => Stage1Points + Stage2Points;
    public int Total => BasePoints + WinBonus + LedLapBonus + MostLapsLedBonus + StagePoints + FastestLapPoints + ManualAdjustment + PenaltyAdjustment;
}

public sealed record RaceScoreSheet
{
    public Guid EventId { get; init; }
    public int RaceIndex { get; init; }
    public string Name { get; init; } = "";
    public bool IsPostseason { get; init; }
    public int RoundIndex { get; init; } = -1;
    public Guid? WinnerId { get; init; }
    public bool Provisional { get; init; }
    public IReadOnlyList<string> ProvisionalReasons { get; init; } = [];
    public IReadOnlyList<DriverRaceScore> Scores { get; init; } = [];
}

public enum ChaseStatus
{
    None,
    NotEligible,
    ProjectedIn,
    ProjectedOut,
    Qualified,
    NotQualified,
    Active,
    LockedByWin,
    AdvancingOnPoints,
    OnTheBubble,
    BelowCutline,
    Eliminated,
    Finalist,
    Champion,
}

public sealed record StandingRow
{
    public int Rank { get; init; }
    public Guid DriverId { get; init; }
    public string DriverName { get; init; } = "";
    public int Points { get; init; }
    public int SeasonPoints { get; init; }
    public int GapToLeader { get; init; }
    public int GapToNext { get; init; }
    public int Wins { get; init; }
    public int Top5 { get; init; }
    public int Top10 { get; init; }
    public int Starts { get; init; }
    public int StagePoints { get; init; }
    public int LapsLed { get; init; }
    public int Dnfs { get; init; }
    public double AverageFinish { get; init; }
    public int PointsThisRace { get; init; }
    public int? PreviousRank { get; init; }
    public int RankChange => PreviousRank is int p ? p - Rank : 0;
    public bool PointsEligible { get; init; } = true;
    public bool IsChaseDriver { get; init; }
    public int? ChaseSeed { get; init; }
    public ChaseStatus ChaseStatus { get; init; }
    public string ChaseStatusText { get; init; } = "";
    public string? TieBreakNote { get; init; }
    public bool HasProvisionalPoints { get; init; }
}

public sealed record StandingsSnapshot
{
    public int AfterRaceIndex { get; init; }
    public string Phase { get; init; } = "Regular season";
    public IReadOnlyList<StandingRow> Rows { get; init; } = [];
    /// <summary>Rows at or above this rank are inside the (projected) postseason cut; 0 = no cutline.</summary>
    public int CutlineRank { get; init; }
}

public enum QualificationReason
{
    Points,
    RaceWin,
    DashForCash,
    AutomaticTop,
    Wildcard,
}

public sealed record ChaseSeedResult
{
    public Guid DriverId { get; init; }
    public int Seed { get; init; }
    public int StartingPoints { get; init; }
    public QualificationReason QualifiedBy { get; init; }
    public int RegularSeasonRank { get; init; }
    public int RegularSeasonPoints { get; init; }
    public int RegularSeasonWins { get; init; }
    public string Explanation { get; init; } = "";
}

public enum RoundState
{
    NotStarted,
    InProgress,
    Complete,
}

public sealed record RoundDriverResult
{
    public Guid DriverId { get; init; }
    public int Points { get; init; }
    public int RoundPointsEarned { get; init; }
    public int RoundWins { get; init; }
    public int? BestFinish { get; init; }
    public ChaseStatus Status { get; init; }
    public string Explanation { get; init; } = "";
}

public sealed record RoundResult
{
    public int Index { get; init; }
    public PlayoffRoundDefinition Definition { get; init; } = new();
    public RoundState State { get; init; }
    public int FirstRace { get; init; }
    public int LastRace { get; init; }
    public IReadOnlyList<RoundDriverResult> Drivers { get; init; } = [];
}

public sealed record ChaseSummary
{
    public bool IsProjection { get; init; }
    public IReadOnlyList<ChaseSeedResult> Seeds { get; init; } = [];
    public IReadOnlyList<RoundResult> Rounds { get; init; } = [];
    public IReadOnlyList<string> Notes { get; init; } = [];
}

public sealed record AuditEntry(int? RaceIndex, Guid? DriverId, string Category, string Text);

public sealed record ChampionshipResult
{
    public required RulesetDefinition Rules { get; init; }
    public string RulesHash { get; init; } = "";
    public required SeasonFormat Format { get; init; }
    public int CompletedRaces { get; init; }
    public IReadOnlyList<RaceScoreSheet> Races { get; init; } = [];
    public IReadOnlyList<StandingsSnapshot> Snapshots { get; init; } = [];
    public StandingsSnapshot Current { get; init; } = new();
    public StandingsSnapshot? RegularSeasonFinal { get; init; }
    public ChaseSummary? Chase { get; init; }
    public Guid? ChampionId { get; init; }
    public string ChampionExplanation { get; init; } = "";
    public bool IsSeasonComplete { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public IReadOnlyList<AuditEntry> Audit { get; init; } = [];
}
