using NR2003.SeasonManager.Core.Calculation;
using NR2003.SeasonManager.Core.Domain;
using NR2003.SeasonManager.Core.Rules;

namespace NR2003.SeasonManager.Infrastructure.Seasons;

public sealed record Season
{
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public int Year { get; init; }
    public SeriesId Series { get; init; }
    public string? DisplaySeriesName { get; init; }
    public string? ResultsFolder { get; init; }
    public bool IsDemo { get; init; }
    public string? Notes { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime UpdatedUtc { get; init; }

    public string SeriesName => string.IsNullOrWhiteSpace(DisplaySeriesName) ? SeriesInfo.OfficialName(Series, Year) : DisplaySeriesName!;
    public string Badge => SeriesInfo.Badge(Series, Year);
}

public sealed record SeasonRulesSnapshot(Guid Id, Guid SeasonId, string RulesetId, int Version, string Hash, bool IsLocked, RulesetDefinition Rules, DateTime CreatedUtc);

public sealed record ScheduleEvent
{
    public Guid Id { get; init; }
    public Guid SeasonId { get; init; }
    public int RaceIndex { get; init; }
    public string Track { get; init; } = "";
    public string EventName { get; init; } = "";
    public DateOnly? Date { get; init; }
    public int? Laps { get; init; }
}

public sealed record Participant
{
    public Guid Id { get; init; }
    public Guid SeasonId { get; init; }
    /// <summary>Reference identity id (driver_identity); used as the driver id in calculations.</summary>
    public Guid DriverId { get; init; }
    public string DisplayName { get; init; } = "";
    public string? Team { get; init; }
    public string? DefaultCarNumber { get; init; }
    public EligibilityStatus Eligibility { get; init; }
    public int RegistrationOrder { get; init; }
    public bool AttemptWaiver { get; init; }
    public int DashForCashWins { get; init; }
    public bool ChaseIneligible { get; init; }
    public string? NumberLogoPath { get; init; }
    public string DriverKey { get; init; } = "";
}

public sealed record ScoringRevision
{
    public Guid Id { get; init; }
    public Guid SeasonId { get; init; }
    public Guid EventId { get; init; }
    public int RevisionNumber { get; init; }
    public Guid? ImportedFileId { get; init; }
    public bool IsActive { get; init; }
    public int? TotalLaps { get; init; }
    public bool LapsLedKnown { get; init; }
    public bool StagesKnown { get; init; }
    public bool FastestLapKnown { get; init; }
    public string Reason { get; init; } = "";
    public DateTime CreatedUtc { get; init; }
}

public sealed record StoredRaceResult
{
    public Guid Id { get; init; }
    public Guid RevisionId { get; init; }
    public Guid DriverId { get; init; }
    public string CarNumber { get; init; } = "";
    public string RawDriverName { get; init; } = "";
    public int FinishPosition { get; init; }
    public int? StartPosition { get; init; }
    public int? LapsCompleted { get; init; }
    public int? LapsLed { get; init; }
    public string Status { get; init; } = "";
    public int? Stage1Position { get; init; }
    public int? Stage2Position { get; init; }
    public bool FastestLap { get; init; }
    public bool Disqualified { get; init; }
    public bool? LedLapOverride { get; init; }
    public bool? MostLapsLedOverride { get; init; }
    public bool? EligibleOverride { get; init; }
    public string? EligibilityReason { get; init; }
    /// <summary>"imported" for genuine export values, "user" for values entered or corrected by the user.</summary>
    public string DataOrigin { get; init; } = "imported";
    public string? RawCellsJson { get; init; }
}

public sealed record ImportedFileRecord(Guid Id, Guid SeasonId, Guid EventId, string Sha256, string OriginalPath, string StoredPath, long SizeBytes, string ParserFormat, double Confidence, DateTime ImportedUtc);

public sealed record PenaltyRecord(Guid Id, Guid SeasonId, Guid DriverId, int RaceIndex, int PointsDeducted, bool RemoveWinEligibility, bool ChaseIneligible, string Reason, DateTime CreatedUtc);

public sealed record BonusRecord(Guid Id, Guid SeasonId, Guid DriverId, int RaceIndex, int Points, string Reason, DateTime CreatedUtc);

public sealed record EligibilityOverrideRecord(Guid Id, Guid SeasonId, Guid DriverId, Guid? EventId, bool Eligible, string Reason, DateTime CreatedUtc);

public sealed record AuditEventRecord(Guid Id, Guid? SeasonId, DateTime Utc, string Category, string Entity, string? EntityId, string? OldValue, string? NewValue, string Explanation);

public sealed record NewScheduleEvent(string Track, string EventName, DateOnly? Date = null, int? Laps = null);

public sealed record NewRosterEntry(string DisplayName, string? CarNumber = null, string? Team = null, EligibilityStatus Eligibility = EligibilityStatus.Eligible);

public sealed record NewSeasonRequest
{
    public required string Name { get; init; }
    public required int Year { get; init; }
    public required SeriesId Series { get; init; }
    public required RulesetDefinition Rules { get; init; }
    public IReadOnlyList<NewScheduleEvent> Events { get; init; } = [];
    public IReadOnlyList<NewRosterEntry> Roster { get; init; } = [];
    public string? DisplaySeriesName { get; init; }
    public string? ResultsFolder { get; init; }
    public bool IsDemo { get; init; }
    public string? Notes { get; init; }
}

public sealed record SeasonSummary(Season Season, string RulesId, string RulesName, bool RulesLocked, int CompletedRaces, int TotalRaces, string? LeaderName, string? ChampionName, string Phase);

public sealed class SeasonValidationException(IReadOnlyList<string> errors) : Exception(string.Join(Environment.NewLine, errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}
