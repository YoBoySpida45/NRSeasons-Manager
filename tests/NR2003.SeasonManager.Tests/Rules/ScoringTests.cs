using NR2003.SeasonManager.Core.Calculation;
using NR2003.SeasonManager.Core.Rules;
using NR2003.SeasonManager.Tests.Support;

namespace NR2003.SeasonManager.Tests.Rules;

public class ScoringTests
{
    [Fact]
    public void Finish_points_2026()
    {
        var f = RulesPresets.Get(RulesPresets.Cup2026Chase).FinishPoints;
        Assert.Equal(55, f.PointsFor(1));
        Assert.Equal(35, f.PointsFor(2));
        Assert.Equal(34, f.PointsFor(3));
        Assert.Equal(33, f.PointsFor(4));
        Assert.Equal(2, f.PointsFor(35));
        Assert.Equal(1, f.PointsFor(36));
        Assert.Equal(1, f.PointsFor(40));
        Assert.Equal(76, RulesPresets.Get(RulesPresets.Cup2026Chase).MaxPointsPerRace);
        Assert.Equal(76, RulesPresets.Get(RulesPresets.Truck2026Chase).MaxPointsPerRace);
    }

    [Theory]
    [InlineData(RulesPresets.Cup2016Elimination, 40)]
    [InlineData(RulesPresets.Nxs2016Elimination, 40)]
    [InlineData(RulesPresets.Truck2016Elimination, 32)]
    [InlineData(RulesPresets.Cup2012Chase, 43)]
    [InlineData(RulesPresets.Nxs2012FullSeason, 43)]
    [InlineData(RulesPresets.Truck2012FullSeason, 36)]
    public void Classic_finish_points_and_bonuses(string id, int winnerBase)
    {
        var rules = RulesPresets.Get(id);
        Assert.Equal(winnerBase, rules.FinishPoints.PointsFor(1));
        Assert.Equal(winnerBase - 1, rules.FinishPoints.PointsFor(2));
        Assert.Equal(1, rules.FinishPoints.PointsFor(winnerBase));
        Assert.Equal(1, rules.FinishPoints.PointsFor(winnerBase + 5));
        Assert.Equal(3, rules.Bonuses.WinBonus);
        Assert.Equal(1, rules.Bonuses.LedLapBonus);
        Assert.Equal(1, rules.Bonuses.MostLapsLedBonus);
        Assert.False(rules.Bonuses.UsesStages);
        Assert.False(rules.Bonuses.UsesFastestLap);

        // Smaller simulated field: first place still earns the fixed historical base.
        var sim = new SeasonSim(rules, drivers: 12);
        sim.Race(1);
        var r = sim.Calc();
        var win = r.Score(1, sim.D(1));
        Assert.Equal(winnerBase, win.BasePoints);
        Assert.Equal(winnerBase + 3 + 1 + 1, win.Total);
        Assert.Equal(winnerBase - 1 + 1, r.Score(1, sim.D(2)).Total); // 2nd led 50 laps: +1 led, not most
        Assert.Equal(winnerBase - 2, r.Score(1, sim.D(3)).Total);
        Assert.Equal(0, win.StagePoints);
        Assert.Equal(0, win.FastestLapPoints);
    }

    [Fact]
    public void Stage_and_fastest_lap_awarded_only_in_2026_and_only_when_supplied()
    {
        var sim = new SeasonSim(RulesPresets.Cup2026Chase, drivers: 12);
        sim.Race(1, tweak: (d, e) => e with { Stage1Position = d, Stage2Position = d <= 10 ? 11 - d : null, FastestLap = d == 5 });
        var r = sim.Calc();
        var w = r.Score(1, sim.D(1));
        Assert.Equal(55 + 10 + 1, w.Total);
        Assert.Equal(35 + 9 + 2, r.Score(1, sim.D(2)).Total);
        Assert.Equal(32 + 6 + 5 + 1, r.Score(1, sim.D(5)).Total); // P5 = 32, stage 1 P5 = 6, stage 2 P6 = 5, fastest lap 1
        Assert.False(r.Races[0].Provisional);
    }

    [Fact]
    public void Max_2026_race_is_76()
    {
        var sim = new SeasonSim(RulesPresets.Nxs2026Chase, drivers: 10);
        sim.Race(1, tweak: (d, e) => e with { Stage1Position = d, Stage2Position = d, FastestLap = d == 1 });
        Assert.Equal(76, sim.Calc().Score(1, sim.D(1)).Total);
    }

    [Fact]
    public void Missing_stage_data_is_provisional_and_never_invented()
    {
        var sim = new SeasonSim(RulesPresets.Truck2026Chase, drivers: 10);
        sim.Race(1, stagesKnown: false, fastestKnown: false);
        var r = sim.Calc();
        var sheet = r.Races[0];
        Assert.True(sheet.Provisional);
        Assert.Contains(sheet.ProvisionalReasons, x => x.Contains("stage results missing"));
        Assert.All(sheet.Scores, s => Assert.Equal(0, s.StagePoints));
        Assert.All(sheet.Scores, s => Assert.Equal(0, s.FastestLapPoints));
        Assert.Equal(55, r.Score(1, sim.D(1)).Total);
    }

    [Fact]
    public void Missing_laps_led_gives_winner_led_lap_only_and_marks_provisional()
    {
        var sim = new SeasonSim(RulesPresets.Cup2016Elimination, drivers: 10);
        sim.Race(1, lapsLedKnown: false);
        var r = sim.Calc();
        Assert.True(r.Races[0].Provisional);
        var w = r.Score(1, sim.D(1));
        Assert.Equal(1, w.LedLapBonus);
        Assert.Equal(0, w.MostLapsLedBonus);
        Assert.Equal(40 + 3 + 1, w.Total);
        Assert.Contains(w.Notes, n => n.Contains("winner led the final lap"));
        Assert.Equal(39, r.Score(1, sim.D(2)).Total);
    }

    [Fact]
    public void User_supplied_lap_leader_data_resolves_provisional_state()
    {
        var sim = new SeasonSim(RulesPresets.Cup2012Chase, drivers: 10);
        sim.Race(1, lapsLedKnown: false, tweak: (d, e) => e with { LedLapOverride = d is 1 or 4, MostLapsLedOverride = d == 4 });
        var r = sim.Calc();
        Assert.Equal(43 + 3 + 1, r.Score(1, sim.D(1)).Total);
        Assert.Equal(40 + 1 + 1, r.Score(1, sim.D(4)).Total);
        Assert.Equal(42, r.Score(1, sim.D(2)).Total);
    }

    [Fact]
    public void Tied_most_laps_led_awards_every_tied_leader()
    {
        var sim = new SeasonSim(RulesPresets.Cup2016Elimination, drivers: 6);
        sim.Race(1, tweak: (d, e) => e with { LapsLed = d is 1 or 3 ? 100 : 0 });
        var r = sim.Calc();
        Assert.Equal(1, r.Score(1, sim.D(1)).MostLapsLedBonus);
        Assert.Equal(1, r.Score(1, sim.D(3)).MostLapsLedBonus);
    }

    [Fact]
    public void Ineligible_winner_keeps_finish_but_scores_nothing_and_does_not_promote_others()
    {
        var sim = new SeasonSim(RulesPresets.Nxs2012FullSeason, drivers: 10);
        sim.Update(1, p => p with { Eligibility = EligibilityStatus.Ineligible });
        sim.Race(1);
        var r = sim.Calc();
        var sheet = r.Races[0];
        Assert.Equal(sim.D(1), sheet.WinnerId);
        var cupGuy = r.Score(1, sim.D(1));
        Assert.Equal(0, cupGuy.Total);
        Assert.False(cupGuy.CountsAsChampionshipWin);
        Assert.Equal(42 + 1, r.Score(1, sim.D(2)).Total); // 2nd place points + led a lap; no win bonus
        Assert.Equal(0, r.Score(1, sim.D(2)).WinBonus);
        Assert.Equal(0, r.Score(1, sim.D(2)).MostLapsLedBonus); // most-laps leader was ineligible; bonus not transferred
        var row = r.Row(sim.D(1));
        Assert.False(row.PointsEligible);
        Assert.Equal(ChaseStatus.NotEligible, row.ChaseStatus);
        Assert.Equal(sim.D(2), r.Current.Rows[0].DriverId);
    }

    [Fact]
    public void Disqualified_winner_moves_to_rear_and_next_finisher_is_credited()
    {
        var sim = new SeasonSim(RulesPresets.Cup2016Elimination, drivers: 10);
        sim.Race(1, tweak: (d, e) => d == 1 ? e with { Disqualified = true } : e);
        var r = sim.Calc();
        var dq = r.Score(1, sim.D(1));
        Assert.Equal(0, dq.Total);
        Assert.Equal(10, dq.OfficialPosition);
        Assert.False(dq.CountsAsChampionshipWin);
        var newWinner = r.Score(1, sim.D(2));
        Assert.True(newWinner.IsRaceWinner);
        Assert.True(newWinner.CountsAsChampionshipWin);
        Assert.Equal(40 + 3 + 1 + 1, newWinner.Total); // most laps led among non-DQ (50)
    }

    [Fact]
    public void Penalties_and_manual_bonuses_are_applied_and_audited()
    {
        var sim = new SeasonSim(RulesPresets.Cup2026Chase, drivers: 10);
        sim.Races(1, 3);
        sim.Penalties.Add(new PenaltyInput { DriverId = sim.D(3), RaceIndex = 2, PointsDeducted = 25, Reason = "Technical infraction" });
        sim.Bonuses.Add(new ManualBonusInput { DriverId = sim.D(4), RaceIndex = 3, Points = 5, Reason = "Appeal" });
        var r = sim.Calc();
        Assert.Equal(3 * 34 - 25, r.Row(sim.D(3)).Points);
        Assert.Equal(3 * 33 + 5, r.Row(sim.D(4)).Points);
        Assert.Contains(r.Audit, a => a.Text.Contains("Technical infraction"));
    }

    [Fact]
    public void Car_numbers_are_text()
    {
        var sim = new SeasonSim(RulesPresets.Truck2016Elimination, drivers: 4);
        sim.Race(1, tweak: (d, e) => e with { CarNumber = d switch { 1 => "00", 2 => "01", 3 => "07", _ => "08" } });
        var r = sim.Calc();
        Assert.Equal(["00", "01", "07", "08"], r.Races[0].Scores.Select(s => s.CarNumber));
    }
}
