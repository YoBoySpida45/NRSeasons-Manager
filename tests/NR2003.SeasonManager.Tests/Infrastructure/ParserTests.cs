using System.Text;
using NR2003.SeasonManager.Infrastructure.Import;
using NR2003.SeasonManager.Tests.Support;

namespace NR2003.SeasonManager.Tests.Infrastructure;

public class ParserTests
{
    private static ParsedExport ParseFixture(string name) =>
        Nr2003ResultsParser.Parse(ImportService.DecodeHtml(File.ReadAllBytes(TestEnv.Fixture("Parser", name))), name);

    [Theory]
    [InlineData("Sprint Cup Series - Race 12", "cup")]
    [InlineData("Phoenix 200", null)]
    [InlineData("Xfinity Series at Phoenix", "nxs")]
    [InlineData("Camping World Truck Series", "truck")]
    public void SeriesHintComesFromTitleNotDriverNames(string title, string? expected)
    {
        // Kyle Busch / Kurt Busch in the results must never make a Cup export look like a Busch Series export.
        var rows = string.Join("", Enumerable.Range(1, 5).Select(i =>
            $"<tr><td>{i}</td><td>{i + 10}</td><td>{(i == 1 ? "Kyle Busch" : i == 2 ? "Kurt Busch" : "Driver " + i)}</td><td>200</td><td>{(i == 1 ? 50 : 0)}</td><td>Running</td></tr>"));
        var html = $"<html><head><title>{title}</title></head><body><h1>{title}</h1><table><tr><td>POS</td><td>#</td><td>DRIVER</td><td>LAPS</td><td>LED</td><td>STATUS</td></tr>{rows}</table></body></html>";
        var p = Nr2003ResultsParser.Parse(html, "x.html");
        Assert.True(p.Success);
        Assert.Equal(expected, p.SeriesHint);
    }

    [Fact]
    public void Messy_whitespace_entities_and_leading_zero_numbers()
    {
        var p = ParseFixture("messy_whitespace_entities.html");
        Assert.True(p.Success, string.Join("; ", p.Errors.Select(e => e.Message)));
        Assert.Equal(6, p.Rows.Count); // repeated header row skipped
        Assert.Equal("00", p.Rows[0].CarNumber);
        Assert.Equal("01", p.Rows[1].CarNumber); // '#' stripped, leading zero kept
        Assert.Equal("07", p.Rows[2].CarNumber);
        Assert.Equal("08", p.Rows[4].CarNumber);
        Assert.Equal("Jean-Pierre O'Brien", p.Rows[0].DriverName); // nbsp + runs of spaces collapsed, &#39; decoded
        Assert.Equal("Smith & Sons Driver", p.Rows[2].DriverName);
        Assert.Equal(212, p.Rows[0].LapsLed);
        Assert.True(p.HasLapsLed);
        Assert.Equal("Engine", p.Rows[5].Status);
    }

    [Fact]
    public void Truncated_row_is_reported_not_invented()
    {
        var p = ParseFixture("truncated_rows.html");
        var row = p.Rows.Single(r => r.CarNumber == "88");
        Assert.True(row.Truncated);
        Assert.Null(row.Laps);
        Assert.Null(row.LapsLed);
        Assert.Contains(p.Issues, i => i.Row == row.RowNumber);
    }

    [Theory]
    [InlineData("qualifying_only.html", "qualifying")]
    [InlineData("standings_page.html", "standings")]
    public void Wrong_session_files_are_rejected_with_a_clear_message(string file, string word)
    {
        var p = ParseFixture(file);
        Assert.False(p.Success);
        var msg = string.Join(" ", p.Errors.Select(e => e.Message)).ToLowerInvariant();
        Assert.Contains(word, msg);
        Assert.Contains("race", msg);
        Assert.Empty(p.Rows);
    }

    [Fact]
    public void Duplicate_finishing_positions_are_an_error()
    {
        var p = ParseFixture("duplicate_positions.html");
        Assert.Contains(p.Errors, e => e.Message.Contains("position", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Latin1_export_is_decoded()
    {
        var p = ParseFixture("latin1_names.html");
        Assert.True(p.Success);
        Assert.Equal("José Martínez", p.Rows[0].DriverName);
    }

    [Fact]
    public void Non_html_and_empty_files_fail_safely()
    {
        Assert.False(Nr2003ResultsParser.Parse("", "x.html").Success);
        var p = Nr2003ResultsParser.Parse("just some text, no tables", "x.html");
        Assert.False(p.Success);
        Assert.Contains("Unsupported format", p.Errors.First().Message);
    }

    [Theory]
    [InlineData(SyntheticLayout.Classic, true)]
    [InlineData(SyntheticLayout.Compact, true)]
    [InlineData(SyntheticLayout.NoLapsLed, false)]
    public void Synthetic_layouts_round_trip(SyntheticLayout layout, bool hasLed)
    {
        var field = Enumerable.Range(1, 30).Select(i => new SyntheticDriver($"Driver {i}", i == 1 ? "00" : i == 2 ? "07" : i.ToString(), 50 - i)).ToList();
        var race = SyntheticExportWriter.Simulate(field, "Test 400", "Test Speedway", 200, 7);
        var html = SyntheticExportWriter.ToHtml(race, layout);
        Assert.Contains("SYNTHETIC", html);
        var p = Nr2003ResultsParser.Parse(html, "t.html");
        Assert.True(p.Success, string.Join("; ", p.Errors.Select(e => e.Message)));
        Assert.Equal(SessionKind.Race, p.Session);
        Assert.Equal(30, p.Rows.Count);
        Assert.Equal(hasLed, p.HasLapsLed);
        Assert.Equal(race.Finishers.Select(f => f.Driver.CarNumber), p.Rows.Select(r => r.CarNumber));
        Assert.Equal(Enumerable.Range(1, 30), p.Rows.Select(r => r.Position!.Value));
        if (hasLed) Assert.Equal(race.Finishers.Sum(f => f.LapsLed), p.Rows.Sum(r => r.LapsLed ?? 0));
    }

    [Fact]
    public void Sha256_is_stable_and_decoding_handles_bom()
    {
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("<html>é</html>")).ToArray();
        Assert.Equal(ImportService.Sha256Hex(bytes), ImportService.Sha256Hex(bytes.ToArray()));
        Assert.Equal("<html>é</html>", ImportService.DecodeHtml(bytes));
    }
}

public class NumberArtTests
{
    [Theory]
    [InlineData("00")]
    [InlineData("07")]
    [InlineData("48")]
    [InlineData("1")]
    [InlineData("777")]
    public void Png_is_transparent_rgba_with_visible_numerals(string number)
    {
        foreach (var style in Enum.GetValues<NR2003.SeasonManager.Infrastructure.Imaging.NumberStyle>())
        {
            var png = NR2003.SeasonManager.Infrastructure.Imaging.NumberLogoRenderer.RenderPng(new(number, style, SkiaSharp.SKColors.OrangeRed, SkiaSharp.SKColors.White));
            Assert.Equal([0x89, 0x50, 0x4E, 0x47], png[..4]);
            using var bmp = SkiaSharp.SKBitmap.Decode(png);
            Assert.Equal(256, bmp.Width);
            Assert.Equal(160, bmp.Height);
            Assert.NotEqual(SkiaSharp.SKAlphaType.Opaque, bmp.AlphaType);
            Assert.Equal(0, bmp.GetPixel(0, 0).Alpha);
            Assert.Equal(0, bmp.GetPixel(255, 159).Alpha);
            var opaque = 0;
            for (var y = 0; y < bmp.Height; y += 2) for (var x = 0; x < bmp.Width; x += 2) if (bmp.GetPixel(x, y).Alpha > 200) opaque++;
            Assert.True(opaque > 400, $"{number}/{style}: only {opaque} opaque samples");
        }
    }

    [Fact]
    public void Rendering_is_deterministic_and_user_art_wins()
    {
        var a = NR2003.SeasonManager.Infrastructure.Imaging.NumberLogoRenderer.RenderPng(new("24", default, SkiaSharp.SKColors.Blue, SkiaSharp.SKColors.White));
        var b = NR2003.SeasonManager.Infrastructure.Imaging.NumberLogoRenderer.RenderPng(new("24", default, SkiaSharp.SKColors.Blue, SkiaSharp.SKColors.White));
        Assert.Equal(a, b);

        var root = Path.Combine(Path.GetTempPath(), "nr2003sm-art", Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new NR2003.SeasonManager.Infrastructure.Imaging.NumberLogoService(Path.Combine(root, "cache"), Path.Combine(root, "user"));
            var req = new NR2003.SeasonManager.Infrastructure.Imaging.NumberLogoRequest(NR2003.SeasonManager.Core.Domain.SeriesId.Cup, 2016, "Jimmie Johnson", "48");
            var gen = svc.Get(req);
            Assert.False(gen.IsUserSupplied);
            Assert.EndsWith(Path.Combine("cup", "2016", "jimmie-johnson", "48.png"), gen.Path);
            var mine = Path.Combine(root, "mine.png");
            File.WriteAllBytes(mine, a);
            svc.InstallUserArt(req, mine);
            Assert.True(svc.Get(req).IsUserSupplied);
            svc.RemoveUserArt(req);
            Assert.False(svc.Get(req).IsUserSupplied);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
