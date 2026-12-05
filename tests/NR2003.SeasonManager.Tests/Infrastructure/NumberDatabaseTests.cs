using NR2003.SeasonManager.Core.Domain;
using NR2003.SeasonManager.Infrastructure.Catalog;
using NR2003.SeasonManager.Infrastructure.Imaging;

namespace NR2003.SeasonManager.Tests.Infrastructure;

public class NumberDatabaseTests
{
    private static DriverCatalog Catalog => DriverCatalog.LoadEmbedded();

    [Fact]
    public void EmbeddedDatabaseLoadsCompletely()
    {
        var db = Catalog.Numbers;
        Assert.Equal(5669, db.Rows.Count(r => !r.IsCandidate)); // 5,667 CSV rows; the two "8/33" rows count once per number
        Assert.Equal(720, db.Fonts.Count(f => !f.FromArtworkCsv)); // 719 CSV fonts, "8/33" split in two
        Assert.Equal(11, db.Fonts.Count(f => f.HasCutout));
        // the number-artwork CSV: 244 designs, new fonts for cars the fonts CSV lacks, candidates only for empty seasons
        Assert.Equal(244, db.Designs.Count);
        Assert.InRange(db.Fonts.Count(f => f.FromArtworkCsv), 20, 30);
        Assert.InRange(db.Rows.Count(r => r.IsCandidate), 20, 30);
        Assert.All(db.Rows.Where(r => r.IsCandidate), c => Assert.DoesNotContain(db.ForNumber(c.Series, c.Year, c.CarNumber), r => !r.IsCandidate));
        Assert.Contains(db.Fonts, f => f.FromArtworkCsv && f.Series == SeriesId.Truck && f.CarNumber == "75");
        Assert.Equal(2006, db.FirstYear);
        Assert.Equal(2026, db.LastYear);
        Assert.All(db.Rows, r => Assert.NotNull(db.Font(r.FontId)));
        Assert.All(Enum.GetValues<SeriesId>(), s => Assert.All(Enumerable.Range(2006, 21), y => Assert.NotEmpty(db.Season(s, y))));
        // "O'Reilly" is the CSV's label for every NXS season; numbers keep leading zeros
        Assert.Contains(db.Season(SeriesId.Nxs, 2008), r => r.DriverName.Length > 0);
        Assert.Contains(db.Fonts, f => f.CarNumber == "00");
    }

    [Fact]
    public void RealArtIsShippedForEveryListedImage()
    {
        var db = Catalog.Numbers;
        Assert.True(db.Artworks.Count > 1400, $"{db.Artworks.Count} images");
        Assert.All(Enum.GetValues<SeriesId>(), s => Assert.Contains(db.Artworks, a => a.Series == s));
        Assert.All(db.Artworks, a => Assert.NotNull(NumberLogoService.EmbeddedArt(a.ArtId)));
        Assert.All(db.Artworks.Where(a => a.Source == "asphaltarchives"), a => Assert.NotEmpty(a.Seasons));
        using var bmp = SkiaSharp.SKBitmap.Decode(NumberLogoService.EmbeddedArt(db.Artworks[0].ArtId));
        Assert.Equal(0, bmp.GetPixel(0, 0).Alpha); // trimmed transparent PNG
    }

    [Fact]
    public void EveryCarSeasonHasRealArt()
    {
        var root = Path.Combine(Path.GetTempPath(), "nr2003sm-cover", Guid.NewGuid().ToString("N"));
        try
        {
            var db = Catalog.Numbers;
            var svc = new NumberLogoService(Path.Combine(root, "cache"), Path.Combine(root, "user"), null, db);
            var cars = Enum.GetValues<SeriesId>().SelectMany(s => Enumerable.Range(2006, 21).SelectMany(y => db.Season(s, y).GroupBy(r => r.CarNumber).Select(g => g.First()))).ToList();
            var generated = cars.Where(r => !svc.Get(new(r.Series, r.Year, r.DriverName, r.CarNumber, r.Team, r.DriverKey)).IsRealArt).ToList();
            Assert.True(generated.Count <= cars.Count / 100, $"{generated.Count} of {cars.Count} car-seasons have no real art: " + string.Join(", ", generated.Take(10).Select(r => $"{r.Series} {r.Year} #{r.CarNumber}")));
            // without borrowing, only the car's own (or its team's) art is used
            svc.BorrowArt = false;
            Assert.All(cars.Take(300), r => Assert.NotEqual(NumberArtKind.BorrowedArt, svc.Get(new(r.Series, r.Year, r.DriverName, r.CarNumber, r.Team, r.DriverKey)).Kind));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void SharedEntryNumbersAreSplitNotConcatenated()
    {
        // the driver-seasons CSV lists RCR's 2026 Cup cars as "8/33": that is #8 and #33, never car "833"
        var db = Catalog.Numbers;
        Assert.Empty(db.Season(SeriesId.Cup, 2026).Where(r => r.CarNumber == "833"));
        Assert.Contains(db.Season(SeriesId.Cup, 2026), r => r.CarNumber == "8" && r.DriverName == "Kyle Busch");
        Assert.Contains(db.Season(SeriesId.Cup, 2026), r => r.CarNumber == "33" && r.DriverName == "Austin Hill");
        var f8 = db.Font(db.Season(SeriesId.Cup, 2026).First(r => r.CarNumber == "8" && r.DriverName == "Kyle Busch").FontId)!;
        Assert.Equal("8", f8.CarNumber);
        Assert.Equal(SeasonCheckStatus(Catalog.Check(SeriesId.Cup, 2026, "Kyle Busch", "8")), "Match");
    }

    private static string SeasonCheckStatus(PairingCheck c) => c.Status.ToString();

    [Theory]
    [InlineData("CUP-8-DEI-2006", "2006–2007")]   // Dale Jr.; notes: fits 2006–2007
    [InlineData("CUP-19-PERLMC-2006", "2006")]    // notes name Jeremy Mayfield before Elliott Sadler
    [InlineData("CUP-17-RFRR-2006", "2006–2012")] // Kenseth era only
    [InlineData("CUP-20-JGR-2006", "2006–2008")]  // Tony Stewart
    [InlineData("CUP-45-PERLMC-2006", "2006–2007")] // "Nextel era, so 2006–2007"
    [InlineData("CUP-88-HM-2008", "2008–2017")]
    public void CutoutsOnlyCoverTheEraTheyFit(string fontId, string years)
    {
        var f = Catalog.Numbers.Font(fontId)!;
        Assert.True(f.HasCutout);
        Assert.Equal(years, f.CutoutYearsText);
    }

    [Fact]
    public void NumberDatabaseIsThePrimaryCatalogSource()
    {
        var c = Catalog;
        var jj = c.Season(SeriesId.Cup, 2010).Single(a => a.DriverKey == c.KeyFor("Jimmie Johnson") && a.CarNumber == "48");
        Assert.StartsWith("number_db", jj.Source);
        Assert.Equal("main", jj.Role);
        Assert.Contains(jj.Teams, t => t.Contains("Hendrick", StringComparison.Ordinal));
        Assert.Equal("CUP-48-HM-2006", jj.FontId);
        Assert.True(jj.Races > 30); // race-level data merged in
        // 2006 comes only from the number database
        Assert.NotEmpty(c.Season(SeriesId.Cup, 2006));
        Assert.All(c.Season(SeriesId.Cup, 2006), a => Assert.True(a.InNumberDatabase || a.Source == "seed"));
        // other spellings in race data merge into the number-database driver
        Assert.Equal(c.KeyFor("John Jackson"), c.KeyFor("Johnny Jackson"));
        Assert.DoesNotContain(c.Season(SeriesId.Nxs, 2016), a => a.DriverName == "Johnny Jackson");
    }

    [Fact]
    public void PairingMatchesTheDriversOwnNumber()
    {
        var check = Catalog.Check(SeriesId.Cup, 2010, "Jimmie Johnson", "48", "Hendrick Motorsports");
        Assert.Equal(PairingStatus.Match, check.Status);
        Assert.False(check.NeedsAttention);
        Assert.Equal("CUP-48-HM-2006", check.MatchedRow!.FontId);
    }

    [Fact]
    public void PairingWithoutTeamTrustsTheDriverName()
    {
        var check = Catalog.Check(SeriesId.Cup, 2010, "Jimmie Johnson", "24");
        Assert.Equal(PairingStatus.Mismatch, check.Status);
        Assert.True(check.NeedsAttention);
        Assert.Equal(PairingKind.DriversNumber, check.Best!.Kind);
        Assert.Equal("48", check.Best.CarNumber);
        Assert.Contains(check.Suggestions, s => s.Kind == PairingKind.NumbersDriver && s.DriverName == "Jeff Gordon" && s.CarNumber == "24");
    }

    [Fact]
    public void PairingFollowsTheTeam()
    {
        // Kyle Busch drove the #18 for Joe Gibbs Racing in 2010; a #48 Hendrick car is Jimmie Johnson's.
        var check = Catalog.Check(SeriesId.Cup, 2010, "Kyle Busch", "48", "Hendrick Motorsports");
        Assert.Equal(PairingStatus.Mismatch, check.Status);
        Assert.Equal(PairingKind.NumbersDriver, check.Best!.Kind);
        Assert.Equal("Jimmie Johnson", check.Best.DriverName);
        Assert.True(check.Best.TeamMatches);
        var byDriver = Catalog.Check(SeriesId.Cup, 2010, "Kyle Busch", "48", "Joe Gibbs Racing");
        Assert.Equal(PairingKind.DriversNumber, byDriver.Best!.Kind);
        Assert.Equal("18", byDriver.Best.CarNumber);
    }

    [Fact]
    public void PairingForUnlistedDriversAndNumbers()
    {
        var unknownDriver = Catalog.Check(SeriesId.Cup, 2010, "Fictional Racer", "48");
        Assert.Equal(PairingStatus.DriverNotListed, unknownDriver.Status);
        Assert.Equal("Jimmie Johnson", unknownDriver.Best!.DriverName);
        var nothing = Catalog.Check(SeriesId.Cup, 2010, "Fictional Racer", "987");
        Assert.Equal(PairingStatus.NotInDatabase, nothing.Status);
        Assert.Empty(nothing.Suggestions);
    }

    [Fact]
    public void SelfTestQuickAssignDemoConflicts()
    {
        // the two conflicts the Windows self-test injects into the 2016 Cup sample
        var kenseth = Catalog.Check(SeriesId.Cup, 2016, "Matt Kenseth", "17", "Joe Gibbs Racing");
        Assert.Equal(PairingStatus.Mismatch, kenseth.Status);
        Assert.Equal((PairingKind.DriversNumber, "20"), (kenseth.Best!.Kind, kenseth.Best.CarNumber));
        var unknown = Catalog.Check(SeriesId.Cup, 2016, "Pat Example", "48");
        Assert.Equal(PairingStatus.DriverNotListed, unknown.Status);
        Assert.Equal((PairingKind.NumbersDriver, "Jimmie Johnson"), (unknown.Best!.Kind, unknown.Best.DriverName));
    }

    [Fact]
    public void TeamNamesMatchLoosely()
    {
        Assert.True(NumberDatabase.SameTeam("Hendrick Motorsports", "Hendrick"));
        Assert.True(NumberDatabase.SameTeam("Roush Fenway Racing", "Roush Fenway / RFK Racing"));
        Assert.True(NumberDatabase.SameTeam("JOE GIBBS RACING", "Joe Gibbs Racing"));
        Assert.False(NumberDatabase.SameTeam("Hendrick Motorsports", "Joe Gibbs Racing"));
        Assert.False(NumberDatabase.SameTeam("", "Racing"));
    }

    [Fact]
    public void NumberArtComesFromTheCarsNumberFont()
    {
        var root = Path.Combine(Path.GetTempPath(), "nr2003sm-fonts", Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new NumberLogoService(Path.Combine(root, "cache"), Path.Combine(root, "user"), null, Catalog.Numbers);
            var key = Catalog.KeyFor("Jimmie Johnson");
            // Cup: the archive's image of the #48 for that exact season
            var jj = svc.Get(new(SeriesId.Cup, 2010, "Jimmie Johnson", "48", "Hendrick Motorsports", key));
            Assert.Equal(NumberArtKind.SeasonArt, jj.Kind);
            Assert.Equal("CUP-48-HM-2006", jj.FontId);
            Assert.Contains(2010, jj.Art!.Seasons);
            Assert.True(File.Exists(jj.Path));
            // a relief driver in the same car shares the car's art
            var relief = Catalog.Numbers.ForNumber(SeriesId.Cup, 2006, "17").FirstOrDefault(r => !r.IsMain);
            if (relief is not null)
                Assert.Equal(svc.Get(new(SeriesId.Cup, 2006, "Matt Kenseth", "17", "Roush Fenway Racing", Catalog.KeyFor("Matt Kenseth"))).Path,
                             svc.Get(new(SeriesId.Cup, 2006, relief.DriverName, "17", relief.Team, relief.DriverKey)).Path);
            // later seasons of the same font get that season's image, not the Kenseth-era one
            var buescher = svc.Get(new(SeriesId.Cup, 2022, "Chris Buescher", "17", "RFK Racing", Catalog.KeyFor("Chris Buescher")));
            Assert.Equal(NumberArtKind.SeasonArt, buescher.Kind);
            Assert.Equal("CUP-17-RFRR-2006", buescher.FontId);
            Assert.NotEqual(jj.Path, buescher.Path);
            // Truck / O'Reilly: the team's number set
            var truck = Catalog.Numbers.Season(SeriesId.Truck, 2018).First(r => r.IsMain && svc.Get(new(SeriesId.Truck, 2018, r.DriverName, r.CarNumber, r.Team, r.DriverKey)).Kind == NumberArtKind.TeamArt);
            Assert.True(NumberDatabase.SameTeam(svc.Get(new(SeriesId.Truck, 2018, truck.DriverName, truck.CarNumber, truck.Team, truck.DriverKey)).Art!.Team, truck.Team)
                        || NumberDatabase.TeamMatches(svc.Get(new(SeriesId.Truck, 2018, truck.DriverName, truck.CarNumber, truck.Team, truck.DriverKey)).Art!.Team, Catalog.Numbers.Font(truck.FontId)!));
            // the fonts CSV cutout is used in the seasons it fits when no archive image exists for that season
            var nxs21 = svc.Get(new(SeriesId.Nxs, 2006, "Kevin Harvick", "21", "Richard Childress Racing", Catalog.KeyFor("Kevin Harvick")));
            Assert.Equal(NumberArtKind.Cutout, nxs21.Kind);
            // unknown cars with no image of the number anywhere fall back to per-driver generated art
            Assert.Equal(NumberArtKind.GeneratedDriver, svc.Get(new(SeriesId.Cup, 2010, "Fictional Racer", "987")).Kind);
            // the user's font art covers every driver of that car
            var png = Path.Combine(root, "mine.png");
            File.WriteAllBytes(png, NumberLogoRenderer.RenderPng(new("17", NumberStyle.Speed, SkiaSharp.SKColors.Red, SkiaSharp.SKColors.White)));
            svc.InstallFontArt("CUP-17-RFRR-2006", png);
            Assert.Equal(NumberArtKind.UserFont, svc.Get(new(SeriesId.Cup, 2022, "Chris Buescher", "17", "RFK Racing", Catalog.KeyFor("Chris Buescher"))).Kind);
            Assert.Equal(NumberArtKind.UserFont, svc.Get(new(SeriesId.Cup, 2010, "Matt Kenseth", "17", "Roush Fenway Racing", Catalog.KeyFor("Matt Kenseth"))).Kind);
            svc.RemoveFontArt("CUP-17-RFRR-2006");
            Assert.Equal(NumberArtKind.SeasonArt, svc.Get(new(SeriesId.Cup, 2010, "Matt Kenseth", "17", "Roush Fenway Racing", Catalog.KeyFor("Matt Kenseth"))).Kind);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void FontExportWritesOneTransparentPngPerFont()
    {
        var root = Path.Combine(Path.GetTempPath(), "nr2003sm-fontexport", Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new NumberLogoService(Path.Combine(root, "cache"), Path.Combine(root, "user"), null, Catalog.Numbers);
            var fonts = Catalog.Numbers.Fonts.Take(25).Append(Catalog.Numbers.Font("CUP-48-HM-2006")!).ToList();
            Assert.Equal(fonts.Count, svc.ExportFonts(fonts, Path.Combine(root, "out"), NumberStyle.Classic));
            Assert.Equal(NumberLogoService.EmbeddedCutout("CUP-48-HM-2006"), File.ReadAllBytes(Path.Combine(root, "out", "CUP-48-HM-2006.png")));
            using var bmp = SkiaSharp.SKBitmap.Decode(Path.Combine(root, "out", fonts[0].FontId + ".png"));
            Assert.Equal(0, bmp.GetPixel(0, 0).Alpha); // transparent background
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
