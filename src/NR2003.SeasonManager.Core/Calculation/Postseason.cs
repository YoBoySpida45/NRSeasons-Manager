using NR2003.SeasonManager.Core.Rules;

namespace NR2003.SeasonManager.Core.Calculation;

/// <summary>A driver's regular-season position used by qualification.</summary>
public sealed record RankedDriver(DriverStats Stats, int Rank);

public static class ChaseQualification
{
    /// <summary>
    /// Selects and seeds the postseason field from the ranked regular-season standings (points-eligible
    /// drivers only). Pure: depends only on the ruleset snapshot and the supplied standings.
    /// </summary>
    /// <param name="regularSeasonRacesHeld">Regular-season races that have results (for the attempt-every-race rule).</param>
    public static IReadOnlyList<ChaseSeedResult> Qualify(
        RulesetDefinition rules,
        IReadOnlyList<RankedDriver> ranked,
        IReadOnlyCollection<int> regularSeasonRacesHeld,
        List<string> notes)
    {
        var post = rules.Postseason ?? throw new InvalidOperationException("Ruleset has no postseason.");
        return post.Qualification switch
        {
            QualificationMode.PointsOnly => PointsOnly(post, ranked, notes),
            QualificationMode.TopPlusWildcards => TopPlusWildcards(post, ranked, notes),
            QualificationMode.WinAndIn => WinAndIn(post, ranked, regularSeasonRacesHeld, notes),
            _ => [],
        };
    }

    private static int RegularWins(DriverStats s, IReadOnlyCollection<int>? races = null) =>
        s.Finishes.Count(f => f.ChampionshipWin && (races is null || races.Contains(f.RaceIndex)));

    private static IReadOnlyList<ChaseSeedResult> PointsOnly(PostseasonRule post, IReadOnlyList<RankedDriver> ranked, List<string> notes)
    {
        var field = new List<RankedDriver>();
        foreach (var r in ranked)
        {
            if (field.Count >= post.FieldSize) break;
            if (r.Stats.ChaseIneligible) { notes.Add($"{r.Stats.Name} (P{r.Rank}) is barred from the {post.DisplayName}; the next driver in points moves up."); continue; }
            field.Add(r);
        }
        var seeds = new List<ChaseSeedResult>();
        for (var i = 0; i < field.Count; i++)
        {
            var r = field[i];
            var start = post.Reset.StartingPointsFor(i + 1, RegularWins(r.Stats), automaticQualifier: true);
            seeds.Add(new ChaseSeedResult
            {
                DriverId = r.Stats.DriverId,
                Seed = i + 1,
                StartingPoints = start,
                QualifiedBy = QualificationReason.Points,
                RegularSeasonRank = r.Rank,
                RegularSeasonPoints = r.Stats.Points,
                RegularSeasonWins = RegularWins(r.Stats),
                Explanation = $"Qualified on points: P{r.Rank} in regular-season driver points ({r.Stats.Points}). Seed #{i + 1} starts the {post.DisplayName} on {start}." +
                              (RegularWins(r.Stats) > 0 ? " Wins do not change qualification or seeding in this format." : ""),
            });
        }
        if (field.Count < post.FieldSize) notes.Add($"Only {field.Count} eligible drivers for a {post.FieldSize}-driver {post.DisplayName}.");
        return seeds;
    }

    private static IReadOnlyList<ChaseSeedResult> TopPlusWildcards(PostseasonRule post, IReadOnlyList<RankedDriver> ranked, List<string> notes)
    {
        var candidates = ranked.Where(r => !r.Stats.ChaseIneligible).ToList();
        foreach (var r in ranked.Where(r => r.Stats.ChaseIneligible && r.Rank <= post.WildcardMaxRank))
            notes.Add($"{r.Stats.Name} (P{r.Rank}) is barred from the {post.DisplayName}.");

        var automatic = candidates.Where(r => r.Rank <= post.AutomaticQualifiers).ToList();
        var wildcardSlots = post.FieldSize - automatic.Count;
        var pool = candidates.Where(r => r.Rank >= post.WildcardMinRank && r.Rank <= post.WildcardMaxRank).ToList();

        var byWins = pool.Where(r => RegularWins(r.Stats) > 0)
            .OrderByDescending(r => RegularWins(r.Stats)).ThenBy(r => r.Rank).Take(wildcardSlots).ToList();
        var wildcards = new List<(RankedDriver Driver, string Why)>();
        wildcards.AddRange(byWins.Select(r => (r, $"Wild card: P{r.Rank} (11th–20th window) with {RegularWins(r.Stats)} regular-season win(s)")));
        foreach (var r in pool.Except(byWins).OrderBy(r => r.Rank).Take(wildcardSlots - wildcards.Count))
            wildcards.Add((r, $"Wild card on points: too few race winners in the {post.WildcardMinRank}th–{post.WildcardMaxRank}th window; highest remaining in points (P{r.Rank})"));

        foreach (var r in candidates.Where(r => r.Rank > post.WildcardMaxRank && RegularWins(r.Stats) > 0))
            notes.Add($"{r.Stats.Name} won {RegularWins(r.Stats)} race(s) but is P{r.Rank}, outside the {post.WildcardMinRank}–{post.WildcardMaxRank} wild-card window: not eligible.");

        var entries = new List<(RankedDriver Driver, bool Auto, string Why)>();
        entries.AddRange(automatic.Select(r => (r, true, $"Automatic qualifier: P{r.Rank} in regular-season points")));
        entries.AddRange(wildcards.Select(w => (w.Driver, false, w.Why)));

        var seeded = entries
            .Select(e => (e.Driver, e.Auto, e.Why, Start: post.Reset.StartingPointsFor(0, RegularWins(e.Driver.Stats), e.Auto)))
            .OrderByDescending(e => e.Start).ThenByDescending(e => e.Auto).ThenBy(e => e.Driver.Rank)
            .ToList();

        return seeded.Select((e, i) => new ChaseSeedResult
        {
            DriverId = e.Driver.Stats.DriverId,
            Seed = i + 1,
            StartingPoints = e.Start,
            QualifiedBy = e.Auto ? QualificationReason.AutomaticTop : QualificationReason.Wildcard,
            RegularSeasonRank = e.Driver.Rank,
            RegularSeasonPoints = e.Driver.Stats.Points,
            RegularSeasonWins = RegularWins(e.Driver.Stats),
            Explanation = $"{e.Why}. Starts on {e.Start}" + (e.Auto
                ? $" = {post.Reset.BasePoints} + {post.Reset.PointsPerRegularSeasonWin} × {RegularWins(e.Driver.Stats)} win(s)."
                : $" (wild cards receive no per-win seeding bonus{(RegularWins(e.Driver.Stats) > 0 ? $" despite {RegularWins(e.Driver.Stats)} win(s)" : "")})."),
        }).ToList();
    }

    private static IReadOnlyList<ChaseSeedResult> WinAndIn(PostseasonRule post, IReadOnlyList<RankedDriver> ranked, IReadOnlyCollection<int> regularRaces, List<string> notes)
    {
        bool Attempted(DriverStats s) => s.AttemptWaiver || regularRaces.All(r => s.Finishes.Any(f => f.RaceIndex == r));
        int D4cEquivalent(DriverStats s) => post.DashForCashCountsTowardEntry && post.DashForCashWinsPerWinEquivalent > 0
            ? s.DashForCashWins / post.DashForCashWinsPerWinEquivalent : 0;

        var gated = new List<RankedDriver>();
        foreach (var r in ranked)
        {
            if (r.Stats.ChaseIneligible) { if (RegularWins(r.Stats, regularRaces) > 0 || r.Rank <= post.FieldSize) notes.Add($"{r.Stats.Name} is barred from the {post.DisplayName}."); continue; }
            if (post.WinAndInMaxPointsRank > 0 && r.Rank > post.WinAndInMaxPointsRank)
            {
                if (RegularWins(r.Stats, regularRaces) > 0) notes.Add($"{r.Stats.Name} won but is P{r.Rank}, outside the top {post.WinAndInMaxPointsRank}: not Chase-eligible (original 2016 rule).");
                continue;
            }
            if (post.RequireAllRacesAttempted && !Attempted(r.Stats))
            {
                if (RegularWins(r.Stats, regularRaces) > 0 || r.Rank <= post.FieldSize)
                    notes.Add($"{r.Stats.Name} did not attempt every regular-season race and has no waiver: not Chase-eligible.");
                continue;
            }
            gated.Add(r);
        }

        var winners = gated
            .Where(r => RegularWins(r.Stats, regularRaces) > 0 || D4cEquivalent(r.Stats) > 0)
            .OrderByDescending(r => RegularWins(r.Stats, regularRaces) + D4cEquivalent(r.Stats))
            .ThenBy(r => r.Rank)
            .ToList();
        var locked = winners.Take(post.FieldSize).ToList();
        foreach (var r in winners.Skip(post.FieldSize))
            notes.Add($"{r.Stats.Name} has a win but more eligible winners than Chase spots: ranked out by win count then points.");
        var byPoints = gated.Except(locked).OrderBy(r => r.Rank).Take(post.FieldSize - locked.Count).ToList();

        var entries = locked.Select(r =>
            {
                var wins = RegularWins(r.Stats, regularRaces);
                var viaD4c = wins == 0;
                return (Driver: r, Reason: viaD4c ? QualificationReason.DashForCash : QualificationReason.RaceWin,
                    Why: viaD4c
                        ? $"Qualified via Dash 4 Cash: {r.Stats.DashForCashWins} Dash 4 Cash wins count as one win for Chase entry (not a race win; no seeding bonus)"
                        : $"Win-and-in: {wins} regular-season win(s), P{r.Rank} (inside top {post.WinAndInMaxPointsRank}), attempted every race{(r.Stats.AttemptWaiver ? " (waiver)" : "")}");
            })
            .Concat(byPoints.Select(r => (Driver: r, Reason: QualificationReason.Points, Why: $"Qualified on points: P{r.Rank} among eligible non-winners")))
            .ToList();

        var seeded = entries
            .Select(e => (e.Driver, e.Reason, e.Why, Start: post.Reset.StartingPointsFor(0, RegularWins(e.Driver.Stats, regularRaces), true)))
            .OrderByDescending(e => e.Start).ThenBy(e => e.Driver.Rank)
            .ToList();
        return seeded.Select((e, i) => new ChaseSeedResult
        {
            DriverId = e.Driver.Stats.DriverId,
            Seed = i + 1,
            StartingPoints = e.Start,
            QualifiedBy = e.Reason,
            RegularSeasonRank = e.Driver.Rank,
            RegularSeasonPoints = e.Driver.Stats.Points,
            RegularSeasonWins = RegularWins(e.Driver.Stats, regularRaces),
            Explanation = $"{e.Why}. Starts on {e.Start} = {post.Reset.BasePoints} + {post.Reset.PointsPerRegularSeasonWin} × {RegularWins(e.Driver.Stats, regularRaces)} regular-season win(s).",
        }).ToList();
    }
}

public sealed record AdvancementLine(DriverStats Driver, ChaseStatus Status, string Explanation, int RoundWins, int? BestFinish);

public static class RoundAdvancement
{
    /// <summary>
    /// Decides who advances from an elimination round. A win in the round by a still-active driver locks
    /// that driver into the NEXT round only; remaining spots go on points with round tie-breaks.
    /// </summary>
    public static IReadOnlyList<AdvancementLine> Evaluate(
        RulesetDefinition rules,
        IReadOnlyList<DriverStats> active,
        int nextRoundDrivers,
        TieScope roundScope,
        bool roundComplete,
        bool roundStarted)
    {
        var methods = rules.RoundTieBreaks;
        int WinsIn(DriverStats s) => s.ChampionshipWinsIn(roundScope.FromRace, roundScope.ToRace);
        int? Best(DriverStats s) => s.Finishes.Where(f => f.RaceIndex >= roundScope.FromRace && f.RaceIndex <= roundScope.ToRace)
            .Select(f => (int?)f.Position).DefaultIfEmpty(null).Min();

        var winners = active.Where(s => WinsIn(s) > 0).ToList();
        winners.Sort((a, b) =>
        {
            var c = WinsIn(b).CompareTo(WinsIn(a));
            if (c != 0) return c;
            c = b.Points.CompareTo(a.Points);
            return c != 0 ? c : TieBreaker.Compare(a, b, methods, roundScope).Result;
        });
        var locked = winners.Take(nextRoundDrivers).ToList();
        var rest = TieBreaker.Rank(active.Except(locked), s => s.Points, methods, roundScope);
        var slots = nextRoundDrivers - locked.Count;
        var cutPoints = slots > 0 && rest.Count > slots - 1 ? rest[slots - 1].Driver.Points : (int?)null;
        var firstOutPoints = rest.Count > slots && slots >= 0 ? rest[slots].Driver.Points : (int?)null;

        var lines = new List<AdvancementLine>();
        foreach (var w in locked)
        {
            lines.Add(new AdvancementLine(w, roundComplete ? ChaseStatus.LockedByWin : ChaseStatus.LockedByWin,
                $"Locked by win: won {WinsIn(w)} race(s) in the {roundScope.Label}; advances to the next round only.", WinsIn(w), Best(w)));
        }
        for (var i = 0; i < rest.Count; i++)
        {
            var (d, tie) = rest[i];
            var tieText = tie is null ? "" : $" {tie}";
            ChaseStatus status;
            string text;
            if (!roundStarted)
            {
                status = ChaseStatus.Active;
                text = "Active in this round.";
            }
            else if (roundComplete)
            {
                status = i < slots ? ChaseStatus.AdvancingOnPoints : ChaseStatus.Eliminated;
                text = i < slots
                    ? $"Advanced on points: {d.Points} pts, {i + 1 + locked.Count} of {nextRoundDrivers} transfer spots.{tieText}"
                    : $"Eliminated after the {roundScope.Label}: {d.Points} pts{(cutPoints is int cp ? $", {cp - d.Points} behind the last transfer spot" : "")}.{tieText}";
            }
            else
            {
                if (i < slots - 1) { status = ChaseStatus.AdvancingOnPoints; text = $"Advancing on points (projected): +{d.Points - (firstOutPoints ?? d.Points)} over the cutline.{tieText}"; }
                else if (i == slots - 1) { status = ChaseStatus.OnTheBubble; text = $"On the bubble — holding the last transfer spot by {d.Points - (firstOutPoints ?? d.Points)} pts.{tieText}"; }
                else if (i == slots) { status = ChaseStatus.OnTheBubble; text = $"On the bubble — first driver below the cutline, {(cutPoints ?? d.Points) - d.Points} pts out.{tieText}"; }
                else { status = ChaseStatus.BelowCutline; text = $"Below the cutline by {(cutPoints ?? d.Points) - d.Points} pts; a win in this round would lock in.{tieText}"; }
            }
            lines.Add(new AdvancementLine(d, status, text, WinsIn(d), Best(d)));
        }
        return lines;
    }

    /// <summary>Championship 4 finale: the best finisher among the finalists is champion.</summary>
    public static IReadOnlyList<AdvancementLine> DecideFinale(IReadOnlyList<DriverStats> finalists, int finaleRace, IReadOnlyDictionary<Guid, int> seeds)
    {
        int FinishIn(DriverStats s) => s.Finishes.Where(f => f.RaceIndex == finaleRace).Select(f => f.Position).DefaultIfEmpty(int.MaxValue).First();
        var ordered = finalists.OrderBy(FinishIn).ThenByDescending(s => s.Points)
            .ThenBy(s => seeds.TryGetValue(s.DriverId, out var x) ? x : int.MaxValue).ToList();
        var lines = new List<AdvancementLine>();
        for (var i = 0; i < ordered.Count; i++)
        {
            var s = ordered[i];
            var fin = FinishIn(s);
            var finText = fin == int.MaxValue ? "did not start the finale" : $"finished P{fin} in the finale";
            var tie = fin == int.MaxValue && ordered.Count(o => FinishIn(o) == int.MaxValue) > 1 ? " (multiple finalists without a finish: ordered by points, then seed)" : "";
            lines.Add(new AdvancementLine(s, i == 0 ? ChaseStatus.Champion : ChaseStatus.Finalist,
                i == 0
                    ? $"Champion: {finText}, the best finish among the Championship 4. Bonuses and other drivers' results do not matter."
                    : $"Championship 4 finalist, {i + 1}{Ordinal(i + 1)} in the title fight: {finText}.{tie}",
                s.ChampionshipWinsIn(finaleRace, finaleRace), fin == int.MaxValue ? null : fin));
        }
        return lines;
    }

    private static string Ordinal(int n) => (n % 100) is 11 or 12 or 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
}
