namespace NR2003.SeasonManager.Core.Rules;

public sealed record ValidationIssue(string Code, string Message, bool IsError = true);

/// <summary>Season-level format derived from a ruleset and a calendar length.</summary>
public sealed record SeasonFormat(int TotalRaces, int RegularSeasonRaces, int PostseasonRaces, bool IsStandardLength)
{
    public bool IsPostseasonRace(int raceIndex) => PostseasonRaces > 0 && raceIndex > RegularSeasonRaces;

    /// <summary>Returns the 0-based elimination round for a 1-based race index, or -1 if not postseason.</summary>
    public int RoundIndexFor(RulesetDefinition rules, int raceIndex)
    {
        if (!IsPostseasonRace(raceIndex) || rules.Postseason is not { IsElimination: true } post) return -1;
        var offset = raceIndex - RegularSeasonRaces;
        var cumulative = 0;
        for (var i = 0; i < post.Rounds.Count; i++)
        {
            cumulative += post.Rounds[i].RaceCount;
            if (offset <= cumulative) return i;
        }
        return post.Rounds.Count - 1;
    }

    /// <summary>1-based race index of the last race of an elimination round.</summary>
    public int LastRaceOfRound(RulesetDefinition rules, int roundIndex)
    {
        var post = rules.Postseason!;
        return RegularSeasonRaces + post.Rounds.Take(roundIndex + 1).Sum(r => r.RaceCount);
    }

    public int FirstRaceOfRound(RulesetDefinition rules, int roundIndex)
    {
        var post = rules.Postseason!;
        return RegularSeasonRaces + post.Rounds.Take(roundIndex).Sum(r => r.RaceCount) + 1;
    }
}

public static class RulesetValidator
{
    public const int MinRaces = 1;
    public const int MaxRaces = 60;

    /// <summary>
    /// Places the postseason over the LAST N races of the calendar. Historical round layouts are never
    /// silently changed: if the postseason cannot fit, a validation error is returned instead.
    /// </summary>
    public static SeasonFormat FormatFor(RulesetDefinition rules, int totalRaces)
    {
        var post = rules.HasPostseason ? rules.Postseason!.RaceCount : 0;
        var regular = Math.Max(0, totalRaces - post);
        return new SeasonFormat(totalRaces, regular, Math.Min(post, totalRaces), totalRaces == rules.StandardRaceCount);
    }

    public static IReadOnlyList<ValidationIssue> Validate(RulesetDefinition rules, int? totalRaces = null)
    {
        var issues = new List<ValidationIssue>();
        void Err(string code, string msg) => issues.Add(new ValidationIssue(code, msg));
        void Warn(string code, string msg) => issues.Add(new ValidationIssue(code, msg, IsError: false));

        if (string.IsNullOrWhiteSpace(rules.Id)) Err("id", "Ruleset needs an id.");
        if (string.IsNullOrWhiteSpace(rules.Name)) Err("name", "Ruleset needs a name.");
        if (rules.FinishPoints.PointsFor(1) <= 0) Err("points.winner", "First place must earn at least 1 point.");
        if (rules.FinishPoints.CustomTable is null && rules.FinishPoints.SecondPlacePoints > rules.FinishPoints.WinnerPoints)
            Err("points.order", "Second place cannot earn more than the winner.");
        if (rules.FinishPoints.Decrement < 0) Err("points.decrement", "Position decrement cannot be negative.");
        if (rules.Bonuses.StageCount < 0 || rules.Bonuses.StageCount > 4) Err("stages.count", "Stage count must be between 0 and 4.");
        if (rules.Bonuses.StageCount > 0 && rules.Bonuses.StagePoints.Count == 0) Err("stages.points", "Stages are enabled but no stage points are defined.");

        var races = totalRaces ?? rules.StandardRaceCount;
        if (races < MinRaces || races > MaxRaces) Err("calendar.length", $"Calendar must have between {MinRaces} and {MaxRaces} races (has {races}).");

        if (rules.Mechanism == MechanismFamily.FullSeasonClassic2012 && rules.HasPostseason)
            Err("mechanism.fullseason", "A full-season format cannot define a postseason.");

        if (rules.HasPostseason)
        {
            var p = rules.Postseason!;
            if (p.FieldSize < 1) Err("post.field", "Postseason field must contain at least one driver.");
            if (p.RaceCount < 1) Err("post.races", "Postseason must contain at least one race.");
            if (p.RaceCount >= races) Err("post.fit", $"The {p.RaceCount}-race {p.DisplayName} cannot fit a {races}-race calendar (needs at least one regular-season race).");

            if (p.Reset.Kind == ResetKind.SeedTable && p.Reset.SeedTable.Count < p.FieldSize)
                Err("post.seedtable", $"Seed table has {p.Reset.SeedTable.Count} entries for a {p.FieldSize}-driver field.");
            if (p.Reset.Kind == ResetKind.SeedTable)
                for (var i = 1; i < p.Reset.SeedTable.Count; i++)
                    if (p.Reset.SeedTable[i] > p.Reset.SeedTable[i - 1]) Err("post.seedorder", "Seed table must not increase for lower seeds.");

            switch (p.Qualification)
            {
                case QualificationMode.TopPlusWildcards:
                    if (p.AutomaticQualifiers + p.WildcardCount != p.FieldSize)
                        Err("post.wildcards", $"Automatic qualifiers ({p.AutomaticQualifiers}) + wild cards ({p.WildcardCount}) must equal the field ({p.FieldSize}).");
                    if (p.WildcardMinRank <= p.AutomaticQualifiers || p.WildcardMaxRank < p.WildcardMinRank)
                        Err("post.wildcardrange", "Wild-card rank window must start after the automatic qualifiers and be non-empty.");
                    if (p.WildcardMaxRank - p.WildcardMinRank + 1 < p.WildcardCount)
                        Err("post.wildcardwindow", "Wild-card window is smaller than the number of wild cards.");
                    break;
                case QualificationMode.WinAndIn:
                    if (p.WinAndInMaxPointsRank > 0 && p.WinAndInMaxPointsRank < p.FieldSize)
                        Warn("post.winandin", "Win-and-in points gate is tighter than the field size.");
                    break;
            }

            if (p.IsElimination)
            {
                if (p.Rounds.Sum(r => r.RaceCount) != p.RaceCount)
                    Err("rounds.sum", $"Round lengths ({string.Join("/", p.Rounds.Select(r => r.RaceCount))}) must add up to the {p.RaceCount}-race postseason.");
                if (p.Rounds[0].Drivers != p.FieldSize)
                    Err("rounds.first", $"First round must start with the full {p.FieldSize}-driver field.");
                for (var i = 0; i < p.Rounds.Count; i++)
                {
                    var r = p.Rounds[i];
                    if (r.RaceCount < 1) Err("rounds.length", $"{r.Name} must contain at least one race.");
                    if (r.Drivers < 1) Err("rounds.drivers", $"{r.Name} must contain at least one driver.");
                    if (i > 0 && r.Drivers >= p.Rounds[i - 1].Drivers)
                        Err("rounds.shrink", $"{r.Name} must have fewer drivers than {p.Rounds[i - 1].Name}.");
                }
                if (p.ChampionMode == ChampionMode.BestFinishAmongFinalists && p.Rounds[^1].RaceCount != 1)
                    Err("rounds.finale", "'Best finish among finalists' requires a single-race final round.");
            }
            else if (p.ChampionMode == ChampionMode.BestFinishAmongFinalists)
            {
                Err("post.championmode", "'Best finish among finalists' requires elimination rounds.");
            }
        }

        if (rules.IsLocked && totalRaces is int t && t != rules.StandardRaceCount)
            Warn("calendar.nonstandard", $"Historical rules with a non-standard {t}-race calendar (standard {rules.StandardRaceCount}). The postseason stays on the last {(rules.HasPostseason ? rules.Postseason!.RaceCount : 0)} races.");

        return issues;
    }
}
