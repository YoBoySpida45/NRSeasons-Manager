using NR2003.SeasonManager.Core.Domain;
using NR2003.SeasonManager.Core.Rules;

namespace NR2003.SeasonManager.Tests.Rules;

public class PresetTests
{
    [Fact]
    public void Nine_distinct_locked_presets_exist()
    {
        var all = RulesPresets.All();
        Assert.Equal(9, all.Count);
        Assert.Equal(9, all.Select(p => p.Id).Distinct().Count());
        Assert.All(all, p => Assert.True(p.IsLocked));
        Assert.All(all, p => Assert.False(p.IsCustom));
        Assert.Equal(
            ["cup_2026_chase", "nxs_2026_chase", "truck_2026_chase", "cup_2016_elimination", "nxs_2016_elimination", "truck_2016_elimination", "cup_2012_chase", "nxs_2012_fullseason", "truck_2012_fullseason"],
            all.Select(p => p.Id));
    }

    [Theory]
    [MemberData(nameof(PresetIds))]
    public void Each_preset_validates_serializes_and_hashes_stably(string id)
    {
        var p = RulesPresets.Get(id);
        Assert.DoesNotContain(RulesetValidator.Validate(p), i => i.IsError);
        var json = p.ToJson();
        var back = RulesetDefinition.FromJson(json);
        Assert.Equal(p.ComputeHash(), back.ComputeHash());
        Assert.Equal(p.ComputeHash(), RulesPresets.Get(id).ComputeHash());
        Assert.Equal(64, p.ComputeHash().Length);
    }

    public static TheoryData<string> PresetIds()
    {
        var d = new TheoryData<string>();
        foreach (var id in RulesPresets.AllIds) d.Add(id);
        return d;
    }

    [Fact]
    public void Presets_have_distinct_hashes()
    {
        Assert.Equal(9, RulesPresets.All().Select(p => p.ComputeHash()).Distinct().Count());
    }

    [Theory]
    [InlineData("cup_2026_chase", SeriesId.Cup, 36, 26, 10, 16)]
    [InlineData("nxs_2026_chase", SeriesId.Nxs, 33, 24, 9, 12)]
    [InlineData("truck_2026_chase", SeriesId.Truck, 25, 18, 7, 10)]
    [InlineData("cup_2016_elimination", SeriesId.Cup, 36, 26, 10, 16)]
    [InlineData("nxs_2016_elimination", SeriesId.Nxs, 33, 26, 7, 12)]
    [InlineData("truck_2016_elimination", SeriesId.Truck, 23, 16, 7, 8)]
    [InlineData("cup_2012_chase", SeriesId.Cup, 36, 26, 10, 12)]
    public void Postseason_structure_matches_history(string id, SeriesId series, int races, int regular, int post, int field)
    {
        var p = RulesPresets.Get(id);
        Assert.Equal(series, p.Series);
        Assert.Equal(races, p.StandardRaceCount);
        var f = RulesetValidator.FormatFor(p, races);
        Assert.Equal(regular, f.RegularSeasonRaces);
        Assert.Equal(post, f.PostseasonRaces);
        Assert.Equal(field, p.Postseason!.FieldSize);
    }

    [Theory]
    [InlineData("nxs_2012_fullseason", 33)]
    [InlineData("truck_2012_fullseason", 22)]
    public void Twenty_twelve_lower_series_have_no_chase(string id, int races)
    {
        var p = RulesPresets.Get(id);
        Assert.False(p.HasPostseason);
        Assert.Null(p.Postseason);
        Assert.Equal(MechanismFamily.FullSeasonClassic2012, p.Mechanism);
        Assert.Equal(races, p.StandardRaceCount);
    }

    [Fact]
    public void Elimination_layouts_are_series_specific()
    {
        var cup = RulesPresets.Get(RulesPresets.Cup2016Elimination).Postseason!.Rounds;
        var nxs = RulesPresets.Get(RulesPresets.Nxs2016Elimination).Postseason!.Rounds;
        var truck = RulesPresets.Get(RulesPresets.Truck2016Elimination).Postseason!.Rounds;
        Assert.Equal([16, 12, 8, 4], cup.Select(r => r.Drivers));
        Assert.Equal([3, 3, 3, 1], cup.Select(r => r.RaceCount));
        Assert.Equal([2000, 3000, 4000, 5000], cup.Select(r => r.ResetPoints));
        Assert.Equal([12, 8, 4], nxs.Select(r => r.Drivers));
        Assert.Equal([3, 3, 1], nxs.Select(r => r.RaceCount));
        Assert.Equal([2000, 3000, 4000], nxs.Select(r => r.ResetPoints));
        Assert.Equal([8, 6, 4], truck.Select(r => r.Drivers));
        Assert.Equal([3, 3, 1], truck.Select(r => r.RaceCount));
        Assert.Equal([2000, 3000, 4000], truck.Select(r => r.ResetPoints));
        Assert.Equal(["Round of 12", "Round of 8", "Championship 4"], nxs.Select(r => r.Name));
        Assert.Equal(["Round of 8", "Round of 6", "Championship 4"], truck.Select(r => r.Name));
        // A 2016 NXS season has no Cup-style third elimination round.
        Assert.Equal(3, nxs.Count);
    }

    [Fact]
    public void Truck_2026_never_takes_a_cup_ten_race_chase()
    {
        var t = RulesPresets.Get(RulesPresets.Truck2026Chase);
        Assert.Equal(7, t.Postseason!.RaceCount);
        Assert.Equal(10, t.Postseason.FieldSize);
        Assert.NotEqual(RulesPresets.Get(RulesPresets.Cup2026Chase).Postseason!.RaceCount, t.Postseason.RaceCount);
    }

    [Fact]
    public void Seed_table_2026_arithmetic()
    {
        var t = RulesPresets.SeedTable2026(16);
        Assert.Equal(2100, t[0]);
        Assert.Equal(2075, t[1]);
        Assert.Equal(2065, t[2]);
        Assert.Equal(2060, t[3]);
        Assert.Equal(2055, t[4]);
        Assert.Equal(2020, t[11]); // seed #12 = 2020, not 2040
        Assert.Equal(2030, t[9]);  // seed #10
        Assert.Equal(2000, t[15]); // seed #16
        Assert.Equal(2020, RulesPresets.Get(RulesPresets.Nxs2026Chase).Postseason!.Reset.SeedTable[^1]);
        Assert.Equal(2030, RulesPresets.Get(RulesPresets.Truck2026Chase).Postseason!.Reset.SeedTable[^1]);
        Assert.Equal(2000, RulesPresets.Get(RulesPresets.Cup2026Chase).Postseason!.Reset.SeedTable[^1]);
    }

    [Fact]
    public void Clone_to_custom_never_mutates_the_preset()
    {
        var preset = RulesPresets.Get(RulesPresets.Cup2016Elimination);
        var hash = preset.ComputeHash();
        var custom = preset.CloneAsCustom("My league");
        custom = custom with { FinishPoints = custom.FinishPoints with { WinnerPoints = 99 }, Postseason = custom.Postseason! with { FieldSize = 20 } };
        Assert.True(custom.IsCustom);
        Assert.False(custom.IsLocked);
        Assert.NotEqual(preset.Id, custom.Id);
        Assert.Equal(preset.Id, custom.DerivedFromId);
        Assert.Equal(hash, preset.ComputeHash());
        Assert.Equal(hash, RulesPresets.Get(RulesPresets.Cup2016Elimination).ComputeHash());
        Assert.Equal(40, RulesPresets.Get(RulesPresets.Cup2016Elimination).FinishPoints.WinnerPoints);
        Assert.Contains("Not an authentic historical format", custom.Explanation);
    }

    [Fact]
    public void Validation_rejects_impossible_formats()
    {
        var cup = RulesPresets.Get(RulesPresets.Cup2016Elimination);
        Assert.Contains(RulesetValidator.Validate(cup, 8), i => i.Code == "post.fit" && i.IsError);
        Assert.Contains(RulesetValidator.Validate(cup, 30), i => i.Code == "calendar.nonstandard" && !i.IsError);

        var broken = cup.CloneAsCustom("bad") with
        {
            Postseason = cup.Postseason! with { Rounds = [new() { Name = "A", RaceCount = 5, Drivers = 16, ResetPoints = 2000 }, new() { Name = "B", RaceCount = 1, Drivers = 18, ResetPoints = 3000 }] },
        };
        var issues = RulesetValidator.Validate(broken);
        Assert.Contains(issues, i => i.Code == "rounds.sum");
        Assert.Contains(issues, i => i.Code == "rounds.shrink");

        var wild = RulesPresets.Get(RulesPresets.Cup2012Chase).CloneAsCustom("w");
        wild = wild with { Postseason = wild.Postseason! with { WildcardCount = 5 } };
        Assert.Contains(RulesetValidator.Validate(wild), i => i.Code == "post.wildcards");
    }

    [Theory]
    [InlineData(SeriesId.Nxs, 2007, "NASCAR Busch Series")]
    [InlineData(SeriesId.Nxs, 2012, "NASCAR Nationwide Series")]
    [InlineData(SeriesId.Nxs, 2016, "NASCAR Xfinity Series")]
    [InlineData(SeriesId.Nxs, 2026, "NASCAR O'Reilly Auto Parts Series")]
    [InlineData(SeriesId.Cup, 2012, "NASCAR Sprint Cup Series")]
    [InlineData(SeriesId.Cup, 2007, "NASCAR Nextel Cup Series")]
    [InlineData(SeriesId.Truck, 2012, "NASCAR Camping World Truck Series")]
    [InlineData(SeriesId.Truck, 2026, "NASCAR Craftsman Truck Series")]
    public void Series_branding_follows_the_year(SeriesId s, int year, string expected) =>
        Assert.Equal(expected, SeriesInfo.OfficialName(s, year));

    [Fact]
    public void Badges_read_like_the_spec()
    {
        Assert.Equal("CUP / 2016 SPRINT", SeriesInfo.Badge(SeriesId.Cup, 2016));
        Assert.Equal("NXS / 2026 O'REILLY", SeriesInfo.Badge(SeriesId.Nxs, 2026));
    }
}
