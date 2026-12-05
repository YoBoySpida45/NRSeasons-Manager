using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NR2003.SeasonManager.App.ViewModels;

namespace NR2003.SeasonManager.App.Services;

/// <summary>
/// Automated self-test used by CI and by <c>--smoke</c>/<c>--screenshots DIR</c>: seeds the three demo seasons
/// (synthetic results through the real import pipeline), opens every screen and both wizards, fails on any
/// screen error, and optionally writes PNG screenshots at 1366×768 and 1920×1080.
/// </summary>
public sealed class SelfTestRunner(MainWindow window, MainViewModel vm, string? screenshotDir, bool smoke)
{
    private readonly List<string> _failures = [];
    private readonly List<string> _shots = [];
    private readonly BindingErrorListener _bindings = new();
    private bool _bindingCanarySeen;

    /// <summary>Collects WPF data-binding path errors (a misspelt property shows as a blank, not a crash).</summary>
    private sealed class BindingErrorListener : System.Diagnostics.TraceListener
    {
        public readonly SortedSet<string> Errors = new(StringComparer.Ordinal);
        public int Messages;
        public override void Write(string? message) { }
        public override void WriteLine(string? message)
        {
            Interlocked.Increment(ref Messages);
            if (message is null || !message.Contains("BindingExpression path error", StringComparison.Ordinal)) return;
            // keep the property/type part; drop per-instance hash codes so duplicates collapse
            var text = System.Text.RegularExpressions.Regex.Replace(message, @"HashCode=\d+", "");
            lock (Errors) Errors.Add(text);
        }
    }

    public async Task<int> RunAsync()
    {
        window.Tag = "selftest";
        System.Diagnostics.PresentationTraceSources.Refresh();
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Listeners.Add(_bindings);
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Switch.Level = System.Diagnostics.SourceLevels.Warning;
        try
        {
            // Canary: a deliberately broken binding proves the listener really receives binding errors.
            var probe = new System.Windows.Controls.TextBlock { DataContext = new object() };
            probe.SetBinding(System.Windows.Controls.TextBlock.TextProperty, new System.Windows.Data.Binding("SelfTestCanaryMissingProperty"));
            await Settle();
            lock (_bindings.Errors)
            {
                var canary = _bindings.Errors.Where(e => e.Contains("SelfTestCanaryMissingProperty", StringComparison.Ordinal)).ToList();
                if (canary.Count == 0) _failures.Add("Binding-error listener did not observe the canary binding error; binding checks would be ineffective.");
                foreach (var c in canary) _bindings.Errors.Remove(c);
                _bindingCanarySeen = canary.Count > 0;
            }

            vm.Services.Demo.SeedStandardDemos();
            vm.Start();
            var sizes = screenshotDir is null ? new[] { (1366, 768) } : new[] { (1366, 768), (1920, 1080), (1084, 660) }; // last = smallest window (MinWidth 1100)
            foreach (var (w, h) in sizes)
            {
                if (screenshotDir is not null) await LayOutAt(w, h);
                var dir = screenshotDir is null ? null : Path.Combine(screenshotDir, $"{w}x{h}");
                if (dir is not null) Directory.CreateDirectory(dir);
                var n = 0;

                // every rail screen against the 2016 Cup demo (Round of 8)
                Select(0);
                foreach (var nav in vm.NavItems)
                {
                    vm.SelectedNav = nav;
                    await Settle();
                    await Shot(dir, $"{++n:D2}-{nav.Key}");
                }
                // championship screens for the other two demos
                Select(1);
                foreach (var key in new[] { "Dashboard", "Standings", "Chase", "Race" }) { vm.Navigate(key); await Settle(); await Shot(dir, $"{++n:D2}-{key}-2026-oreilly"); }
                Select(2);
                foreach (var key in new[] { "Dashboard", "Standings", "Chase" }) { vm.Navigate(key); await Settle(); await Shot(dir, $"{++n:D2}-{key}-2012-truck"); }

                // new-season wizard, every step
                vm.NewSeasonWizard();
                var wiz = (NewSeasonWizardViewModel)vm.CurrentPage!;
                for (var step = 0; step < NewSeasonWizardViewModel.StepNames.Length; step++)
                {
                    if (step == 3) wiz.LoadHistoricalRosterCommand.Execute(null);
                    wiz.Step = step;
                    await Settle();
                    await Shot(dir, $"{++n:D2}-NewSeason-step{step + 1}");
                }

                // import wizard with a synthetic sample, steps 1-7 (no commit, so the demo stays unchanged)
                Select(0);
                vm.Navigate("Import");
                var imp = (ImportViewModel)vm.CurrentPage!;
                imp.RestartCommand.Execute(null);
                await Settle();
                await Shot(dir, $"{++n:D2}-Import-step1");
                imp.SelectedSample = imp.Samples.FirstOrDefault(s => s.Name.Contains("cup_2016", StringComparison.Ordinal)) ?? imp.Samples.FirstOrDefault();
                imp.UseSampleCommand.Execute(null);
                for (var step = 1; step < 7; step++)
                {
                    await Settle();
                    await Shot(dir, $"{++n:D2}-Import-step{step + 1}");
                    if (!imp.CanGoNext) break;
                    imp.NextCommand.Execute(null);
                }
                await Settle();
                await Shot(dir, $"{++n:D2}-Import-preview");
                if (imp.Error is not null) _failures.Add("Import wizard: " + imp.Error);

                // quick assign on the import Drivers step: the same sample with two deliberate number-database conflicts
                // (Matt Kenseth exported in #17, which he left after 2012; an unlisted driver in Jimmie Johnson's #48)
                var sample = imp.SelectedSample;
                imp.RestartCommand.Execute(null);
                await Settle();
                if (sample is not null)
                {
                    using var rs = typeof(NR2003.SeasonManager.Infrastructure.Import.ImportService).Assembly.GetManifestResourceStream(sample.ResourceName)!;
                    var html = new StreamReader(rs).ReadToEnd()
                        .Replace("&nbsp;20</td><td>&nbsp;&nbsp;Matt Kenseth", "&nbsp;17</td><td>&nbsp;&nbsp;Matt Kenseth", StringComparison.Ordinal)
                        .Replace("&nbsp;&nbsp;Jimmie Johnson&nbsp;", "&nbsp;&nbsp;Pat Example&nbsp;", StringComparison.Ordinal);
                    imp.LoadBytes(System.Text.Encoding.UTF8.GetBytes(html), "SYNTHETIC sample (quick-assign demo): " + sample.Name);
                    for (var guard = 0; guard < 6 && imp.Step < 3 && imp.CanGoNext; guard++) { imp.NextCommand.Execute(null); await Settle(); }
                    await Settle();
                    await Shot(dir, $"{++n:D2}-Import-quick-assign");
                    if (imp.Step != 3) _failures.Add($"Quick-assign demo stopped at import step {imp.Step + 1}: {imp.Error}");
                    else if (!imp.HasNumberMismatches) _failures.Add("Quick-assign demo: the two deliberate number conflicts were not flagged.");
                    else
                    {
                        imp.ApplySuggestedPairingsCommand.Execute(null);
                        await Settle();
                        if (imp.NumberMismatches != 0) _failures.Add($"Quick-assign demo: {imp.NumberMismatches} conflict(s) left after 'Apply suggested pairings'.");
                        await Shot(dir, $"{++n:D2}-Import-quick-assign-applied");
                    }
                }
                imp.RestartCommand.Execute(null);

                // a real NR2003 export ("EXPORTED STANDINGS": practice, qualifying, happy hour, race and penalties on one
                // page) through every wizard step into a fresh 2026 Cup season, committed and scored, then removed again
                var realSample = imp.Samples.FirstOrDefault(s => s.Name.StartsWith("REAL_", StringComparison.Ordinal));
                if (realSample is null) _failures.Add("The real NR2003 export sample is not embedded.");
                else
                {
                    var svc = vm.Services;
                    var rules = NR2003.SeasonManager.Core.Rules.RulesPresets.Get(NR2003.SeasonManager.Core.Rules.RulesPresets.Cup2026Chase);
                    var cup = NR2003.SeasonManager.Core.Domain.SeriesId.Cup;
                    var created = svc.Seasons.CreateSeason(new NR2003.SeasonManager.Infrastructure.Seasons.NewSeasonRequest
                    {
                        Name = "Self-test: real NR2003 export",
                        Year = 2026,
                        Series = cup,
                        Rules = rules,
                        Events = Enumerable.Range(1, rules.StandardRaceCount).Select(i => new NR2003.SeasonManager.Infrastructure.Seasons.NewScheduleEvent(i == 1 ? "Daytona International Speedway" : $"Track {i}", $"Race {i}", null, 200)).ToList(),
                        Roster = svc.Catalog.TopRoster(cup, 2026, 40).Select(a => new NR2003.SeasonManager.Infrastructure.Seasons.NewRosterEntry(a.DriverName, a.CarNumber, a.Teams.FirstOrDefault())).ToList(),
                    });
                    try
                    {
                        vm.RefreshSeasonList(created.Id);
                        vm.Navigate("Import");
                        var ri = (ImportViewModel)vm.CurrentPage!;
                        ri.RestartCommand.Execute(null);
                        ri.SelectedSample = realSample;
                        ri.UseSampleCommand.Execute(null);
                        for (var guard = 0; guard < 8 && ri.CanGoNext; guard++) { ri.NextCommand.Execute(null); await Settle(); }
                        await Shot(dir, $"{++n:D2}-Import-real-export-preview");
                        if (ri.Preview is null || !ri.Preview.CanCommit) _failures.Add($"Real NR2003 export: no committable preview at step {ri.Step + 1}. {ri.Status} {string.Join(" ", ri.Preview?.Errors ?? [])}");
                        else
                        {
                            ri.CommitCommand.Execute(null);
                            await Settle();
                            await Shot(dir, $"{++n:D2}-Import-real-export-done");
                            var sheet = svc.Seasons.GetResult(created.Id).Races.FirstOrDefault(r => r.RaceIndex == 1);
                            if (!ri.Committed || sheet is null) _failures.Add("Real NR2003 export: the import did not commit. " + ri.Error);
                            else if (sheet.Scores.Count != 43) _failures.Add($"Real NR2003 export: {sheet.Scores.Count} drivers scored, expected 43.");
                            else if (sheet.WinnerId is not Guid winnerId || vm.DriverName(winnerId) != "Chase Elliott") _failures.Add("Real NR2003 export: winner is not Chase Elliott.");
                            else if (sheet.Scores.Single(x => x.FinishPosition == 1).Total != rules.FinishPoints.PointsFor(1) + rules.Bonuses.WinBonus + sheet.Scores.Single(x => x.FinishPosition == 1).LedLapBonus + sheet.Scores.Single(x => x.FinishPosition == 1).MostLapsLedBonus)
                                _failures.Add("Real NR2003 export: the winner's points do not follow the season's 2026 rules.");
                            vm.Navigate("Standings");
                            await Settle();
                            await Shot(dir, $"{++n:D2}-Standings-after-real-export");
                        }
                    }
                    finally
                    {
                        svc.Seasons.DeleteSeason(created.Id);
                        vm.RefreshSeasonList();
                        Select(0);
                    }
                }

                // Drivers & Numbers: number fonts and the season number check (quick assign for the roster)
                vm.Navigate("Numbers");
                var nums = (DriversNumbersViewModel)vm.CurrentPage!;
                nums.TabIndex = 1;
                nums.SelectedFont = nums.Fonts.FirstOrDefault(f => f.F.HasCutout) ?? nums.SelectedFont;
                await Settle();
                await Shot(dir, $"{++n:D2}-Numbers-fonts");
                if (nums.FontGallery.Count == 0) _failures.Add("Number fonts: the selected font shows no real designs.");
                // Truck 2018: real number-set art for the season's trucks
                nums.Series = NR2003.SeasonManager.Core.Domain.SeriesId.Truck;
                nums.Year = 2018;
                nums.TabIndex = 0;
                await Settle();
                await Shot(dir, $"{++n:D2}-Numbers-truck-2018");
                var generated = nums.Items.Count(i => i.ArtSource.StartsWith("Generated", StringComparison.Ordinal));
                if (nums.Items.Count == 0 || generated > nums.Items.Count / 10) _failures.Add($"Truck 2018: {generated} of {nums.Items.Count} entries have generated (not real) number art.");
                nums.Series = NR2003.SeasonManager.Core.Domain.SeriesId.Cup;
                nums.Year = 2016;
                nums.TabIndex = 2;
                nums.ShowAllRoster = true;
                await Settle();
                await Shot(dir, $"{++n:D2}-Numbers-season-check");
                if (nums.RosterChecks.Count == 0) _failures.Add("Season number check listed no drivers for the 2016 Cup demo.");
                nums.ShowAllRoster = false;
                nums.TabIndex = 0;
            }
        }
        catch (Exception ex)
        {
            _failures.Add("Exception: " + ex);
        }

        System.Diagnostics.PresentationTraceSources.DataBindingSource.Listeners.Remove(_bindings);
        foreach (var b in _bindings.Errors) _failures.Add("Binding: " + b);
        var report = new { ok = _failures.Count == 0, mode = smoke ? "smoke" : "screenshots", utc = DateTime.UtcNow, bindingTraceMessages = _bindings.Messages, bindingPathErrors = _bindings.Errors.Count, bindingCanarySeen = _bindingCanarySeen, failures = _failures, screenshots = _shots, seasons = vm.SeasonList.Select(s => s.Season.Name).ToList() };
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        App.Log("Self-test report: " + json);
        if (screenshotDir is not null) File.WriteAllText(Path.Combine(screenshotDir, "selftest-report.json"), json, new UTF8Encoding(false));
        var reportPath = Environment.GetEnvironmentVariable("NR2003SM_SELFTEST_REPORT");
        if (!string.IsNullOrWhiteSpace(reportPath)) File.WriteAllText(reportPath, json, new UTF8Encoding(false));
        return _failures.Count == 0 ? 0 : 1;
    }

    // 0 = 2016 Cup elimination, 1 = 2026 O'Reilly Chase, 2 = 2012 Truck full season (the standard demo specs)
    private void Select(int index)
    {
        var name = Infrastructure.Services.DemoSeeder.StandardDemos[index].Name;
        var match = vm.SeasonList.FirstOrDefault(s => s.Season.Name == name);
        if (match is null) _failures.Add($"Demo season '{name}' not found");
        else vm.SelectedSeason = match;
    }

    private async Task Settle()
    {
        for (var i = 0; i < 3; i++)
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        if (vm.CurrentPage is PageViewModel p && p.Error is { } e) _failures.Add($"{p.Title}: {e}");
    }

    // Build agents typically have a 1024x768 desktop and Windows/WPF cap a window at the screen size, so the
    // UI cannot be laid out at 1366x768 or 1920x1080 inside a normal window there. Instead the window's root
    // element is moved into a Viewbox and given the exact target size: layout happens at the true size, the
    // Viewbox shrinks it to fit on screen with a transform on its own internal visual (the root's transform
    // stays identity), and the screenshot renders the root in its own coordinates, so the image is 1:1.
    private FrameworkElement? _root;

    private async Task LayOutAt(int w, int h)
    {
        if (_root is null)
        {
            _root = (FrameworkElement)window.Content;
            window.Content = null;
            await Settle(); // the old ContentPresenter releases the visual child on its next layout pass
            window.Content = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Child = _root };
        }
        _root.Width = w;
        _root.Height = h;
        await Settle();
        var onScreen = _root.TransformToAncestor(window).Transform(new Point(w, h));
        App.Log($"Self-test layout {w}x{h}: root {_root.ActualWidth:0}x{_root.ActualHeight:0}, shown at {onScreen.X:0}x{onScreen.Y:0}, screen {SystemParameters.PrimaryScreenWidth:0}x{SystemParameters.PrimaryScreenHeight:0}");
        if (Math.Abs(_root.ActualWidth - w) > 1 || Math.Abs(_root.ActualHeight - h) > 1)
            _failures.Add($"Could not lay the UI out at {w}x{h} (got {_root.ActualWidth:0}x{_root.ActualHeight:0})");
    }

    private async Task Shot(string? dir, string name)
    {
        if (dir is null) return;
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        var root = _root ?? (FrameworkElement)window.Content;
        window.UpdateLayout();
        if (root.LayoutTransform is { } lt && !lt.Value.IsIdentity) _failures.Add($"{name}: root has a layout transform; screenshot would not be 1:1");
        var w = (int)Math.Round(root.ActualWidth);
        var h = (int)Math.Round(root.ActualHeight);
        if (w <= 0 || h <= 0) return;
        // VisualBrush renders the root's subtree in the root's own coordinates (ancestor transforms are not applied).
        var brush = new VisualBrush(root) { Viewbox = new Rect(0, 0, w, h), ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle((Brush)Application.Current.FindResource("Bg"), null, new Rect(0, 0, w, h));
            dc.DrawRectangle(brush, null, new Rect(0, 0, w, h));
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        var path = Path.Combine(dir, name + ".png");
        await using (var fs = File.Create(path)) enc.Save(fs);
        _shots.Add(Path.GetRelativePath(screenshotDir!, path));
    }
}
