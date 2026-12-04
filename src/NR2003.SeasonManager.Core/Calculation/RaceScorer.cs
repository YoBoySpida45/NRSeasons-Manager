using NR2003.SeasonManager.Core.Rules;

namespace NR2003.SeasonManager.Core.Calculation;

public static class EligibilityRules
{
    /// <summary>Whether an entry earns driver championship points in this season's series.</summary>
    public static (bool Eligible, bool NeedsReview, string? Reason) ForEntry(RulesetDefinition rules, ParticipantInput participant, RaceEntryInput entry)
    {
        if (entry.PointsEligibleOverride is bool ov)
            return ov ? (true, false, null) : (false, false, entry.EligibilityOverrideReason ?? "Entry-specific override: not eligible for driver points in this race.");
        if (!rules.RequiresSeriesDeclaration) return (true, false, null);
        return participant.Eligibility switch
        {
            EligibilityStatus.Eligible => (true, false, null),
            EligibilityStatus.Ineligible => (false, false, $"Not declared for {rules.Series.ToString().ToUpperInvariant()} driver points — finish stands, no driver points."),
            _ => (true, true, "Championship declaration not confirmed — scored provisionally (needs review)."),
        };
    }
}

/// <summary>Scores one race under one season's ruleset snapshot. Pure: no I/O and no shared state.</summary>
public static class RaceScorer
{
    public static RaceScoreSheet Score(
        RulesetDefinition rules,
        RaceResultInput race,
        IReadOnlyDictionary<Guid, ParticipantInput> participants,
        IEnumerable<PenaltyInput> penalties,
        IEnumerable<ManualBonusInput> bonuses,
        string raceName = "",
        bool isPostseason = false,
        int roundIndex = -1)
    {
        var b = rules.Bonuses;
        var provisionalReasons = new List<string>();

        // Disqualified entries move to the rear; everyone behind them moves up (official order).
        var ordered = race.Entries
            .OrderBy(e => e.Disqualified)
            .ThenBy(e => e.FinishPosition <= 0 ? int.MaxValue : e.FinishPosition)
            .ToList();
        var officialPos = new Dictionary<RaceEntryInput, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < ordered.Count; i++) officialPos[ordered[i]] = i + 1;

        var winnerEntry = ordered.FirstOrDefault(e => !e.Disqualified);
        var encumbered = penalties.Where(p => p.RaceIndex == race.RaceIndex && p.RemoveWinEligibility).Select(p => p.DriverId).ToHashSet();
        var racePenalties = penalties.Where(p => p.RaceIndex == race.RaceIndex && p.PointsDeducted != 0).ToList();
        var raceBonuses = bonuses.Where(x => x.RaceIndex == race.RaceIndex).ToList();

        // Lap-leader facts: from the export (genuine) or from explicit user overrides. Never guessed.
        var lapLeaderDataAvailable = race.LapsLedKnown;
        int maxLed = lapLeaderDataAvailable
            ? race.Entries.Where(e => !e.Disqualified).Select(e => e.LapsLed ?? 0).DefaultIfEmpty(0).Max()
            : 0;
        var anyMostLedOverride = race.Entries.Any(e => e.MostLapsLedOverride == true);

        if (b.UsesLapLeaderBonuses && !lapLeaderDataAvailable && !race.Entries.Any(e => e.LedLapOverride.HasValue || e.MostLapsLedOverride.HasValue))
            provisionalReasons.Add("Provisional: laps-led data missing (led-a-lap / most-laps-led bonuses not awarded except the winner's led-final-lap point).");
        if (b.UsesStages && !race.StagesKnown)
            provisionalReasons.Add("Provisional: stage results missing.");
        if (b.UsesFastestLap && !race.FastestLapKnown)
            provisionalReasons.Add("Provisional: fastest-lap award missing.");
        if (race.TotalLaps is int laps && lapLeaderDataAvailable)
        {
            var totalLed = race.Entries.Sum(e => e.LapsLed ?? 0);
            if (totalLed > laps) provisionalReasons.Add($"Warning: laps led total ({totalLed}) exceeds race distance ({laps}).");
        }

        var scores = new List<DriverRaceScore>(ordered.Count);
        var anyNeedsReview = false;
        foreach (var e in ordered)
        {
            participants.TryGetValue(e.DriverId, out var participant);
            participant ??= new ParticipantInput { DriverId = e.DriverId, DisplayName = "Unknown driver", Eligibility = EligibilityStatus.NeedsReview };
            var (eligible, needsReview, reason) = EligibilityRules.ForEntry(rules, participant, e);
            anyNeedsReview |= needsReview && eligible;
            var notes = new List<string>();
            if (reason is not null) notes.Add(reason);

            var pos = officialPos[e];
            var isWinner = ReferenceEquals(e, winnerEntry);
            int basePts = 0, win = 0, led = 0, most = 0, s1 = 0, s2 = 0, fl = 0;
            var provisional = needsReview;

            if (e.Disqualified)
            {
                notes.Add("Disqualified: moved to the rear, no points, no win credit.");
            }
            else if (eligible)
            {
                basePts = rules.FinishPoints.PointsFor(pos);
                notes.Add($"P{pos} finish = {basePts} pts" + (pos != e.FinishPosition ? $" (classified P{e.FinishPosition}, moved up by a disqualification)" : ""));

                if (isWinner && b.WinBonus > 0)
                {
                    win = b.WinBonus;
                    notes.Add($"Race win bonus +{win}");
                }

                // Led at least one lap
                if (b.LedLapBonus > 0)
                {
                    bool? ledAny = e.LedLapOverride ?? (lapLeaderDataAvailable ? (e.LapsLed ?? 0) > 0 : null);
                    if (ledAny is null && isWinner)
                    {
                        ledAny = true;
                        notes.Add("Led-a-lap bonus derived: the winner led the final lap.");
                    }
                    if (ledAny == true) { led = b.LedLapBonus; notes.Add($"Led at least one lap +{led}" + (e.LedLapOverride.HasValue ? " (user-supplied)" : "")); }
                    else if (ledAny is null) provisional = true;
                }

                // Led the most laps (ties: every tied leader receives the bonus)
                if (b.MostLapsLedBonus > 0)
                {
                    bool? mostLed = e.MostLapsLedOverride
                        ?? (anyMostLedOverride ? (bool?)false : null)
                        ?? (lapLeaderDataAvailable ? (maxLed > 0 && (e.LapsLed ?? 0) == maxLed) : null);
                    if (mostLed == true) { most = b.MostLapsLedBonus; notes.Add($"Led the most laps +{most}" + (e.MostLapsLedOverride.HasValue ? " (user-supplied)" : $" ({maxLed} laps)")); }
                    else if (mostLed is null) provisional = true;
                }

                if (b.UsesStages)
                {
                    if (race.StagesKnown)
                    {
                        s1 = b.StagePointsFor(e.Stage1Position);
                        s2 = b.StageCount >= 2 ? b.StagePointsFor(e.Stage2Position) : 0;
                        if (s1 > 0) notes.Add($"Stage 1 P{e.Stage1Position} +{s1}");
                        if (s2 > 0) notes.Add($"Stage 2 P{e.Stage2Position} +{s2}");
                    }
                    else provisional = true;
                }

                if (b.UsesFastestLap)
                {
                    if (race.FastestLapKnown)
                    {
                        if (e.FastestLap) { fl = b.FastestLapPoints; notes.Add($"Fastest lap +{fl}"); }
                    }
                    else provisional = true;
                }
            }
            else if (isWinner)
            {
                notes.Add("Race winner, but not eligible for driver points: no win bonus and no postseason credit.");
            }

            var manual = raceBonuses.Where(x => x.DriverId == e.DriverId).Sum(x => x.Points);
            foreach (var mb in raceBonuses.Where(x => x.DriverId == e.DriverId)) notes.Add($"Manual adjustment {mb.Points:+0;-0}: {mb.Reason}");
            var pen = -racePenalties.Where(p => p.DriverId == e.DriverId).Sum(p => p.PointsDeducted);
            foreach (var p in racePenalties.Where(p => p.DriverId == e.DriverId)) notes.Add($"Penalty −{p.PointsDeducted}: {p.Reason}");

            var countsAsWin = isWinner && eligible && !e.Disqualified && !encumbered.Contains(e.DriverId);
            if (isWinner && encumbered.Contains(e.DriverId)) notes.Add("Win encumbered by penalty: does not count for postseason eligibility or seeding.");

            scores.Add(new DriverRaceScore
            {
                DriverId = e.DriverId,
                CarNumber = e.CarNumber,
                FinishPosition = e.FinishPosition,
                OfficialPosition = pos,
                PointsEligible = eligible,
                IsRaceWinner = isWinner,
                CountsAsChampionshipWin = countsAsWin,
                Disqualified = e.Disqualified,
                LapsLed = e.LapsLed,
                LapsCompleted = e.LapsCompleted,
                Status = e.Status,
                BasePoints = basePts,
                WinBonus = win,
                LedLapBonus = led,
                MostLapsLedBonus = most,
                Stage1Points = s1,
                Stage2Points = s2,
                FastestLapPoints = fl,
                ManualAdjustment = manual,
                PenaltyAdjustment = pen,
                Provisional = provisional,
                Notes = notes,
            });
        }

        // Penalties against drivers who did not start this race still apply at this race index.
        foreach (var p in racePenalties.Where(p => scores.All(s => s.DriverId != p.DriverId)))
        {
            scores.Add(new DriverRaceScore
            {
                DriverId = p.DriverId,
                FinishPosition = 0,
                OfficialPosition = 0,
                PointsEligible = true,
                Status = "Did not start",
                PenaltyAdjustment = -p.PointsDeducted,
                Notes = [$"Penalty −{p.PointsDeducted}: {p.Reason}"],
            });
        }
        foreach (var mb in raceBonuses.Where(x => scores.All(s => s.DriverId != x.DriverId)))
        {
            scores.Add(new DriverRaceScore
            {
                DriverId = mb.DriverId,
                PointsEligible = true,
                Status = "Did not start",
                ManualAdjustment = mb.Points,
                Notes = [$"Manual adjustment {mb.Points:+0;-0}: {mb.Reason}"],
            });
        }

        if (anyNeedsReview) provisionalReasons.Add("Provisional: one or more drivers' championship declarations need review.");

        return new RaceScoreSheet
        {
            EventId = race.EventId,
            RaceIndex = race.RaceIndex,
            Name = raceName,
            IsPostseason = isPostseason,
            RoundIndex = roundIndex,
            WinnerId = winnerEntry?.DriverId,
            Provisional = provisionalReasons.Count > 0 || scores.Any(s => s.Provisional),
            ProvisionalReasons = provisionalReasons,
            Scores = scores,
        };
    }
}
