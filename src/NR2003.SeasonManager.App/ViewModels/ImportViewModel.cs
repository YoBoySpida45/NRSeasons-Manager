using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NR2003.SeasonManager.Core.Calculation;
using NR2003.SeasonManager.Infrastructure.Import;
using NR2003.SeasonManager.Infrastructure.Seasons;

namespace NR2003.SeasonManager.App.ViewModels;

public sealed record MatchOption(string Label, Guid? DriverId, bool IsNew, bool AcceptSuggestion = false)
{
    public override string ToString() => Label;
}

public sealed partial class ImportDriverRowVm : ObservableObject
{
    public required ImportRowPreview Preview { get; init; }
    public int Row => Preview.Row.RowNumber;
    public string Pos => Preview.Row.Position?.ToString() ?? "?";
    public string Car => Preview.Row.CarNumber;
    public string RawName => Preview.Row.DriverName;
    public string MatchKind => Preview.Match.Best.Kind.ToString();
    public string Reason => Preview.Match.Best.Reason;
    public double Confidence => Preview.Match.Best.Confidence;
    public bool NeedsReview => Preview.Match.NeedsReview;
    public string Warnings => string.Join(" ", Preview.Match.Warnings);
    public IReadOnlyList<MatchOption> Options { get; init; } = [];
    [ObservableProperty] private MatchOption? _choice;
    // bonus data entry
    [ObservableProperty] private int? _stage1;
    [ObservableProperty] private int? _stage2;
    [ObservableProperty] private bool _fastestLap;
    [ObservableProperty] private bool _disqualified;
    public string Laps => Preview.Row.Laps?.ToString() ?? "–";
    public string Led => Preview.Row.LapsLed?.ToString() ?? "?";
    public string Status => Preview.Row.Status;
    public int PreviewPoints => Preview.PreviewScore?.Total ?? 0;
    public string PreviewBreakdown => Preview.PreviewScore is { } s ? new ScoreRowVm(s, RawName, null).Breakdown : "";
}

public sealed record SampleFile(string Name, string ResourceName)
{
    public override string ToString() => Name;
}

public sealed record DetectedFile(string Path, string Name, DateTime Modified, bool AlreadyImported)
{
    public string Label => $"{Name} · {Modified:g}{(AlreadyImported ? " · already imported" : "")}";
}

public sealed partial class ImportViewModel(MainViewModel main) : PageViewModel(main)
{
    public override string Title => "Import Results";
    public static readonly string[] StepNames = ["Race", "File", "Parse check", "Drivers", "Bonus data", "Duplicates", "Points preview", "Done"];
    public IReadOnlyList<WizardStepVm> Steps => WizardStepVm.For(StepNames, Step);

    public ObservableCollection<ScheduleEvent> Events { get; } = [];
    public ObservableCollection<SampleFile> Samples { get; } = [];
    public ObservableCollection<DetectedFile> Detected { get; } = [];
    public ObservableCollection<TableCandidate> Candidates { get; } = [];
    public ObservableCollection<ParseIssue> Issues { get; } = [];
    public ObservableCollection<ImportDriverRowVm> DriverRows { get; } = [];
    public ObservableCollection<ScoreRowVm> PreviewRows { get; } = [];
    public ObservableCollection<string> Messages { get; } = [];
    public ObservableCollection<string> PreviewWarnings { get; } = [];

    [ObservableProperty] private int _step;
    [ObservableProperty] private ScheduleEvent? _selectedEvent;
    [ObservableProperty] private string _filePath = "";
    [ObservableProperty] private SampleFile? _selectedSample;
    [ObservableProperty] private ImportPreview? _preview;
    [ObservableProperty] private string _parseSummary = "";
    [ObservableProperty] private bool _parseOk;
    [ObservableProperty] private bool _stagesKnown;
    [ObservableProperty] private bool _fastestLapKnown;
    [ObservableProperty] private bool _lapsLedUnknown;
    [ObservableProperty] private bool _needsBonusData;
    [ObservableProperty] private string _bonusHelp = "";
    [ObservableProperty] private string _duplicateText = "No duplicate: this file has not been imported into this season.";
    [ObservableProperty] private bool _hasDuplicate;
    [ObservableProperty] private ImportMode _mode = ImportMode.New;
    [ObservableProperty] private bool _modeReplace;
    [ObservableProperty] private bool _modeReassign;
    [ObservableProperty] private string _reason = "Imported NR2003 HTML results";
    [ObservableProperty] private string _doneText = "";
    [ObservableProperty] private bool _committed;
    [ObservableProperty] private string _newDriverEligibility = "Needs review";
    public IReadOnlyList<string> EligibilityChoices { get; } = ["Needs review", "Eligible", "Not eligible"];
    private byte[]? _bytes;
    private string _sourceName = "";

    public string StepTitle => $"Step {Step + 1} of {StepNames.Length}: {StepNames[Step]}";
    public bool CanGoBack => Step > 0 && !Committed;
    public bool CanGoNext => Step switch
    {
        0 => SelectedEvent is not null,
        1 => _bytes is not null,
        2 => ParseOk,
        5 => !HasDuplicate || ModeReplace || ModeReassign,
        6 => false,
        7 => false,
        _ => true,
    };

    public override void Load()
    {
        var keep = SelectedEvent?.Id;
        Events.Clear();
        foreach (var e in Seasons.GetSchedule(Season!.Id)) Events.Add(e);
        var scored = Result?.Races.Where(r => r.Scores.Count > 0).Select(r => r.EventId).ToHashSet() ?? [];
        SelectedEvent = Events.FirstOrDefault(e => e.Id == keep) ?? Events.FirstOrDefault(e => !scored.Contains(e.Id)) ?? Events.FirstOrDefault();
        if (Samples.Count == 0)
            foreach (var n in typeof(ImportService).Assembly.GetManifestResourceNames().Where(n => n.StartsWith("Samples.", StringComparison.Ordinal) && n.EndsWith(".html", StringComparison.Ordinal)).Order())
                Samples.Add(new SampleFile(n["Samples.".Length..], n));
        ScanFolder();
        Raise();
    }

    private void Raise()
    {
        OnPropertyChanged(nameof(StepTitle));
        OnPropertyChanged(nameof(Steps));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoNext));
    }

    partial void OnStepChanged(int value) => Raise();
    partial void OnSelectedEventChanged(ScheduleEvent? value) { Raise(); _preview = null; }
    partial void OnModeReplaceChanged(bool value) { if (value) ModeReassign = false; Raise(); }
    partial void OnModeReassignChanged(bool value) { if (value) ModeReplace = false; Raise(); }

    [RelayCommand]
    private void ScanFolder()
    {
        Detected.Clear();
        var folder = Season?.ResultsFolder ?? Services.Settings.Current.DefaultResultsFolder;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
        var known = Seasons.GetImportedFiles(Season!.Id).Select(f => f.Sha256).ToHashSet();
        foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*.htm*").OrderByDescending(f => f.LastWriteTime).Take(25))
        {
            bool imported;
            try { imported = known.Contains(ImportService.Sha256Hex(File.ReadAllBytes(f.FullName))); } catch { imported = false; }
            Detected.Add(new DetectedFile(f.FullName, f.Name, f.LastWriteTime, imported));
        }
    }

    [RelayCommand]
    private void Browse()
    {
        var p = Main.Dialogs.OpenFile("Choose an NR2003 race results HTML export", "HTML files (*.htm;*.html)|*.htm;*.html|All files (*.*)|*.*", Season?.ResultsFolder);
        if (p is not null) UseFile(p);
    }

    [RelayCommand] private void UseDetected(DetectedFile? f) { if (f is not null) UseFile(f.Path); }

    [RelayCommand]
    private void UseSample()
    {
        if (SelectedSample is null) return;
        using var s = typeof(ImportService).Assembly.GetManifestResourceStream(SelectedSample.ResourceName)!;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        _bytes = ms.ToArray();
        _sourceName = "SYNTHETIC sample: " + SelectedSample.Name;
        FilePath = _sourceName;
        Status = "Loaded a SYNTHETIC sample export (test data, not a real race).";
        Raise();
    }

    public void UseFile(string path)
    {
        Try(() =>
        {
            _bytes = File.ReadAllBytes(path);
            _sourceName = path;
            FilePath = path;
        });
        Raise();
    }

    public void LoadBytes(byte[] bytes, string name)
    {
        _bytes = bytes;
        _sourceName = name;
        FilePath = name;
        Raise();
    }

    [RelayCommand]
    private void Next()
    {
        if (!CanGoNext) return;
        if (Step == 1 && !RunPreview()) return;
        if (Step == 2) BuildDriverRows();
        if (Step == 3) BuildBonusStep();
        if (Step == 4) BuildDuplicateStep();
        if (Step == 5) BuildPointsPreview();
        Step++;
        if (Step == 3 && DriverRows.Count == 0) BuildDriverRows();
    }

    [RelayCommand] private void Back() { if (CanGoBack) Step--; }

    [RelayCommand]
    private void Restart()
    {
        Step = 0;
        _bytes = null;
        FilePath = "";
        Preview = null;
        Committed = false;
        DriverRows.Clear();
        PreviewRows.Clear();
        Messages.Clear();
        Load();
    }

    private bool RunPreview()
    {
        Candidates.Clear();
        Issues.Clear();
        return Try(() =>
        {
            Preview = Services.Imports.Preview(Season!.Id, SelectedEvent!.Id, _bytes!, _sourceName);
            foreach (var c in Preview.Parsed.Candidates) Candidates.Add(c);
            foreach (var i in Preview.Parsed.Issues) Issues.Add(i);
            foreach (var e in Preview.Errors.Where(e => Preview.Parsed.Errors.All(p => p.Message != e))) Issues.Add(new ParseIssue("import", e, true));
            ParseOk = Preview.Parsed.Success;
            var p = Preview.Parsed;
            ParseSummary = p.Success
                ? $"Recognised {p.FormatName} · {p.Rows.Count} finishers · confidence {p.Confidence:P0}{(p.TotalLaps is int l ? $" · {l} laps" : "")}{(p.Track is { } t ? $" · {t}" : "")}{(p.HasLapsLed ? "" : " · NO laps-led column")}"
                : "This file cannot be imported: " + string.Join(" ", p.Errors.Select(e => e.Message));
        });
    }

    private void BuildDriverRows()
    {
        DriverRows.Clear();
        if (Preview is null) return;
        var roster = Main.Participants;
        foreach (var r in Preview.Rows)
        {
            var opts = new List<MatchOption>();
            var best = r.Match.Best;
            if (best.DriverId is Guid id) opts.Add(new MatchOption($"✓ {best.DisplayName} ({best.Kind})", id, false));
            opts.Add(new MatchOption(best.Kind == MatchKind.Catalog ? $"+ New: {best.DisplayName} (historical catalog)" : $"+ New driver: {r.Row.DriverName}", null, true));
            foreach (var c in r.Match.Candidates.Where(c => c.DriverId is not null && c.DriverId != best.DriverId))
                opts.Add(new MatchOption($"? {c.DisplayName} — {c.Reason}", c.DriverId, false, AcceptSuggestion: true));
            foreach (var p in roster.Where(p => opts.All(o => o.DriverId != p.DriverId)))
                opts.Add(new MatchOption($"{p.DisplayName} #{p.DefaultCarNumber}", p.DriverId, false));
            DriverRows.Add(new ImportDriverRowVm { Preview = r, Options = opts, Choice = opts[0] });
        }
    }

    private void BuildBonusStep()
    {
        if (Preview is null) return;
        var needStages = Preview.RulesUseStages;
        var needFast = Preview.RulesUseFastestLap;
        var needLed = Preview.RulesUseLapLeaderBonuses && !Preview.Parsed.HasLapsLed;
        NeedsBonusData = needStages || needFast || needLed;
        LapsLedUnknown = needLed;
        var parts = new List<string>();
        if (needStages) parts.Add("This ruleset awards STAGE points, which NR2003 does not export. Enter each driver's stage finishing positions below (top 10 score), or leave 'Stage results known' unticked to score the race as PROVISIONAL.");
        if (needFast) parts.Add("This ruleset awards a FASTEST-LAP point. Tick the driver, or leave 'Fastest lap known' unticked (provisional).");
        if (needLed) parts.Add("The export has no laps-led column, so lap-leader bonuses cannot be verified: the race winner is credited with leading a lap; other bonuses stay provisional until corrected in Race Center.");
        if (!NeedsBonusData) parts.Add("No extra data is needed for this ruleset: finishing order and laps led come straight from the export.");
        BonusHelp = string.Join("\n\n", parts);
    }

    private void BuildDuplicateStep()
    {
        if (Preview is null) return;
        HasDuplicate = Preview.Duplicate != DuplicateStatus.New;
        DuplicateText = Preview.DuplicateMessage ?? "No duplicate: this file has not been imported into this season and the race has no results yet.";
        ModeReplace = false;
        ModeReassign = false;
        Raise();
    }

    private void BuildPointsPreview()
    {
        PreviewRows.Clear();
        PreviewWarnings.Clear();
        if (Preview?.PointsPreview is { } sheet)
            foreach (var s in sheet.Scores.OrderBy(s => s.OfficialPosition))
            {
                var row = Preview.Rows.FirstOrDefault(r => r.PreviewDriverId == s.DriverId);
                PreviewRows.Add(new ScoreRowVm(s, row?.Row.DriverName ?? NameOf(s.DriverId), null));
            }
        foreach (var w in Preview?.Warnings ?? []) PreviewWarnings.Add(w);
        if (NeedsBonusData) PreviewWarnings.Insert(0, "Stage / fastest-lap / manual lap-leader entries from step 5 are applied when you commit; this preview shows finishing and export-derived points.");
    }

    private ImportDecisions BuildDecisions()
    {
        var rows = new Dictionary<int, RowDecision>();
        foreach (var d in DriverRows)
        {
            var c = d.Choice;
            rows[d.Row] = new RowDecision
            {
                MapToDriverId = c is { IsNew: false, AcceptSuggestion: false } && c.DriverId != d.Preview.Match.Best.DriverId ? c.DriverId : null,
                ForceNewDriver = c?.IsNew == true && d.Preview.Match.Best.DriverId is not null,
                AcceptSuggestion = c?.AcceptSuggestion == true,
                Stage1Position = StagesKnown ? d.Stage1 : null,
                Stage2Position = StagesKnown ? d.Stage2 : null,
                FastestLap = FastestLapKnown && d.FastestLap,
                Disqualified = d.Disqualified,
            };
            if (c is { AcceptSuggestion: true, DriverId: Guid sid })
                rows[d.Row] = rows[d.Row] with { AcceptSuggestion = false, MapToDriverId = sid };
        }
        return new ImportDecisions
        {
            Mode = ModeReassign ? ImportMode.ReassignFromOtherEvent : ModeReplace ? ImportMode.ReplaceWithRevision : ImportMode.New,
            Rows = rows,
            StagesKnown = StagesKnown,
            FastestLapKnown = FastestLapKnown,
            NewDriverEligibility = NewDriverEligibility switch { "Eligible" => EligibilityStatus.Eligible, "Not eligible" => EligibilityStatus.Ineligible, _ => EligibilityStatus.NeedsReview },
            Reason = string.IsNullOrWhiteSpace(Reason) ? "Imported NR2003 HTML results" : Reason.Trim(),
        };
    }

    [RelayCommand]
    private void Commit()
    {
        if (Preview is null) return;
        Messages.Clear();
        ImportCommitResult? res = null;
        if (Try(() => res = Services.Imports.Commit(Preview, BuildDecisions())))
        {
            Committed = true;
            var sheet = res!.Result.Races.FirstOrDefault(r => r.EventId == Preview.EventId);
            DoneText = $"Race {Preview.RaceIndex} imported as revision {res.RevisionNumber}. " +
                       (sheet?.WinnerId is Guid w ? $"Winner: {Main.DriverName(w)}. " : "") +
                       $"The championship was recalculated ({res.Result.CompletedRaces} races scored).";
            foreach (var m in res.Messages) Messages.Add(m);
            if (sheet?.Provisional == true) Messages.Insert(0, "This race is PROVISIONAL until the missing data is entered (Race Center).");
            Step = 7;
            Main.SetStatus($"Imported race {Preview.RaceIndex}.");
        }
    }

    [RelayCommand] private void GoRaceCenter() => Main.Navigate("Race");
    [RelayCommand] private void GoStandings() => Main.Navigate("Standings");
}
