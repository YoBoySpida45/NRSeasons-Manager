using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NR2003.SeasonManager.App.Services;
using NR2003.SeasonManager.Core.Calculation;
using NR2003.SeasonManager.Core.Domain;
using NR2003.SeasonManager.Infrastructure.Seasons;
using NR2003.SeasonManager.Infrastructure.Services;

namespace NR2003.SeasonManager.App.ViewModels;

public abstract partial class PageViewModel(MainViewModel main) : ObservableObject
{
    public MainViewModel Main { get; } = main;
    public AppServices Services => Main.Services;
    public SeasonService Seasons => Main.Services.Seasons;
    public abstract string Title { get; }
    public virtual bool RequiresSeason => true;

    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _status;

    public Season? Season => Main.CurrentSeason;
    public ChampionshipResult? Result => Main.CurrentResult;

    /// <summary>Called when the page is shown and whenever the current season or its data changes.</summary>
    public abstract void Load();

    protected bool Try(Action a, string? success = null)
    {
        try
        {
            Error = null;
            a();
            if (success is not null) Status = success;
            return true;
        }
        catch (Exception ex)
        {
            Error = ex is SeasonValidationException sv ? string.Join(Environment.NewLine, sv.Errors) : ex.Message;
            App.Log($"{GetType().Name}: {ex}");
            return false;
        }
    }

    /// <summary>Driver display name lookup for the current season.</summary>
    protected string NameOf(Guid driverId) => Main.DriverName(driverId);
}

public sealed record NavItem(string Key, string Title, string Glyph, Func<MainViewModel, PageViewModel> Factory, string Group);

public sealed partial class MainViewModel : ObservableObject
{
    public AppServices Services { get; }
    public SeriesLogoProvider Logos { get; }
    public DialogService Dialogs { get; }
    public ObservableCollection<SeasonSummary> SeasonList { get; } = [];
    public IReadOnlyList<NavItem> NavItems { get; }
    private readonly Dictionary<string, PageViewModel> _pages = new();
    private Dictionary<Guid, Participant> _participants = new();

    [ObservableProperty] private SeasonSummary? _selectedSeason;
    [ObservableProperty] private NavItem? _selectedNav;
    [ObservableProperty] private object? _currentPage;
    [ObservableProperty] private bool _railCollapsed;
    [ObservableProperty] private string _statusText = "Ready";
    [ObservableProperty] private ImageSource? _seriesLogo;
    [ObservableProperty] private string _seriesBadge = "";
    [ObservableProperty] private string _rulesBadge = "";
    [ObservableProperty] private string _phaseBadge = "";
    [ObservableProperty] private bool _rulesLocked;
    [ObservableProperty] private bool _isDemoSeason;
    [ObservableProperty] private bool _hasSeason;
    [ObservableProperty] private string? _watcherNotice;

    public Season? CurrentSeason { get; private set; }
    public ChampionshipResult? CurrentResult { get; private set; }
    public IReadOnlyList<Participant> Participants => _participants.Values.OrderBy(p => p.RegistrationOrder).ToList();

    public MainViewModel(AppServices services, SeriesLogoProvider logos, DialogService dialogs)
    {
        Services = services;
        Logos = logos;
        Dialogs = dialogs;
        RailCollapsed = services.Settings.Current.RailCollapsed;
        NavItems =
        [
            new("Dashboard", "Dashboard", "", m => new DashboardViewModel(m), "Season"),
            new("Seasons", "My Seasons", "", m => new SeasonsViewModel(m), "Season"),
            new("Schedule", "Schedule", "", m => new ScheduleViewModel(m), "Season"),
            new("Import", "Import Results", "", m => new ImportViewModel(m), "Season"),
            new("Standings", "Standings", "", m => new StandingsViewModel(m), "Championship"),
            new("Chase", "Chase / Playoffs", "", m => new ChaseViewModel(m), "Championship"),
            new("Race", "Race Center", "", m => new RaceCenterViewModel(m), "Championship"),
            new("Drivers", "Driver Profiles", "", m => new DriverProfilesViewModel(m), "Championship"),
            new("Numbers", "Drivers & Numbers", "", m => new DriversNumbersViewModel(m), "Data"),
            new("Rules", "Rules Studio", "", m => new RulesStudioViewModel(m), "Data"),
            new("Audit", "Rules Audit", "", m => new RulesAuditViewModel(m), "Data"),
            new("History", "History & Stats", "", m => new HistoryViewModel(m), "Data"),
            new("Settings", "Settings", "", m => new SettingsViewModel(m), "App"),
        ];
        services.Seasons.SeasonChanged += id =>
        {
            if (Application.Current?.Dispatcher is { } d && !d.CheckAccess()) d.BeginInvoke(() => OnSeasonDataChanged(id));
            else OnSeasonDataChanged(id);
        };
    }

    public void Start()
    {
        RefreshSeasonList();
        var last = Services.Settings.Current.LastSeasonId;
        SelectedSeason = SeasonList.FirstOrDefault(s => s.Season.Id == last) ?? SeasonList.FirstOrDefault();
        var screen = Services.Settings.Current.LastScreen;
        SelectedNav = NavItems.FirstOrDefault(n => n.Key == screen) ?? NavItems[0];
        if (SelectedSeason is null) SelectedNav = NavItems.First(n => n.Key == "Seasons");
    }

    public void RefreshSeasonList(Guid? select = null)
    {
        var keep = select ?? SelectedSeason?.Season.Id;
        SeasonList.Clear();
        foreach (var s in Services.Seasons.ListSeasons()) SeasonList.Add(s);
        if (keep is Guid k) _selectedSeason = SeasonList.FirstOrDefault(s => s.Season.Id == k);
        OnPropertyChanged(nameof(SelectedSeason));
        LoadSeason();
    }

    partial void OnSelectedSeasonChanged(SeasonSummary? value)
    {
        Services.Settings.Update(s => s.LastSeasonId = value?.Season.Id);
        LoadSeason();
        ReloadCurrentPage();
    }

    partial void OnSelectedNavChanged(NavItem? value)
    {
        if (value is null) return;
        Services.Settings.Update(s => s.LastScreen = value.Key);
        Navigate(value.Key);
    }

    partial void OnRailCollapsedChanged(bool value) => Services.Settings.Update(s => s.RailCollapsed = value);

    [RelayCommand] private void ToggleRail() => RailCollapsed = !RailCollapsed;
    [RelayCommand] private void NavigateNewSeason() => NewSeasonWizard();

    public PageViewModel Page(string key)
    {
        if (!_pages.TryGetValue(key, out var p))
        {
            var nav = NavItems.FirstOrDefault(n => n.Key == key);
            p = key switch
            {
                "NewSeason" => new NewSeasonWizardViewModel(this),
                _ => nav?.Factory(this) ?? throw new ArgumentException(key),
            };
            _pages[key] = p;
        }
        return p;
    }

    public void Navigate(string key)
    {
        var page = Page(key);
        if (page.RequiresSeason && CurrentSeason is null)
        {
            CurrentPage = new NoSeasonViewModel(this, page.Title);
            return;
        }
        SafeLoad(page);
        CurrentPage = page;
        if (SelectedNav?.Key != key && NavItems.FirstOrDefault(n => n.Key == key) is { } nav)
        {
            _selectedNav = nav;
            OnPropertyChanged(nameof(SelectedNav));
        }
    }

    /// <summary>Opens a page that is not on the rail (wizards) while keeping the rail selection.</summary>
    public void Open(PageViewModel page)
    {
        SafeLoad(page);
        CurrentPage = page;
    }

    public void NewSeasonWizard()
    {
        var w = new NewSeasonWizardViewModel(this);
        _pages["NewSeason"] = w;
        _selectedNav = null; // the wizard is not a rail screen
        OnPropertyChanged(nameof(SelectedNav));
        Open(w);
    }

    private void ReloadCurrentPage()
    {
        if (CurrentPage is NoSeasonViewModel ns && CurrentSeason is not null && SelectedNav is { } nav) { Navigate(nav.Key); return; }
        if (CurrentPage is PageViewModel p)
        {
            if (p.RequiresSeason && CurrentSeason is null) { CurrentPage = new NoSeasonViewModel(this, p.Title); return; }
            SafeLoad(p);
        }
    }

    private void SafeLoad(PageViewModel p)
    {
        try { p.Error = null; p.Load(); }
        catch (Exception ex)
        {
            p.Error = "This screen could not load: " + ex.Message;
            App.Log($"Load {p.GetType().Name}: {ex}");
        }
    }

    private void LoadSeason()
    {
        var s = SelectedSeason?.Season;
        CurrentSeason = s is null ? null : Services.Seasons.GetSeason(s.Id);
        HasSeason = CurrentSeason is not null;
        if (CurrentSeason is null)
        {
            CurrentResult = null;
            _participants = new();
            SeriesLogo = Logos.Brand;
            SeriesBadge = RulesBadge = PhaseBadge = "";
            IsDemoSeason = false;
            return;
        }
        try
        {
            CurrentResult = Services.Seasons.GetResult(CurrentSeason.Id);
        }
        catch (Exception ex)
        {
            CurrentResult = null;
            StatusText = "Calculation failed: " + ex.Message;
            App.Log(ex.ToString());
        }
        _participants = Services.Seasons.GetParticipants(CurrentSeason.Id).ToDictionary(p => p.DriverId);
        SeriesLogo = Logos.For(CurrentSeason.Series, CurrentSeason.Year);
        SeriesBadge = CurrentSeason.Badge;
        var snap = Services.Seasons.GetRulesSnapshot(CurrentSeason.Id);
        RulesBadge = snap.Rules.Name;
        RulesLocked = snap.IsLocked;
        IsDemoSeason = CurrentSeason.IsDemo;
        RestartWatcher();
        PhaseBadge = CurrentResult is null ? "" :
            CurrentResult.IsSeasonComplete ? "Season complete" :
            $"{CurrentResult.Current.Phase} · {CurrentResult.CompletedRaces}/{CurrentResult.Format.TotalRaces} races";
    }

    private void OnSeasonDataChanged(Guid seasonId)
    {
        if (CurrentSeason?.Id != seasonId) { RefreshSeasonListQuiet(); return; }
        RefreshSeasonListQuiet();
        LoadSeason();
        ReloadCurrentPage();
    }

    private void RefreshSeasonListQuiet()
    {
        var id = SelectedSeason?.Season.Id;
        var fresh = Services.Seasons.ListSeasons();
        SeasonList.Clear();
        foreach (var s in fresh) SeasonList.Add(s);
        _selectedSeason = SeasonList.FirstOrDefault(s => s.Season.Id == id);
        OnPropertyChanged(nameof(SelectedSeason));
    }

    public string DriverName(Guid id) => _participants.TryGetValue(id, out var p) ? p.DisplayName : "Unknown driver";
    public Participant? Participant(Guid id) => _participants.GetValueOrDefault(id);

    public string? NumberArtPath(Guid driverId, string? carNumber = null)
    {
        if (CurrentSeason is null || !_participants.TryGetValue(driverId, out var p)) return null;
        var number = carNumber ?? p.DefaultCarNumber;
        if (string.IsNullOrWhiteSpace(number)) return null;
        try
        {
            return Services.NumberLogos.Get(new(CurrentSeason.Series, CurrentSeason.Year, p.DisplayName, number, p.Team, p.DriverKey)).Path;
        }
        catch (Exception ex)
        {
            App.Log("Number art: " + ex.Message);
            return null;
        }
    }

    public void SetStatus(string text) => StatusText = text;

    // ------------------------------------------------------------------ results-folder watcher
    private ResultsFolderWatcher? _watcher;

    public void RestartWatcher()
    {
        _watcher?.Dispose();
        _watcher = null;
        var folder = CurrentSeason?.ResultsFolder ?? Services.Settings.Current.DefaultResultsFolder;
        if (!Services.Settings.Current.WatchResultsFolder || string.IsNullOrWhiteSpace(folder) || !System.IO.Directory.Exists(folder)) return;
        try
        {
            _watcher = new ResultsFolderWatcher(folder);
            _watcher.FileReady += path => Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                WatcherNotice = $"New NR2003 export detected: {System.IO.Path.GetFileName(path)}";
                LastDetectedFile = path;
            });
            _watcher.Start();
        }
        catch (Exception ex) { App.Log("Watcher: " + ex.Message); }
    }

    public string? LastDetectedFile { get; private set; }

    [RelayCommand]
    private void ImportDetected()
    {
        if (LastDetectedFile is null) return;
        var page = (ImportViewModel)Page("Import");
        Navigate("Import");
        page.UseFile(LastDetectedFile);
        WatcherNotice = null;
    }

    [RelayCommand] private void DismissNotice() => WatcherNotice = null;
}

/// <summary>Placeholder shown when a season-specific screen is opened with no season selected.</summary>
public sealed partial class NoSeasonViewModel(MainViewModel main, string target) : PageViewModel(main)
{
    public override string Title => target;
    public override bool RequiresSeason => false;
    public override void Load() { }
    [RelayCommand] private void NewSeason() => Main.NewSeasonWizard();
    [RelayCommand] private void LoadDemos()
    {
        if (Try(() => Services.Demo.SeedStandardDemos(), "Demo seasons created."))
        {
            Main.RefreshSeasonList();
            Main.SelectedSeason = Main.SeasonList.FirstOrDefault();
        }
    }
}
