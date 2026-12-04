using System.IO;
using System.Windows;
using System.Windows.Threading;
using NR2003.SeasonManager.App.Services;
using NR2003.SeasonManager.App.ViewModels;
using NR2003.SeasonManager.Infrastructure.Persistence;
using NR2003.SeasonManager.Infrastructure.Services;

namespace NR2003.SeasonManager.App;

public partial class App : Application
{
    private static string? _logPath;
    private static readonly object LogGate = new();
    public static AppServices? Services { get; private set; }

    public static void Log(string message)
    {
        try
        {
            if (_logPath is null) return;
            lock (LogGate) File.AppendAllText(_logPath, $"{DateTime.Now:O} {message}{Environment.NewLine}");
        }
        catch { /* logging must never crash the app */ }
    }

    /// <summary>In self-test mode a crash still produces a machine-readable report for CI.</summary>
    private static void WriteCrashReport(Exception ex)
    {
        try
        {
            var path = Environment.GetEnvironmentVariable("NR2003SM_SELFTEST_REPORT");
            if (string.IsNullOrWhiteSpace(path)) return;
            var json = System.Text.Json.JsonSerializer.Serialize(new { ok = false, crashed = true, failures = new[] { ex.ToString() } },
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(path, json);
        }
        catch { /* best effort */ }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args;
        string? Arg(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        var screenshots = Arg("--screenshots");
        var smoke = args.Contains("--smoke");
        var automated = screenshots is not null || smoke;
        var dataDir = Arg("--data") ?? (automated ? Path.Combine(Path.GetTempPath(), "NR2003SM-selftest-" + Guid.NewGuid().ToString("N")[..8]) : null);

        DispatcherUnhandledException += (_, ex) =>
        {
            Log("UNHANDLED (UI): " + ex.Exception);
            if (automated)
            {
                WriteCrashReport(ex.Exception);
                Shutdown(3); ex.Handled = true; return;
            }
            MessageBox.Show($"Something went wrong:\n\n{ex.Exception.Message}\n\nYour data is safe; details were written to the log in the data folder.", "NR2003 Season Manager", MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Log("UNHANDLED: " + ex.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, ex) => { Log("UNOBSERVED: " + ex.Exception); ex.SetObserved(); };

        try
        {
            var paths = new AppPaths(dataDir);
            Directory.CreateDirectory(paths.LogsDir);
            _logPath = Path.Combine(paths.LogsDir, "app.log");
            Log($"Start {typeof(App).Assembly.GetName().Version} args=[{string.Join(' ', args)}] data={paths.Root}");
            Services = AppServices.Create(paths);
        }
        catch (Exception ex)
        {
            Log("Startup failed: " + ex);
            if (automated) { WriteCrashReport(ex); Shutdown(2); return; }
            MessageBox.Show("NR2003 Season Manager could not open its data folder:\n\n" + ex.Message, "Start-up error", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(2);
            return;
        }

        var dialogs = new DialogService { Suppress = automated };
        var vm = new MainViewModel(Services, new SeriesLogoProvider(), dialogs);
        var window = new MainWindow { DataContext = vm };
        MainWindow = window;

        if (automated)
        {
            var runner = new SelfTestRunner(window, vm, screenshots, smoke);
            window.Loaded += async (_, _) =>
            {
                var code = await runner.RunAsync();
                Log($"Self-test finished with exit code {code}");
                Shutdown(code);
            };
            window.Show();
            return;
        }

        window.RestorePlacement(Services.Settings.Current.Window);
        vm.Start();
        window.Show();
    }
}
