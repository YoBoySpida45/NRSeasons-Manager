using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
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
            if (screenshotDir is not null) DetachForOffscreenLayout();
            foreach (var (w, h) in sizes)
            {
                var root = _root ?? (FrameworkElement)window.Content;
                if (_root is not null)
                {
                    root.Width = w;
                    root.Height = h;
                }
                await Settle();
                App.Log($"Self-test layout {w}x{h}: root {root.ActualWidth:0}x{root.ActualHeight:0}, screen {SystemParameters.PrimaryScreenWidth:0}x{SystemParameters.PrimaryScreenHeight:0}");
                if (_root is not null && (Math.Abs(root.ActualWidth - w) > 1 || Math.Abs(root.ActualHeight - h) > 1))
                    _failures.Add($"Could not lay the UI out at {w}x{h} (got {root.ActualWidth:0}x{root.ActualHeight:0})");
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
        if (_root is { } r)
        {
            r.Measure(new Size(r.Width, r.Height));
            r.Arrange(new Rect(0, 0, r.Width, r.Height));
            r.UpdateLayout();
            for (var i = 0; i < 2; i++)
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            r.UpdateLayout();
        }
        else window.UpdateLayout();
        if (vm.CurrentPage is PageViewModel p && p.Error is { } e) _failures.Add($"{p.Title}: {e}");
    }

    // Screenshots are laid out off-screen: build agents often have a 1024x768 desktop and Windows/WPF cap a
    // window at the screen size, so the window's own content cannot be laid out at 1366x768 or 1920x1080 there.
    // The detached root keeps the window's inherited text settings and the view model, and is laid out manually.
    private FrameworkElement? _root;

    private void DetachForOffscreenLayout()
    {
        var root = (FrameworkElement)window.Content;
        window.Content = new System.Windows.Controls.TextBlock { Text = "Rendering screenshots…", Margin = new Thickness(20) };
        window.UpdateLayout(); // the window's ContentPresenter releases the old visual child during layout
        if (VisualTreeHelper.GetParent(root) is { } parent)
            _failures.Add($"Screenshot root is still attached to {parent.GetType().Name}; screenshots may be clipped to the screen size");
        root.DataContext = vm;
        System.Windows.Documents.TextElement.SetFontFamily(root, window.FontFamily);
        System.Windows.Documents.TextElement.SetFontSize(root, window.FontSize);
        System.Windows.Documents.TextElement.SetForeground(root, window.Foreground);
        TextOptions.SetTextFormattingMode(root, TextOptions.GetTextFormattingMode(window));
        root.UseLayoutRounding = true;
        root.SnapsToDevicePixels = true;
        _root = root;
    }

    private async Task Shot(string? dir, string name)
    {
        if (dir is null) return;
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        var root = _root ?? (FrameworkElement)window.Content;
        // Lay the root out at exactly the target size (the build machine's screen may be smaller than the
        // window, and Windows clamps window size to the screen), then render it 1:1.
        var w = (int)root.Width;
        var h = (int)root.Height;
        root.Measure(new Size(w, h));
        root.Arrange(new Rect(0, 0, w, h));
        root.UpdateLayout();
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen()) dc.DrawRectangle((Brush)Application.Current.FindResource("Bg"), null, new Rect(0, 0, w, h));
        rtb.Render(bg);
        rtb.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        var path = Path.Combine(dir, name + ".png");
        await using (var fs = File.Create(path)) enc.Save(fs);
        _shots.Add(Path.GetRelativePath(screenshotDir!, path));
    }
}
