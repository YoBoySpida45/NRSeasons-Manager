using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NR2003.SeasonManager.Core.Calculation;
using NR2003.SeasonManager.Core.Domain;
using NR2003.SeasonManager.Core.Rules;
using NR2003.SeasonManager.Infrastructure.Seasons;

namespace NR2003.SeasonManager.App.ViewModels;

public sealed record SeasonCardVm(SeasonSummary Summary, System.Windows.Media.ImageSource? Logo)
{
    public string Name => Summary.Season.Name;
    public string Badge => Summary.Season.Badge;
    public string Rules => Summary.RulesName + (Summary.RulesLocked ? " (locked preset)" : " (custom)");
    public string Progress => $"{Summary.CompletedRaces}/{Summary.TotalRaces} races · {Summary.Phase}";
    public string Leader => Summary.ChampionName is { } c ? $"Champion: {c}" : Summary.LeaderName is { } l ? $"Leader: {l}" : "No results yet";
    public bool IsDemo => Summary.Season.IsDemo;
    public double Percent => Summary.TotalRaces == 0 ? 0 : 100.0 * Summary.CompletedRaces / Summary.TotalRaces;
}

public sealed partial class SeasonsViewModel(MainViewModel main) : PageViewModel(main)
{
    public override string Title => "My Seasons";
    public override bool RequiresSeason => false;
    public ObservableCollection<SeasonCardVm> Cards { get; } = [];
    [ObservableProperty] private SeasonCardVm? _selected;
    [ObservableProperty] private string _renameText = "";

    public override void Load()
    {
        Cards.Clear();
        foreach (var s in Seasons.ListSeasons())
            Cards.Add(new SeasonCardVm(s, Main.Logos.For(s.Season.Series, s.Season.Year)));
        Selected = Cards.FirstOrDefault(c => c.Summary.Season.Id == Main.CurrentSeason?.Id) ?? Cards.FirstOrDefault();
    }

    partial void OnSelectedChanged(SeasonCardVm? value) => RenameText = value?.Name ?? "";

    [RelayCommand] private void NewSeason() => Main.NewSeasonWizard();

    [RelayCommand]
    private void Open(SeasonCardVm? card)
    {
        card ??= Selected;
        if (card is null) return;
        Main.SelectedSeason = Main.SeasonList.FirstOrDefault(s => s.Season.Id == card.Summary.Season.Id);
        Main.Navigate("Dashboard");
    }

    [RelayCommand]
    private void Rename()
    {
        if (Selected is null || string.IsNullOrWhiteSpace(RenameText)) return;
        var s = Selected.Summary.Season;
        if (Try(() => Seasons.RenameSeason(s.Id, RenameText.Trim(), s.DisplaySeriesName, s.ResultsFolder), "Season renamed."))
        {
            Main.RefreshSeasonList();
            Load();
        }
    }

    [RelayCommand]
    private void Delete()
    {
        if (Selected is null) return;
        var s = Selected.Summary.Season;
        if (!Main.Dialogs.Confirm("Delete season", $"Delete '{s.Name}' and all of its imported results, revisions and audit history?\n\nOriginal NR2003 export files on your disk are not touched. This cannot be undone.")) return;
        if (Try(() => Seasons.DeleteSeason(s.Id), "Season deleted."))
        {
            Main.RefreshSeasonList();
            Main.SelectedSeason = Main.SeasonList.FirstOrDefault();
            Load();
        }
    }

    [RelayCommand]
    private void LoadDemos()
    {
        if (Try(() => Services.Demo.SeedStandardDemos(), "Three demo seasons were created from SYNTHETIC results."))
        {
            Main.RefreshSeasonList();
            Load();
        }
    }
}

public sealed partial class EditableEvent : ObservableObject
{
    [ObservableProperty] private string _track = "";
    [ObservableProperty] private string _eventName = "";
    [ObservableProperty] private int? _laps;
    [ObservableProperty] private DateTime? _date;
    public int Index { get; set; }
}

public sealed partial class EditableDriver : ObservableObject
{
    [ObservableProperty] private bool _include = true;
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _carNumber = "";
    [ObservableProperty] private string _team = "";
    public string Source { get; init; } = "Manual";
    public int Races { get; init; }
}

public sealed record RulesChoice(RulesetDefinition Rules, bool IsPreset)
{
    public string Name => Rules.Name;
    public string Kind => IsPreset ? "Locked historical preset" : "Custom ruleset";
    public string Summary => $"{Rules.StandardRaceCount} races · winner {Rules.FinishPoints.WinnerPoints} pts" +
                             (Rules.HasPostseason ? $" · {Rules.Postseason!.DisplayName} ({Rules.Postseason.FieldSize} drivers)" : " · no postseason");
}

public sealed partial class NewSeasonWizardViewModel(MainViewModel main) : PageViewModel(main)
{
    public override string Title => "New Season";
    public override bool RequiresSeason => false;
    public static readonly string[] StepNames = ["Series & year", "Rules", "Schedule", "Roster", "Details", "Review"];
    public IReadOnlyList<WizardStepVm> Steps => WizardStepVm.For(StepNames, Step);

    public IReadOnlyList<SeriesId> SeriesOptions { get; } = SeriesInfo.All;
    public IReadOnlyList<int> YearOptions { get; } = Enumerable.Range(2000, 36).Reverse().ToList();
    public ObservableCollection<RulesChoice> RulesOptions { get; } = [];
    public ObservableCollection<EditableEvent> Events { get; } = [];
    public ObservableCollection<EditableDriver> Drivers { get; } = [];
    public ObservableCollection<string> Issues { get; } = [];

    [ObservableProperty] private int _step;
    [ObservableProperty] private SeriesId _series = SeriesId.Cup;
    [ObservableProperty] private int _year = 2016;
    [ObservableProperty] private RulesChoice? _selectedRules;
    [ObservableProperty] private string _seasonName = "";
    [ObservableProperty] private string _displaySeriesName = "";
    [ObservableProperty] private string _resultsFolder = "";
    [ObservableProperty] private string _newDriverName = "";
    [ObservableProperty] private string _newDriverNumber = "";
    [ObservableProperty] private string _rulesExplanation = "";
    [ObservableProperty] private string _eraNote = "";
    [ObservableProperty] private string _reviewText = "";
    [ObservableProperty] private bool _canCreate;
    private bool _nameTouched;

    public string StepTitle => $"Step {Step + 1} of {StepNames.Length}: {StepNames[Step]}";
    public bool IsFirst => Step == 0;
    public bool IsLast => Step == StepNames.Length - 1;
    public string OfficialName => SeriesInfo.OfficialName(Series, Year);
    public System.Windows.Media.ImageSource? Logo => Main.Logos.For(Series, Year);

    public override void Load()
    {
        if (RulesOptions.Count == 0) RebuildRules();
        ResultsFolder = string.IsNullOrEmpty(ResultsFolder) ? Services.Settings.Current.DefaultResultsFolder ?? "" : ResultsFolder;
    }

    partial void OnStepChanged(int value)
    {
        OnPropertyChanged(nameof(StepTitle));
        OnPropertyChanged(nameof(Steps));
        OnPropertyChanged(nameof(IsFirst));
        OnPropertyChanged(nameof(IsLast));
        if (value == 5) BuildReview();
    }

    partial void OnSeriesChanged(SeriesId value) { RebuildRules(); OnPropertyChanged(nameof(OfficialName)); OnPropertyChanged(nameof(Logo)); Drivers.Clear(); }
    partial void OnYearChanged(int value) { RebuildRules(); OnPropertyChanged(nameof(OfficialName)); OnPropertyChanged(nameof(Logo)); Drivers.Clear(); }
    partial void OnSeasonNameChanged(string value) => _nameTouched = true;

    partial void OnSelectedRulesChanged(RulesChoice? value)
    {
        if (value is null) return;
        RulesExplanation = value.Rules.Explanation;
        EraNote = value.Rules.Year == Year
            ? $"Authentic {Year} {SeriesInfo.ShortName(Series)} format."
            : $"You are applying the {value.Rules.Year} format to a {Year} season (a what-if). The rules stay exactly as the preset defines them.";
        GenerateSchedule();
        if (!_nameTouched || string.IsNullOrWhiteSpace(SeasonName))
        {
            SeasonName = $"{Year} {SeriesInfo.ShortName(Series)} — {value.Rules.Postseason?.DisplayName ?? "Full season"}";
            _nameTouched = false;
        }
    }

    private void RebuildRules()
    {
        RulesOptions.Clear();
        foreach (var r in RulesPresets.All().Where(r => r.Series == Series).OrderBy(r => Math.Abs(r.Year - Year)))
            RulesOptions.Add(new RulesChoice(r, true));
        foreach (var r in Seasons.ListCustomRulesets().Where(r => r.Series == Series))
            RulesOptions.Add(new RulesChoice(r, false));
        SelectedRules = RulesOptions.FirstOrDefault();
    }

    [RelayCommand]
    private void GenerateSchedule()
    {
        if (SelectedRules is null) return;
        Events.Clear();
        var fmt = RulesetValidator.FormatFor(SelectedRules.Rules, SelectedRules.Rules.StandardRaceCount);
        for (var i = 1; i <= SelectedRules.Rules.StandardRaceCount; i++)
            Events.Add(new EditableEvent { Index = i, Track = "TBD", EventName = fmt.IsPostseasonRace(i) ? $"Race {i} (postseason)" : $"Race {i}" });
    }

    [RelayCommand]
    private void ImportScheduleCsv()
    {
        var path = Main.Dialogs.OpenFile("Import schedule CSV", "CSV files (*.csv)|*.csv|All files (*.*)|*.*");
        if (path is null) return;
        Try(() =>
        {
            var evs = ScheduleCsv.Parse(File.ReadAllText(path), out var problems);
            if (problems.Count > 0) throw new InvalidDataException(string.Join(Environment.NewLine, problems));
            Events.Clear();
            var i = 1;
            foreach (var e in evs)
                Events.Add(new EditableEvent { Index = i++, Track = e.Track, EventName = e.EventName, Laps = e.Laps, Date = e.Date?.ToDateTime(TimeOnly.MinValue) });
        }, "Schedule imported.");
    }

    [RelayCommand] private void AddEvent() => Events.Add(new EditableEvent { Index = Events.Count + 1, Track = "TBD", EventName = $"Race {Events.Count + 1}" });

    [RelayCommand]
    private void RemoveEvent(EditableEvent? e)
    {
        if (e is null) return;
        Events.Remove(e);
        var i = 1;
        foreach (var x in Events) x.Index = i++;
    }

    [RelayCommand]
    private void LoadHistoricalRoster()
    {
        Drivers.Clear();
        var size = Series switch { SeriesId.Cup => 40, SeriesId.Nxs => 38, _ => 32 };
        var used = new HashSet<string>();
        foreach (var a in Services.Catalog.TopRoster(Series, Year, 80))
        {
            var include = Drivers.Count(d => d.Include) < size && used.Add(a.CarNumber);
            Drivers.Add(new EditableDriver { Include = include, Name = a.DriverName, CarNumber = a.CarNumber, Team = a.Teams.FirstOrDefault() ?? "", Source = a.Source == "seed" ? "Seed" : "Race data", Races = a.Races });
        }
        Status = Drivers.Count == 0
            ? $"No historical {SeriesInfo.ShortName(Series)} {Year} data in the catalog; add drivers manually or let imports add them."
            : $"Loaded {Drivers.Count} historical {SeriesInfo.ShortName(Series)} {Year} drivers ({Drivers.Count(d => d.Include)} pre-selected, most races first).";
    }

    [RelayCommand]
    private void AddDriver()
    {
        if (string.IsNullOrWhiteSpace(NewDriverName)) return;
        Drivers.Insert(0, new EditableDriver { Name = NewDriverName.Trim(), CarNumber = DriverNames.CarNumber(NewDriverNumber), Source = "Manual" });
        NewDriverName = NewDriverNumber = "";
    }

    [RelayCommand] private void SelectAllDrivers() { foreach (var d in Drivers) d.Include = true; }
    [RelayCommand] private void SelectNoDrivers() { foreach (var d in Drivers) d.Include = false; }

    [RelayCommand]
    private void BrowseFolder()
    {
        var f = Main.Dialogs.PickFolder("NR2003 results export folder", ResultsFolder);
        if (f is not null) ResultsFolder = f;
    }

    [RelayCommand] private void Next() { if (Step == 3 && Drivers.Count == 0) LoadHistoricalRoster(); if (Step < StepNames.Length - 1) Step++; }
    [RelayCommand] private void Back() { if (Step > 0) Step--; }
    [RelayCommand] private void Cancel() => Main.Navigate("Seasons");
    [RelayCommand] private void GoTo(string? s) { if (int.TryParse(s, out var i) && i >= 0 && i < StepNames.Length) Step = i; }

    private NewSeasonRequest BuildRequest() => new()
    {
        Name = SeasonName.Trim(),
        Year = Year,
        Series = Series,
        Rules = SelectedRules!.Rules,
        Events = Events.Select(e => new NewScheduleEvent(string.IsNullOrWhiteSpace(e.Track) ? "TBD" : e.Track.Trim(), string.IsNullOrWhiteSpace(e.EventName) ? $"Race {e.Index}" : e.EventName.Trim(),
            e.Date is { } d ? DateOnly.FromDateTime(d) : null, e.Laps)).ToList(),
        Roster = Drivers.Where(d => d.Include && !string.IsNullOrWhiteSpace(d.Name))
            .Select(d => new NewRosterEntry(d.Name.Trim(), string.IsNullOrWhiteSpace(d.CarNumber) ? null : DriverNames.CarNumber(d.CarNumber), string.IsNullOrWhiteSpace(d.Team) ? null : d.Team.Trim())).ToList(),
        DisplaySeriesName = string.IsNullOrWhiteSpace(DisplaySeriesName) ? null : DisplaySeriesName.Trim(),
        ResultsFolder = string.IsNullOrWhiteSpace(ResultsFolder) ? null : ResultsFolder.Trim(),
    };

    private void BuildReview()
    {
        Issues.Clear();
        if (SelectedRules is null) { Issues.Add("Choose a ruleset."); CanCreate = false; return; }
        if (string.IsNullOrWhiteSpace(SeasonName)) Issues.Add("Enter a season name.");
        foreach (var i in RulesetValidator.Validate(SelectedRules.Rules, Events.Count))
            Issues.Add((i.IsError ? "Error: " : "Note: ") + i.Message);
        var dupes = Drivers.Where(d => d.Include && d.CarNumber.Length > 0).GroupBy(d => d.CarNumber).Where(g => g.Count() > 1).ToList();
        foreach (var g in dupes) Issues.Add($"Note: #{g.Key} is shared by {string.Join(", ", g.Select(x => x.Name))} (allowed; imports use the event-specific number).");
        CanCreate = !string.IsNullOrWhiteSpace(SeasonName) && !RulesetValidator.Validate(SelectedRules.Rules, Events.Count).Any(i => i.IsError);
        var fmt = RulesetValidator.FormatFor(SelectedRules.Rules, Events.Count);
        ReviewText =
            $"{SeasonName}\n{OfficialName} · {Year}\nRules: {SelectedRules.Name} ({SelectedRules.Kind})\n" +
            $"Schedule: {Events.Count} races ({fmt.RegularSeasonRaces} regular season{(fmt.PostseasonRaces > 0 ? $", {fmt.PostseasonRaces} postseason" : "")})\n" +
            $"Roster: {Drivers.Count(d => d.Include)} drivers (more are added automatically by imports, flagged for review)\n" +
            $"Results folder: {(string.IsNullOrWhiteSpace(ResultsFolder) ? "not set" : ResultsFolder)}";
    }

    [RelayCommand]
    private void Create()
    {
        BuildReview();
        if (!CanCreate) return;
        Season? created = null;
        if (Try(() => created = Seasons.CreateSeason(BuildRequest()), "Season created."))
        {
            Main.RefreshSeasonList(created!.Id);
            Main.SelectedSeason = Main.SeasonList.FirstOrDefault(s => s.Season.Id == created.Id);
            Main.Navigate("Dashboard");
        }
    }
}
