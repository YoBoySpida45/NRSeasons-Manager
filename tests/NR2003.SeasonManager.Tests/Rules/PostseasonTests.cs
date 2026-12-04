using NR2003.SeasonManager.Core.Calculation;
using NR2003.SeasonManager.Core.Rules;
using NR2003.SeasonManager.Tests.Support;

namespace NR2003.SeasonManager.Tests.Rules;

public class Chase2026Tests
{
    [Theory]
    [InlineData(RulesPresets.Cup2026Chase, 16, 2000)]
    [InlineData(RulesPresets.Nxs2026Chase, 12, 2020)]
    [InlineData(RulesPresets.Truck2026Chase, 10, 2030)]
    public void Points_only_field_and_seeded_reset(string id, int field, int lastSeedPoints)
    {
        var sim = new SeasonSim(id, drivers: 24);
        var regular = sim.Calc().Format.RegularSeasonRaces;
        // Driver 24 wins the last regular-season race but is last in points: a win alone never qualifies.
        sim.Races(1, regular - 1);
        sim.Race(regular, sim.Front(24));
        var r = sim.Calc();
        Assert.NotNull(r.Chase);
        Assert.False(r.Chase!.IsProjection);
        Assert.Equal(field, r.Chase.Seeds.Count);
        Assert.Null(r.Seed(sim.D(24)));
        Assert.All(r.Chase.Seeds, s => Assert.Equal(QualificationReason.Points, s.QualifiedBy));
        Assert.Equal(2100, r.Seed(sim.D(1))!.StartingPoints);
        Assert.Equal(2075, r.Seed(sim.D(2))!.StartingPoints);
        Assert.Equal(2065, r.Seed(sim.D(3))!.StartingPoints);
        Assert.Equal(lastSeedPoints, r.Chase.Seeds.Single(s => s.Seed == field).StartingPoints);
        Assert.Equal(2100, r.Row(sim.D(1)).Points);
        Assert.NotNull(r.RegularSeasonFinal);
        Assert.Empty(r.Chase.Rounds);
    }

    [Fact]
    public void All_qualifiers_stay_live_and_highest_points_is_champion_not_final_race_winner()
    {
        var sim = new SeasonSim(RulesPresets.Cup2026Chase, drivers: 20);
        sim.Races(1, 35);
        sim.Race(36, sim.Front(20, 2)); // non-Chase driver wins the finale
        var r = sim.Calc();
        Assert.True(r.IsSeasonComplete);
        Assert.Equal(sim.D(1), r.ChampionId);
        Assert.Equal(sim.D(20), r.Races.Single(x => x.RaceIndex == 36).WinnerId);
        var chaseRows = r.Current.Rows.Where(x => x.IsChaseDriver).ToList();
        Assert.Equal(16, chaseRows.Count);
        Assert.DoesNotContain(chaseRows, x => x.ChaseStatus == ChaseStatus.Eliminated);
        Assert.Equal(ChaseStatus.Champion, r.Current.Rows[0].ChaseStatus);
        Assert.Equal(16, r.Current.CutlineRank);
        // Chase points accumulate from the reset without further resets: 2100 + 9 × 55 + 1 × 34 (3rd in finale)
        Assert.Equal(2100 + 9 * 55 + 34, r.Row(sim.D(1)).Points);
        Assert.Contains("not automatically champion", r.ChampionExplanation);
    }

    [Fact]
    public void Projection_and_cutline_before_the_chase()
    {
        var sim = new SeasonSim(RulesPresets.Truck2026Chase, drivers: 14);
        sim.Races(1, 5);
        var r = sim.Calc();
        Assert.True(r.Chase!.IsProjection);
        Assert.Equal(10, r.Chase.Seeds.Count);
        Assert.Equal(ChaseStatus.ProjectedIn, r.Row(sim.D(10)).ChaseStatus);
        Assert.Equal(ChaseStatus.ProjectedOut, r.Row(sim.D(11)).ChaseStatus);
        Assert.Equal(10, r.Current.CutlineRank);
    }

    [Fact]
    public void Barred_driver_is_skipped_and_next_in_points_moves_up()
    {
        var sim = new SeasonSim(RulesPresets.Nxs2026Chase, drivers: 16);
        sim.Update(3, p => p with { ChaseIneligible = true });
        sim.Races(1, 24);
        var r = sim.Calc();
        Assert.Null(r.Seed(sim.D(3)));
        Assert.NotNull(r.Seed(sim.D(13)));
    }
}

public class Elimination2016Tests
{
    /// <summary>
    /// Regular season: driver 1 wins everything. Round of 16: driver 16 wins race 27 then runs last.
    /// Round of 12/8: driver 1 wins. Finale: non-finalist driver 20 wins; driver 4 is best finalist.
    /// </summary>
    private static (SeasonSim Sim, ChampionshipResult Result) CupSeason()
    {
        var sim = new SeasonSim(RulesPresets.Cup2016Elimination, drivers: 20);
        sim.Races(1, 26);
        sim.Race(27, sim.Front(16));
        var sixteenLast = sim.Back(sim.DefaultOrder(), 16);
        for (var k = 28; k <= 35; k++) sim.Race(k, sixteenLast);
        sim.Race(36, sim.Front(20, 4, 17, 1, 2, 3));
        return (sim, sim.Calc());
    }

    [Fact]
    public void Cup_rounds_progress_16_12_8_4_and_round_winner_advances_only_one_round()
    {
        var (sim, r) = CupSeason();
        var rounds = r.Chase!.Rounds;
        Assert.Equal(4, rounds.Count);
        Assert.All(rounds, x => Assert.Equal(RoundState.Complete, x.State));
        Assert.Equal([16, 12, 8, 4], rounds.Select(x => x.Drivers.Count));

        var r16 = rounds[0];
        Assert.Equal(ChaseStatus.LockedByWin, r16.Drivers.Single(d => d.DriverId == sim.D(16)).Status);
        Assert.Equal([12, 13, 14, 15], r16.Drivers.Where(d => d.Status == ChaseStatus.Eliminated).Select(d => sim.N(d.DriverId)).OrderBy(x => x));

        var r12 = rounds[1];
        Assert.Equal(ChaseStatus.Eliminated, r12.Drivers.Single(d => d.DriverId == sim.D(16)).Status); // win only carried one round
        Assert.Equal(ChaseStatus.Eliminated, r.Row(sim.D(16)).ChaseStatus);
        Assert.Contains("Round of 12", r.Row(sim.D(16)).ChaseStatusText);
    }

    [Fact]
    public void Best_finisher_among_championship_4_is_champion_even_if_non_finalist_wins()
    {
        var (sim, r) = CupSeason();
        var finale = r.Chase!.Rounds[3];
        Assert.Equal([1, 2, 3, 4], finale.Drivers.Select(d => sim.N(d.DriverId)).OrderBy(x => x));
        Assert.Equal(sim.D(20), r.Races.Single(x => x.RaceIndex == 36).WinnerId);
        Assert.Equal(sim.D(4), r.ChampionId);
        Assert.Equal(ChaseStatus.Champion, r.Current.Rows[0].ChaseStatus);
        Assert.Equal(sim.D(4), r.Current.Rows[0].DriverId);
        Assert.Equal([4, 1, 2, 3], r.Current.Rows.Take(4).Select(x => sim.N(x.DriverId)));
        // Eliminated contenders never outrank surviving title contenders.
        var firstEliminated = r.Current.Rows.First(x => x.ChaseStatus == ChaseStatus.Eliminated).Rank;
        Assert.Equal(5, firstEliminated);
    }

    [Fact]
    public void Seeding_is_2000_plus_3_per_win_and_resets_follow_cup_ladder()
    {
        var (sim, r) = CupSeason();
        Assert.Equal(2000 + 3 * 26, r.Seed(sim.D(1))!.StartingPoints);
        Assert.Equal(2000, r.Seed(sim.D(2))!.StartingPoints);
        Assert.Equal(QualificationReason.RaceWin, r.Seed(sim.D(1))!.QualifiedBy);
        Assert.Equal(QualificationReason.Points, r.Seed(sim.D(2))!.QualifiedBy);
        // After race 29 the Round of 12 starts at 3000, after race 32 the Round of 8 at 4000, after race 35 the finale at 5000.
        Assert.Contains(r.Audit, a => a.Text.Contains("Round of 12") && a.Text.Contains("reset to 3000"));
        Assert.Contains(r.Audit, a => a.Text.Contains("Round of 8") && a.Text.Contains("reset to 4000"));
        Assert.Contains(r.Audit, a => a.Text.Contains("Championship 4") && a.Text.Contains("reset to 5000"));
    }

    [Fact]
    public void Win_and_in_requires_top_30_and_every_race_attempted()
    {
        var sim = new SeasonSim(RulesPresets.Cup2016Elimination, drivers: 36);
        for (var k = 1; k <= 26; k++)
        {
            var order = k switch { 10 => sim.Front(18), 25 => sim.Front(25), 26 => sim.Front(33), _ => sim.DefaultOrder() };
            sim.Race(k, order, absent: k == 12 ? [18] : null);
        }
        var r = sim.Calc();
        var regular = r.RegularSeasonFinal!.Rows;
        Assert.True(regular.Single(x => x.DriverId == sim.D(33)).Rank > 30);
        Assert.Null(r.Seed(sim.D(33)));                          // winner outside the original top-30 gate
        Assert.Contains(r.Chase!.Notes, n => n.Contains("Driver 33") && n.Contains("top 30"));
        Assert.Equal(QualificationReason.RaceWin, r.Seed(sim.D(25))!.QualifiedBy);
        Assert.Null(r.Seed(sim.D(18)));                          // missed race 12, no waiver
        Assert.Contains(r.Chase.Notes, n => n.Contains("Driver 18") && n.Contains("waiver"));

        sim.Update(18, p => p with { AttemptWaiver = true });
        var withWaiver = sim.Calc();
        Assert.Equal(QualificationReason.RaceWin, withWaiver.Seed(sim.D(18))!.QualifiedBy);
    }

    [Fact]
    public void Nxs_dash_4_cash_counts_for_entry_only()
    {
        var sim = new SeasonSim(RulesPresets.Nxs2016Elimination, drivers: 20);
        sim.Update(15, p => p with { DashForCashWins = 2 });
        sim.Races(1, 26);
        var r = sim.Calc();
        var seed = r.Seed(sim.D(15))!;
        Assert.Equal(QualificationReason.DashForCash, seed.QualifiedBy);
        Assert.Equal(2000, seed.StartingPoints);
        Assert.Equal(0, seed.RegularSeasonWins);
        Assert.Equal(0, r.RegularSeasonFinal!.Rows.Single(x => x.DriverId == sim.D(15)).Wins);
        Assert.Null(r.Seed(sim.D(12)));
        Assert.Equal(12, r.Chase!.Seeds.Count);

        // Trucks have no Dash 4 Cash entry rule.
        var t = new SeasonSim(RulesPresets.Truck2016Elimination, drivers: 12);
        t.Update(10, p => p with { DashForCashWins = 4 });
        t.Races(1, 16);
        Assert.Null(t.Calc().Seed(t.D(10)));
    }

    [Fact]
    public void Ineligible_or_encumbered_winners_do_not_take_chase_berths()
    {
        var sim = new SeasonSim(RulesPresets.Truck2016Elimination, drivers: 14);
        sim.Update(14, p => p with { Eligibility = EligibilityStatus.Ineligible });
        for (var k = 1; k <= 16; k++) sim.Race(k, k == 3 ? sim.Front(14) : k == 5 ? sim.Front(13) : sim.DefaultOrder());
        sim.Penalties.Add(new PenaltyInput { DriverId = sim.D(13), RaceIndex = 5, RemoveWinEligibility = true, Reason = "Encumbered win" });
        var r = sim.Calc();
        Assert.Null(r.Seed(sim.D(14)));
        Assert.Null(r.Seed(sim.D(13)));
        Assert.Equal(8, r.Chase!.Seeds.Count);
    }

    [Fact]
    public void Truck_rounds_8_6_4()
    {
        var sim = new SeasonSim(RulesPresets.Truck2016Elimination, drivers: 12);
        sim.Races(1, 23);
        var r = sim.Calc();
        Assert.Equal([8, 6, 4], r.Chase!.Rounds.Select(x => x.Drivers.Count));
        Assert.Equal(sim.D(1), r.ChampionId);
    }

    [Fact]
    public void Nxs_season_has_three_rounds_and_in_progress_bubble_statuses()
    {
        var sim = new SeasonSim(RulesPresets.Nxs2016Elimination, drivers: 14);
        sim.Races(1, 27);
        var r = sim.Calc();
        Assert.Equal(3, r.Chase!.Rounds.Count);
        Assert.Equal(RoundState.InProgress, r.Chase.Rounds[0].State);
        var statuses = r.Current.Rows.Take(12).Select(x => x.ChaseStatus).ToList();
        Assert.Contains(ChaseStatus.LockedByWin, statuses);
        Assert.Contains(ChaseStatus.OnTheBubble, statuses);
        Assert.Contains(ChaseStatus.BelowCutline, statuses);
    }
}

public class Classic2012Tests
{
    [Fact]
    public void Top_ten_plus_two_wildcards_from_11_to_20_by_wins()
    {
        var sim = new SeasonSim(RulesPresets.Cup2012Chase, drivers: 25);
        for (var k = 1; k <= 26; k++)
        {
            var order = k switch { 1 or 2 => sim.Front(15), 3 => sim.Front(18), 4 => sim.Front(24), _ => sim.DefaultOrder() };
            sim.Race(k, order);
        }
        var r = sim.Calc();
        var seeds = r.Chase!.Seeds;
        Assert.Equal(12, seeds.Count);
        Assert.Equal(10, seeds.Count(s => s.QualifiedBy == QualificationReason.AutomaticTop));
        Assert.Equal(QualificationReason.Wildcard, r.Seed(sim.D(15))!.QualifiedBy);
        Assert.Equal(QualificationReason.Wildcard, r.Seed(sim.D(18))!.QualifiedBy);
        Assert.Null(r.Seed(sim.D(11)));   // 11th with no wins loses out to winners
        Assert.Null(r.Seed(sim.D(24)));   // a winner below 20th cannot be a wild card
        Assert.Contains(r.Chase.Notes, n => n.Contains("Driver 24") && n.Contains("wild-card window"));

        Assert.Equal(2000 + 3 * 22, r.Seed(sim.D(1))!.StartingPoints); // 22 regular-season wins
        Assert.Equal(2000, r.Seed(sim.D(2))!.StartingPoints);
        Assert.Equal(2000, r.Seed(sim.D(15))!.StartingPoints);          // 2 wins, wild card: no bonus
        Assert.Equal([11, 12], seeds.Where(s => s.QualifiedBy == QualificationReason.Wildcard).Select(s => s.Seed).OrderBy(x => x));
    }

    [Fact]
    public void Wildcards_fall_back_to_points_when_too_few_winners()
    {
        var sim = new SeasonSim(RulesPresets.Cup2012Chase, drivers: 22);
        sim.Races(1, 26);
        var r = sim.Calc();
        Assert.Equal(QualificationReason.Wildcard, r.Seed(sim.D(11))!.QualifiedBy);
        Assert.Equal(QualificationReason.Wildcard, r.Seed(sim.D(12))!.QualifiedBy);
        Assert.Null(r.Seed(sim.D(13)));
    }

    [Fact]
    public void Continuous_chase_has_no_eliminations()
    {
        var sim = new SeasonSim(RulesPresets.Cup2012Chase, drivers: 20);
        sim.Races(1, 35);
        sim.Race(36, sim.Front(12));
        var r = sim.Calc();
        Assert.Empty(r.Chase!.Rounds);
        Assert.DoesNotContain(r.Current.Rows, x => x.ChaseStatus == ChaseStatus.Eliminated);
        Assert.Equal(sim.D(1), r.ChampionId);
    }

    [Theory]
    [InlineData(RulesPresets.Nxs2012FullSeason)]
    [InlineData(RulesPresets.Truck2012FullSeason)]
    public void Lower_series_2012_are_full_season_with_no_chase(string id)
    {
        var sim = new SeasonSim(id, drivers: 15);
        var races = sim.Schedule.Count;
        sim.Races(1, races - 1);
        sim.Race(races, sim.Front(5));
        var r = sim.Calc();
        Assert.Null(r.Chase);
        Assert.True(r.IsSeasonComplete);
        Assert.Equal(sim.D(1), r.ChampionId);
        Assert.Equal("Full-season championship", r.Current.Phase);
        Assert.All(r.Current.Rows, x => Assert.False(x.IsChaseDriver));
    }

    [Fact]
    public void Engines_refuse_rules_of_another_family()
    {
        var engine = new NonEliminationChase2026Engine();
        var sim = new SeasonSim(RulesPresets.Cup2016Elimination, drivers: 5);
        Assert.Throws<InvalidOperationException>(() => engine.Calculate(sim.Input()));
    }
}

public class TieBreakTests
{
    [Fact]
    public void Ties_use_wins_then_countback_with_explanations()
    {
        var sim = new SeasonSim(RulesPresets.Nxs2012FullSeason, drivers: 4);
        // Driver 3: P1 + P4 ; Driver 2: P2 + P3 -> 2012 points with led/most bonuses equalised by lapsLed unknown
        sim.Race(1, [3, 2, 1, 4], lapsLedKnown: false);
        sim.Race(2, [1, 2, 4, 3], lapsLedKnown: false);
        var r = sim.Calc();
        // Driver 3: 43+3+1 + 40 = 87 ; Driver 2: 42 + 42 = 84 -> not tied, adjust via manual bonus
        sim.Bonuses.Add(new ManualBonusInput { DriverId = sim.D(2), RaceIndex = 2, Points = 3, Reason = "test tie" });
        r = sim.Calc();
        var d3 = r.Row(sim.D(3));
        var d2 = r.Row(sim.D(2));
        Assert.Equal(d3.Points, d2.Points);
        Assert.True(d3.Rank < d2.Rank);
        Assert.Contains("most wins", d2.TieBreakNote);
    }

    [Fact]
    public void Unresolvable_tie_is_labelled_not_silently_alphabetical()
    {
        var sim = new SeasonSim(RulesPresets.Nxs2012FullSeason, drivers: 3);
        sim.Race(1, [1, 2, 3], lapsLedKnown: false);
        sim.Bonuses.Add(new ManualBonusInput { DriverId = sim.D(3), RaceIndex = 1, Points = 1, Reason = "tie" }); // 41+1 = 42 = driver 2's 42
        var r = sim.Calc();
        // Driver 2 (P2) and driver 3 (P3 + 1) are tied on 42; count-back separates them on P2 finishes.
        Assert.Contains("count-back", r.Row(sim.D(3)).TieBreakNote);
    }
}
