using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NR2003.SeasonManager.App.Controls;
using NR2003.SeasonManager.Core.Calculation;
using NR2003.SeasonManager.Core.Domain;
using NR2003.SeasonManager.Core.Rules;
using NR2003.SeasonManager.Infrastructure.Catalog;
using NR2003.SeasonManager.Infrastructure.Import;
using NR2003.SeasonManager.Infrastructure.Seasons;

namespace NR2003.SeasonManager.App.ViewModels;

public sealed record SnapshotChoice(StandingsSnapshot Snapshot, string Label)
{
    public override string ToString() => Label;
}

// =====================================================================================  Standings
public sealed partial class StandingsViewModel(MainViewModel main) : PageViewModel(main)
{
    public override string Title => "Standings";
    public ObservableCollection<SnapshotChoice> Snapshots { get; } = [];
    public ObservableCollection<StandingRowVm> Rows { get; } = [];
    [ObservableProperty] private SnapshotChoice? _selectedSnapshot;
    [ObservableProperty] private StandingRowVm? _selected;
    [ObservableProperty] private string _phaseText = "";
    [ObservableProperty] private string _cutlineText = "";
    [ObservableProperty] private bool _hasProvisional;
    [ObservableProperty] private string _filter = "";

    public override void Load()
    {
        Snapshots.Clear();
        if (Result is not { } r) return;
        foreach (var s in r.Snapshots.OrderByDescending(s => s.AfterRaceIndex))
            Snapshots.Add(new SnapshotChoice(s, s.AfterRaceIndex == 0 ? "Before the season" : $"After race {s.AfterRaceIndex} · {s.Phase}"));
        SelectedSnapshot = Snapshots.FirstOrDefault(s => s.Snapshot.AfterRaceIndex == r.Current.AfterRaceIndex) ?? Snapshots.FirstOrDefault();
        HasProvisional = r.Races.Any(x => x.Provisional);
    }

    partial void OnSelectedSnapshotChanged(SnapshotChoice? value) => Fill();
    partial void OnFilterChanged(string value) => Fill();

    private void Fill()
    {
        Rows.Clear();
        if (SelectedSnapshot?.Snapshot is not { } snap) return;
        PhaseText = snap.Phase;
        CutlineText = snap.CutlineRank > 0 ? $"Cutline after P{snap.CutlineRank}" : "";
        foreach (var row in snap.Rows)
        {
            if (Filter.Length > 0 && !row.DriverName.Contains(Filter, StringComparison.OrdinalIgnoreCase)) continue;
            var p = Main.Participant(row.DriverId);
            Rows.Add(new StandingRowVm(row, p?.DefaultCarNumber ?? "", Main.NumberArtPath(row.DriverId), p?.Team ?? "",
                snap.CutlineRank > 0 && row.Rank > snap.CutlineRank, snap.CutlineRank > 0 && row.Rank == snap.CutlineRank));
        }
    }

    [RelayCommand]
    private void ExportCsv()
    {
        if (SelectedSnapshot is null) return;
        var path = Main.Dialogs.SaveFile("Export standings", "CSV files (*.csv)|*.csv", $"{Season!.Name} standings after race {SelectedSnapshot.Snapshot.AfterRaceIndex}.csv");
        if (path is null) return;
        Try(() =>
        {
            var sb = new StringBuilder("rank,driver,car,points,gap,wins,top5,top10,starts,stage_points,laps_led,avg_finish,chase_status,tie_break\n");
            foreach (var r in SelectedSnapshot.Snapshot.Rows)
                sb.Append(Csv.Line(r.Rank, r.DriverName, Main.Participant(r.DriverId)?.DefaultCarNumber, r.Points, r.GapToLeader, r.Wins, r.Top5, r.Top10, r.Starts, r.StagePoints, r.LapsLed, r.AverageFinish.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture), r.ChaseStatusText, r.TieBreakNote)).Append('\n');
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }, "Standings exported.");
    }

    [RelayCommand]
    private void OpenDriver(StandingRowVm? row)
    {
        if ((row ?? Selected) is not { } r) return;
        var page = (DriverProfilesViewModel)Main.Page("Drivers");
        page.FocusDriverId = r.Row.DriverId;
        Main.Navigate("Drivers");
    }
}

// =====================================================================================  Chase / playoffs
public sealed record SeedRowVm(ChaseSeedResult Seed, string Driver, string? ArtPath)
{
    public string QualifiedBy => Seed.QualifiedBy switch
    {
        QualificationReason.RaceWin => "Win",
        QualificationReason.DashForCash => "Dash 4 Cash",
        QualificationReason.AutomaticTop => "Top in points",
        QualificationReason.Wildcard => "Wildcard",
        _ => "Points",
    };
}

public sealed record RoundDriverVm(RoundDriverResult R, string Driver, string? ArtPath, bool Advancing)
{
    public string StatusText => R.Status switch
    {
        ChaseStatus.LockedByWin => "Locked in (win)",
        ChaseStatus.AdvancingOnPoints => "Advancing on points",
        ChaseStatus.OnTheBubble => "On the bubble",
        ChaseStatus.BelowCutline => "Below cutline",
        ChaseStatus.Eliminated => "Eliminated",
        ChaseStatus.Champion => "CHAMPION",
        ChaseStatus.Finalist => "Finalist",
        _ => R.Status.ToString(),
    };
}

public sealed record RoundVm(RoundResult Round, IReadOnlyList<RoundDriverVm> Drivers)
{
    public string Header => $"{Round.Definition.Name} · races {Round.FirstRace}–{Round.LastRace} · {Round.State switch { RoundState.Complete => "complete", RoundState.InProgress => "in progress", _ => "not started" }}";
    public string Detail => $"{Round.Definition.Drivers} drivers start at {Round.Definition.ResetPoints:N0}";
}

public sealed partial class ChaseViewModel(MainViewModel main) : PageViewModel(main)
{
    public override string Title => "Chase / Playoffs";
    public ObservableCollection<SeedRowVm> Seeds { get; } = [];
    public ObservableCollection<RoundVm> Rounds { get; } = [];
    public ObservableCollection<string> Notes { get; } = [];
    public ObservableCollection<StandingRowVm> Field { get; } = [];
    [ObservableProperty] private bool _hasPostseason;
    [ObservableProperty] private bool _isProjection;
    [ObservableProperty] private string _formatText = "";
    [ObservableProperty] private string _championText = "";
    [ObservableProperty] private string _headline = "";

    public override void Load()
    {
        Seeds.Clear(); Rounds.Clear(); Notes.Clear(); Field.Clear();
        if (Result is not { } r) return;
        HasPostseason = r.Rules.HasPostseason;
        if (!HasPostseason)
        {
            FormatText = $"{r.Rules.Name}: there is no postseason. The champion is the driver with the most points after all {r.Format.TotalRaces} races.";
            ChampionText = r.ChampionId is Guid c0 ? $"Champion: {NameOf(c0)}. {r.ChampionExplanation}" : "";
            foreach (var n in r.Rules.Explanation.Split('\n')) Notes.Add(n);
            foreach (var row in r.Current.Rows.Take(10))
                Field.Add(new StandingRowVm(row, Main.Participant(row.DriverId)?.DefaultCarNumber ?? "", Main.NumberArtPath(row.DriverId), "", false, false));
            return;
        }
        var ps = r.Rules.Postseason!;
        FormatText = $"{ps.DisplayName} · {ps.FieldSize} drivers · last {r.Format.PostseasonRaces} races" +
                     (ps.IsElimination ? $" · rounds: {string.Join(" → ", ps.Rounds.Select(x => $"{x.Name} ({x.RaceCount})"))}" : "") +
                     $" · champion: {(ps.ChampionMode == ChampionMode.BestFinishAmongFinalists ? "best finish among finalists in the last race" : "most points after the last race")}";
        var chase = r.Chase;
        IsProjection = chase?.IsProjection ?? true;
        Headline = IsProjection
            ? $"PROJECTION: the field is set after race {r.Format.RegularSeasonRaces}. This is who would qualify if the regular season ended now."
            : r.IsSeasonComplete ? "Final" : $"Postseason in progress · {r.Current.Phase}";
        ChampionText = r.ChampionId is Guid c ? $"Champion: {NameOf(c)} — {r.ChampionExplanation}" : "";
        if (chase is not null)
        {
            foreach (var s in chase.Seeds.OrderBy(s => s.Seed)) Seeds.Add(new SeedRowVm(s, NameOf(s.DriverId), Main.NumberArtPath(s.DriverId)));
            foreach (var round in chase.Rounds)
            {
                var next = round.Index + 1 < ps.Rounds.Count ? ps.Rounds[round.Index + 1].Drivers : 0;
                Rounds.Add(new RoundVm(round, round.Drivers.OrderByDescending(d => d.Status == ChaseStatus.LockedByWin).ThenByDescending(d => d.Points)
                    .Select(d => new RoundDriverVm(d, NameOf(d.DriverId), Main.NumberArtPath(d.DriverId),
                        d.Status is ChaseStatus.LockedByWin or ChaseStatus.AdvancingOnPoints or ChaseStatus.Champion or ChaseStatus.Finalist)).ToList()));
            }
            foreach (var n in chase.Notes) Notes.Add(n);
        }
        if (Notes.Count == 0)
            foreach (var n in r.Rules.Explanation.Split('\n', StringSplitOptions.RemoveEmptyEntries)) Notes.Add(n);
        foreach (var row in r.Current.Rows.Where(x => x.IsChaseDriver || x.ChaseStatus is ChaseStatus.ProjectedIn or ChaseStatus.ProjectedOut).Take(30))
            Field.Add(new StandingRowVm(row, Main.Participant(row.DriverId)?.DefaultCarNumber ?? "", Main.NumberArtPath(row.DriverId), "", false, false));
    }
}

// =====================================================================================  Race Center
public sealed record RaceChoice(ScheduleEvent Event, RaceScoreSheet? Sheet)
{
    public override string ToString() => $"R{Event.RaceIndex} · {Event.EventName}{(Sheet is { Scores.Count: > 0 } ? Sheet.Provisional ? " · provisional" : "" : " · not run")}";
}

public sealed partial class RaceCenterViewModel(MainViewModel main) : PageViewModel(main)
{
    public override string Title => "Race Center";
    public ObservableCollection<RaceChoice> Races { get; } = [];
    public ObservableCollection<ScoreRowVm> Rows { get; } = [];
    public ObservableCollection<ScoringRevision> Revisions { get; } = [];
    public ObservableCollection<string> Provisional { get; } = [];
    [ObservableProperty] private RaceChoice? _selectedRace;
    [ObservableProperty] private ScoreRowVm? _selectedRow;
    [ObservableProperty] private ScoringRevision? _selectedRevision;
    [ObservableProperty] private string _header = "";
    [ObservableProperty] private string _sourceInfo = "";
    [ObservableProperty] private string _correctionReason = "";
    [ObservableProperty] private string _penaltyPoints = "";
    [ObservableProperty] private string _bonusPoints = "";
    [ObservableProperty] private bool _hasResults;
    public static RaceCenterViewModel? Last;

    public override void Load()
    {
        Last = this;
        var keep = SelectedRace?.Event.Id;
        Races.Clear();
        foreach (var e in Seasons.GetSchedule(Season!.Id))
            Races.Add(new RaceChoice(e, Result?.Races.FirstOrDefault(r => r.EventId == e.Id)));
        SelectedRace = Races.FirstOrDefault(r => r.Event.Id == keep)
                       ?? Races.LastOrDefault(r => r.Sheet is { Scores.Count: > 0 })
                       ?? Races.FirstOrDefault();
    }

    partial void OnSelectedRaceChanged(RaceChoice? value) => Fill();

    private void Fill()
    {
        Rows.Clear(); Revisions.Clear(); Provisional.Clear();
        var rc = SelectedRace;
        if (rc is null) return;
        var sheet = rc.Sheet;
        HasResults = sheet is { Scores.Count: > 0 };
        var phase = Result!.Format.IsPostseasonRace(rc.Event.RaceIndex) ? " · POSTSEASON" : "";
        Header = $"Race {rc.Event.RaceIndex}: {rc.Event.EventName} · {rc.Event.Track}{phase}";
        if (sheet is not null)
        {
            foreach (var s in sheet.Scores.OrderBy(s => s.OfficialPosition))
                Rows.Add(new ScoreRowVm(s, NameOf(s.DriverId), Main.NumberArtPath(s.DriverId, s.CarNumber)));
            foreach (var p in sheet.ProvisionalReasons) Provisional.Add(p);
        }
        foreach (var r in Seasons.GetRevisions(Season!.Id, rc.Event.Id).OrderByDescending(r => r.RevisionNumber)) Revisions.Add(r);
        var active = Revisions.FirstOrDefault(r => r.IsActive);
        var file = active?.ImportedFileId is Guid fid ? Seasons.GetImportedFiles(Season.Id).FirstOrDefault(f => f.Id == fid) : null;
        SourceInfo = active is null ? "No results imported for this race." :
            $"Active revision {active.RevisionNumber} · {active.Reason} · {active.CreatedUtc.ToLocalTime():g}" +
            (file is null ? " · manual correction" : $"\nSource: {Path.GetFileName(file.OriginalPath)} · SHA-256 {file.Sha256[..16]}… · {file.ParserFormat} · confidence {file.Confidence:P0}");
    }

    private void Correct(ResultCorrection c, string what)
    {
        if (SelectedRace is null) return;
        var reason = string.IsNullOrWhiteSpace(CorrectionReason) ? what : CorrectionReason.Trim();
        if (Try(() => Services.Imports.ApplyCorrection(Season!.Id, SelectedRace.Event.Id, [c], reason), $"{what}: new revision saved and standings recalculated."))
            CorrectionReason = "";
    }

    [RelayCommand] private void ToggleDq() { if (SelectedRow is { } r) Correct(new ResultCorrection { DriverId = r.Score.DriverId, Disqualified = !r.Score.Disqualified }, r.Score.Disqualified ? $"DQ lifted for {r.Driver}" : $"{r.Driver} disqualified"); }
    [RelayCommand] private void ToggleEligible() { if (SelectedRow is { } r) Correct(new ResultCorrection { DriverId = r.Score.DriverId, EligibleOverride = !r.Score.PointsEligible, EligibilityReason = CorrectionReason }, $"{r.Driver} points eligibility for this race set to {(!r.Score.PointsEligible ? "eligible" : "not eligible")}"); }
    [RelayCommand] private void ToggleFastestLap() { if (SelectedRow is { } r) Correct(new ResultCorrection { DriverId = r.Score.DriverId, FastestLap = r.Score.FastestLapPoints == 0 }, $"Fastest lap for {r.Driver}"); }
    [RelayCommand] private void ToggleLedLap() { if (SelectedRow is { } r) Correct(new ResultCorrection { DriverId = r.Score.DriverId, LedLap = r.Score.LedLapBonus == 0 }, $"Led-a-lap bonus for {r.Driver}"); }
    [RelayCommand] private void ToggleMostLed() { if (SelectedRow is { } r) Correct(new ResultCorrection { DriverId = r.Score.DriverId, MostLapsLed = r.Score.MostLapsLedBonus == 0 }, $"Most-laps-led bonus for {r.Driver}"); }

    [RelayCommand]
    private void AddPenalty()
    {
        if (SelectedRow is not { } r || SelectedRace is null || !int.TryParse(PenaltyPoints, out var pts) || pts <= 0) { Error = "Select a driver and enter the points to deduct."; return; }
        if (Try(() => Seasons.AddPenalty(Season!.Id, r.Score.DriverId, SelectedRace.Event.RaceIndex, pts, false, false, string.IsNullOrWhiteSpace(CorrectionReason) ? "Penalty" : CorrectionReason.Trim()), $"{pts}-point penalty recorded for {r.Driver}."))
            PenaltyPoints = "";
    }

    [RelayCommand]
    private void AddBonus()
    {
        if (SelectedRow is not { } r || SelectedRace is null || !int.TryParse(BonusPoints, out var pts) || pts == 0) { Error = "Select a driver and enter bonus points (negative allowed)."; return; }
        if (Try(() => Seasons.AddBonus(Season!.Id, r.Score.DriverId, SelectedRace.Event.RaceIndex, pts, string.IsNullOrWhiteSpace(CorrectionReason) ? "Manual adjustment" : CorrectionReason.Trim()), $"{pts:+0;-0} points recorded for {r.Driver}."))
            BonusPoints = "";
    }

    [RelayCommand]
    private void ActivateRevision()
    {
        if (SelectedRevision is null || SelectedRace is null || SelectedRevision.IsActive) return;
        Try(() => Services.Imports.ActivateRevision(Season!.Id, SelectedRace.Event.Id, SelectedRevision.Id), $"Revision {SelectedRevision.RevisionNumber} is now active; standings recalculated.");
    }

    [RelayCommand]
    private void RemoveResults()
    {
        if (SelectedRace is null || !HasResults) return;
        if (!Main.Dialogs.Confirm("Remove results", $"Remove the results of race {SelectedRace.Event.RaceIndex}? Revisions stay in the audit history; standings are recalculated.")) return;
        Try(() => Services.Imports.RemoveResults(Season!.Id, SelectedRace.Event.Id, "Removed by user"), "Results removed.");
    }

    [RelayCommand]
    private void ViewSource()
    {
        if (SelectedRace is null) return;
        var html = Services.Imports.GetSourceHtml(Season!.Id, SelectedRace.Event.Id);
        if (html is null) { Status = "No stored source file for this race."; return; }
        var tmp = Path.Combine(Path.GetTempPath(), $"nr2003sm_race{SelectedRace.Event.RaceIndex}_source.html");
        File.WriteAllText(tmp, html);
        Try(() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(tmp) { UseShellExecute = true }));
    }

    [RelayCommand] private void Reimport() => Main.Navigate("Import");
}

// =====================================================================================  Driver profiles
public sealed record DriverListItem(Participant P, int Rank, int Points, string? ArtPath)
{
    public string Name => P.DisplayName;
    public string Number => P.DefaultCarNumber is { } n ? "#" + n : "";
    public string Eligibility => P.Eligibility switch { EligibilityStatus.Eligible => "", EligibilityStatus.Ineligible => "Not eligible", _ => "Needs review" };
}

public sealed record DriverRaceVm(int Race, string Event, string Car, string Pos, string Status, string Led, int Points, string Notes);

public sealed partial class DriverProfilesViewModel(MainViewModel main) : PageViewModel(main)
{
    public override string Title => "Driver Profiles";
    public ObservableCollection<DriverListItem> Drivers { get; } = [];
    public ObservableCollection<DriverRaceVm> RaceLog { get; } = [];
    public ObservableCollection<NumberAssociation> CareerNumbers { get; } = [];
    public ObservableCollection<KeyValueVm> Stats { get; } = [];
    public IReadOnlyList<string> EligibilityChoices { get; } = ["Eligible", "Needs review", "Not eligible"];
    public Guid? FocusDriverId { get; set; }

    [ObservableProperty] private DriverListItem? _selected;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string? _artPath;
    [ObservableProperty] private string _editName = "";
    [ObservableProperty] private string _editNumber = "";
    [ObservableProperty] private string _editTeam = "";
    [ObservableProperty] private string _editEligibility = "Eligible";
    [ObservableProperty] private bool _editChaseIneligible;
    [ObservableProperty] private bool _editAttemptWaiver;
    [ObservableProperty] private int _editDashForCash;
    [ObservableProperty] private string _aliases = "";
    [ObservableProperty] private string _newAlias = "";
    [ObservableProperty] private IReadOnlyList<ChartSeries>? _chart;
    [ObservableProperty] private string _artSource = "";
    [ObservableProperty] private bool _showDashForCash;

    public override void Load()
    {
        var keep = FocusDriverId ?? Selected?.P.DriverId;
        FocusDriverId = null;
        Drivers.Clear();
        var rows = Result?.Current.Rows.ToDictionary(r => r.DriverId) ?? new();
        ShowDashForCash = Result?.Rules.Postseason?.DashForCashCountsTowardEntry == true;
        foreach (var p in Main.Participants
                     .Where(p => Search.Length == 0 || p.DisplayName.Contains(Search, StringComparison.OrdinalIgnoreCase) || p.DefaultCarNumber == Search.TrimStart('#'))
                     .OrderBy(p => rows.TryGetValue(p.DriverId, out var r) ? r.Rank : 9999))
            Drivers.Add(new DriverListItem(p, rows.TryGetValue(p.DriverId, out var r) ? r.Rank : 0, rows.TryGetValue(p.DriverId, out var r2) ? r2.Points : 0, Main.NumberArtPath(p.DriverId)));
        Selected = Drivers.FirstOrDefault(d => d.P.DriverId == keep) ?? Drivers.FirstOrDefault();
    }

    partial void OnSearchChanged(string value) => Load();
    partial void OnSelectedChanged(DriverListItem? value) => Fill();

    private void Fill()
    {
        RaceLog.Clear(); CareerNumbers.Clear(); Stats.Clear();
        if (Selected is not { } d || Result is not { } r) return;
        var p = d.P;
        EditName = p.DisplayName;
        EditNumber = p.DefaultCarNumber ?? "";
        EditTeam = p.Team ?? "";
        EditEligibility = p.Eligibility switch { EligibilityStatus.Eligible => "Eligible", EligibilityStatus.Ineligible => "Not eligible", _ => "Needs review" };
        EditChaseIneligible = p.ChaseIneligible;
        EditAttemptWaiver = p.AttemptWaiver;
        EditDashForCash = p.DashForCashWins;
        ArtPath = Main.NumberArtPath(p.DriverId);
        var art = p.DefaultCarNumber is { } num ? Services.NumberLogos.Get(new(Season!.Series, Season.Year, p.DisplayName, num, p.Team, p.DriverKey)) : null;
        ArtSource = art is null ? "No car number set" : art.Description;

        var row = r.Current.Rows.FirstOrDefault(x => x.DriverId == p.DriverId);
        if (row is not null)
        {
            Stats.Add(new("Rank", $"P{row.Rank}"));
            Stats.Add(new("Points", row.Points.ToString("N0")));
            Stats.Add(new("Wins", row.Wins.ToString()));
            Stats.Add(new("Top 5 / Top 10", $"{row.Top5} / {row.Top10}"));
            Stats.Add(new("Starts", row.Starts.ToString()));
            Stats.Add(new("Avg finish", row.Starts == 0 ? "–" : row.AverageFinish.ToString("0.0")));
            Stats.Add(new("Laps led", row.LapsLed.ToString("N0")));
            Stats.Add(new("Stage points", row.StagePoints.ToString()));
            Stats.Add(new("DNFs", row.Dnfs.ToString()));
            if (row.ChaseStatusText.Length > 0) Stats.Add(new("Postseason", row.ChaseStatusText));
        }
        var schedule = Seasons.GetSchedule(Season!.Id).ToDictionary(e => e.Id);
        foreach (var sheet in r.Races.Where(x => x.Scores.Count > 0).OrderBy(x => x.RaceIndex))
        {
            var s = sheet.Scores.FirstOrDefault(x => x.DriverId == p.DriverId);
            if (s is null) continue;
            RaceLog.Add(new DriverRaceVm(sheet.RaceIndex, schedule.TryGetValue(sheet.EventId, out var ev) ? ev.EventName : sheet.Name, s.CarNumber,
                s.Disqualified ? "DQ" : s.OfficialPosition.ToString(), s.Status, s.LapsLed?.ToString() ?? "?", s.Total, string.Join(" ", s.Notes)));
        }
        var snaps = r.Snapshots.Where(x => x.AfterRaceIndex > 0).OrderBy(x => x.AfterRaceIndex).ToList();
        Chart = snaps.Count == 0 ? null :
        [
            new ChartSeries("Points", LineChart.Palette[0], snaps.Select(x => (double)(x.Rows.FirstOrDefault(y => y.DriverId == p.DriverId)?.Points ?? 0)).ToList()),
        ];
        foreach (var a in Services.Catalog.ForDriver(p.DriverKey).OrderByDescending(a => a.Year).ThenBy(a => a.Series).Take(60)) CareerNumbers.Add(a);
        Aliases = string.Join(", ", Seasons.GetAliases([p.DriverId]).Select(a => a.Alias).Distinct());
    }

    [RelayCommand]
    private void Save()
    {
        if (Selected is not { } d) return;
        var updated = d.P with
        {
            DisplayName = EditName.Trim(),
            DefaultCarNumber = string.IsNullOrWhiteSpace(EditNumber) ? null : DriverNames.CarNumber(EditNumber),
            Team = string.IsNullOrWhiteSpace(EditTeam) ? null : EditTeam.Trim(),
            Eligibility = EditEligibility switch { "Eligible" => EligibilityStatus.Eligible, "Not eligible" => EligibilityStatus.Ineligible, _ => EligibilityStatus.NeedsReview },
            ChaseIneligible = EditChaseIneligible,
            AttemptWaiver = EditAttemptWaiver,
            DashForCashWins = Math.Max(0, EditDashForCash),
        };
        FocusDriverId = d.P.DriverId;
        Try(() => Seasons.UpdateParticipant(updated, "Edited in Driver Profiles"), "Driver saved; standings recalculated.");
    }

    [RelayCommand]
    private void AddAlias()
    {
        if (Selected is not { } d || string.IsNullOrWhiteSpace(NewAlias)) return;
        FocusDriverId = d.P.DriverId;
        if (Try(() => Seasons.AddAlias(d.P.DriverId, NewAlias.Trim()), $"Alias '{NewAlias.Trim()}' saved: future imports match it automatically.")) { NewAlias = ""; Fill(); }
    }

    [RelayCommand]
    private void InstallArt()
    {
        if (Selected is not { } d || d.P.DefaultCarNumber is null) { Error = "Set a car number first."; return; }
        var file = Main.Dialogs.OpenFile("Choose your licensed number artwork (PNG with transparency recommended)", "Images (*.png;*.jpg)|*.png;*.jpg");
        if (file is null) return;
        FocusDriverId = d.P.DriverId;
        if (Try(() => Services.NumberLogos.InstallUserArt(new(Season!.Series, Season.Year, d.P.DisplayName, d.P.DefaultCarNumber, d.P.Team, d.P.DriverKey), file), "Your artwork is now used for this driver/number/season."))
            Load();
    }

    [RelayCommand]
    private void RemoveArt()
    {
        if (Selected is not { } d || d.P.DefaultCarNumber is null) return;
        FocusDriverId = d.P.DriverId;
        Try(() => Services.NumberLogos.RemoveUserArt(new(Season!.Series, Season.Year, d.P.DisplayName, d.P.DefaultCarNumber, d.P.Team, d.P.DriverKey)), "Reverted to generated artwork.");
        Load();
    }

    [RelayCommand]
    private void RemoveDriver()
    {
        if (Selected is not { } d) return;
        if (!Main.Dialogs.Confirm("Remove driver", $"Remove {d.Name} from this season's roster? Drivers with imported results cannot be removed (correct the race instead).")) return;
        Try(() => Seasons.RemoveParticipant(Season!.Id, d.P.Id), "Driver removed.");
    }
}
