using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using NR2003.SeasonManager.Core.Domain;

namespace NR2003.SeasonManager.Core.Rules;

/// <summary>The four championship mechanism families. Presets reference exactly one.</summary>
public enum MechanismFamily
{
    /// <summary>2026: points-only qualification, seeded reset, continuous Chase, no eliminations.</summary>
    NonEliminationChase2026,
    /// <summary>2014–2016: win-and-in qualification, elimination rounds, Championship 4 finale.</summary>
    EliminationPlayoffs2016,
    /// <summary>2011–2013 Cup: top-10 plus two 11th–20th wild cards, continuous 10-race Chase.</summary>
    ClassicChase2012,
    /// <summary>Full-season points championship with no postseason.</summary>
    FullSeasonClassic2012,
}

public enum QualificationMode
{
    None,
    PointsOnly,
    WinAndIn,
    TopPlusWildcards,
}

public enum ResetKind
{
    None,
    SeedTable,
    BasePlusWins,
}

public enum ChampionMode
{
    HighestPoints,
    BestFinishAmongFinalists,
}

/// <summary>Deterministic tie-break steps; each has an on-screen description.</summary>
public enum TieBreakMethod
{
    MostWins,
    FinishCountback,
    BestFinishInMostRecentRace,
    BestFinishInRound,
    EarliestBestFinishInRound,
    HigherChaseSeed,
    RegistrationOrder,
}

public sealed record FinishPointsRule
{
    /// <summary>Points for 1st place (55 in 2026, 40/32 in 2016, 43/36 in 2012).</summary>
    public int WinnerPoints { get; init; }
    /// <summary>Points for 2nd place; each later position earns <see cref="Decrement"/> fewer.</summary>
    public int SecondPlacePoints { get; init; }
    public int Decrement { get; init; } = 1;
    /// <summary>Floor for any classified finisher (1 in every historical preset).</summary>
    public int MinimumPoints { get; init; } = 1;
    /// <summary>Optional explicit table (index 0 = 1st) used by custom rules; overrides the formula.</summary>
    public IReadOnlyList<int>? CustomTable { get; init; }

    public int PointsFor(int finishPosition)
    {
        if (finishPosition < 1) return 0;
        if (CustomTable is { Count: > 0 } table)
            return finishPosition <= table.Count ? table[finishPosition - 1] : MinimumPoints;
        if (finishPosition == 1) return WinnerPoints;
        var pts = SecondPlacePoints - (finishPosition - 2) * Decrement;
        return Math.Max(MinimumPoints, pts);
    }
}

public sealed record BonusRule
{
    public int WinBonus { get; init; }
    public int LedLapBonus { get; init; }
    public int MostLapsLedBonus { get; init; }
    public int StageCount { get; init; }
    /// <summary>Stage points by stage finishing position (index 0 = stage winner).</summary>
    public IReadOnlyList<int> StagePoints { get; init; } = [];
    public int FastestLapPoints { get; init; }

    public int StagePointsFor(int? stagePosition) =>
        stagePosition is int p && p >= 1 && p <= StagePoints.Count ? StagePoints[p - 1] : 0;

    [JsonIgnore] public bool UsesLapLeaderBonuses => LedLapBonus > 0 || MostLapsLedBonus > 0;
    [JsonIgnore] public bool UsesStages => StageCount > 0 && StagePoints.Count > 0;
    [JsonIgnore] public bool UsesFastestLap => FastestLapPoints > 0;
}

public sealed record PlayoffRoundDefinition
{
    public string Name { get; init; } = "";
    public int RaceCount { get; init; }
    public int Drivers { get; init; }
    public int ResetPoints { get; init; }
}

public sealed record ResetRule
{
    public ResetKind Kind { get; init; }
    /// <summary>Starting points by seed (index 0 = seed #1) for <see cref="ResetKind.SeedTable"/>.</summary>
    public IReadOnlyList<int> SeedTable { get; init; } = [];
    public int BasePoints { get; init; }
    public int PointsPerRegularSeasonWin { get; init; }
    /// <summary>2012: only top-10 automatic qualifiers receive the per-win seeding bonus.</summary>
    public bool WinBonusOnlyForAutomaticQualifiers { get; init; }

    public int StartingPointsFor(int seed, int regularSeasonWins, bool automaticQualifier) => Kind switch
    {
        ResetKind.SeedTable => seed >= 1 && seed <= SeedTable.Count ? SeedTable[seed - 1] : throw new InvalidOperationException($"Seed table has no entry for seed #{seed}."),
        ResetKind.BasePlusWins => BasePoints + ((WinBonusOnlyForAutomaticQualifiers && !automaticQualifier) ? 0 : PointsPerRegularSeasonWin * regularSeasonWins),
        _ => 0,
    };
}

public sealed record PostseasonRule
{
    public string DisplayName { get; init; } = "Chase";
    public QualificationMode Qualification { get; init; }
    public int FieldSize { get; init; }
    public int RaceCount { get; init; }

    // Win-and-in (2016)
    public int WinAndInMaxPointsRank { get; init; }
    public bool RequireAllRacesAttempted { get; init; }
    public bool DashForCashCountsTowardEntry { get; init; }
    public int DashForCashWinsPerWinEquivalent { get; init; } = 2;

    // Wildcards (2012)
    public int AutomaticQualifiers { get; init; }
    public int WildcardMinRank { get; init; }
    public int WildcardMaxRank { get; init; }
    public int WildcardCount { get; init; }

    public ResetRule Reset { get; init; } = new();
    /// <summary>Elimination rounds (empty for continuous Chase formats).</summary>
    public IReadOnlyList<PlayoffRoundDefinition> Rounds { get; init; } = [];
    public ChampionMode ChampionMode { get; init; }

    [JsonIgnore] public bool IsElimination => Rounds.Count > 0;
}

/// <summary>
/// A complete, serializable, versioned championship ruleset. Historical presets are immutable
/// (<see cref="IsLocked"/>); a season stores its own snapshot copy plus a SHA-256 hash.
/// </summary>
public sealed record RulesetDefinition
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public int Version { get; init; } = 1;
    public bool IsLocked { get; init; }
    public bool IsCustom { get; init; }
    public string? DerivedFromId { get; init; }
    public SeriesId Series { get; init; }
    public int Year { get; init; }
    public MechanismFamily Mechanism { get; init; }
    public string Explanation { get; init; } = "";
    public int StandardRaceCount { get; init; }
    /// <summary>Historical maximum starting field (informational; finish points use the fixed table).</summary>
    public int FieldCap { get; init; }
    public FinishPointsRule FinishPoints { get; init; } = new();
    public BonusRule Bonuses { get; init; } = new();
    public PostseasonRule? Postseason { get; init; }
    public IReadOnlyList<TieBreakMethod> StandingsTieBreaks { get; init; } = [];
    public IReadOnlyList<TieBreakMethod> RoundTieBreaks { get; init; } = [];
    /// <summary>Whether a driver must hold a declared championship in this series to score driver points.</summary>
    public bool RequiresSeriesDeclaration { get; init; } = true;
    public IReadOnlyList<string> Sources { get; init; } = [];
    public IReadOnlyList<string> Assumptions { get; init; } = [];

    [JsonIgnore] public bool HasPostseason => Postseason is not null && Postseason.Qualification != QualificationMode.None;
    [JsonIgnore] public int MaxPointsPerRace =>
        FinishPoints.PointsFor(1) + Bonuses.WinBonus + Bonuses.LedLapBonus + Bonuses.MostLapsLedBonus
        + Bonuses.StageCount * Bonuses.StagePointsFor(1) + Bonuses.FastestLapPoints;

    public static JsonSerializerOptions JsonOptions { get; } = CreateOptions(indented: true);
    private static readonly JsonSerializerOptions CanonicalOptions = CreateOptions(indented: false);

    private static JsonSerializerOptions CreateOptions(bool indented)
    {
        var o = new JsonSerializerOptions
        {
            WriteIndented = indented,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };
        o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
        return o;
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static RulesetDefinition FromJson(string json) =>
        JsonSerializer.Deserialize<RulesetDefinition>(json, JsonOptions) ?? throw new FormatException("Empty ruleset JSON.");

    /// <summary>SHA-256 over canonical JSON; stored with every season snapshot to prove immutability.</summary>
    public string ComputeHash()
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(this, CanonicalOptions));
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    /// <summary>Deep copy via serialization so no reference is ever shared between seasons.</summary>
    public RulesetDefinition DeepCopy() => FromJson(ToJson());

    /// <summary>Creates an editable custom derivative with its own identity. Never mutates the source.</summary>
    public RulesetDefinition CloneAsCustom(string name, string? id = null) => DeepCopy() with
    {
        Id = id ?? $"custom_{Guid.NewGuid():N}",
        Name = string.IsNullOrWhiteSpace(name) ? $"Custom — {Name}" : name,
        Version = 1,
        IsLocked = false,
        IsCustom = true,
        DerivedFromId = Id,
        Explanation = $"Custom rules derived from '{Name}' ({Id}). Not an authentic historical format.\n\n{Explanation}",
    };
}
