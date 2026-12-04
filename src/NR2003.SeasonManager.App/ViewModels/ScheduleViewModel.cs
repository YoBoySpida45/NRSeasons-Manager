using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NR2003.SeasonManager.Infrastructure.Seasons;

namespace NR2003.SeasonManager.App.ViewModels;

public sealed partial class ScheduleRowVm : ObservableObject
{
    public required ScheduleEvent Event { get; init; }
    public int Index => Event.RaceIndex;
    [ObservableProperty] private string _track = "";
    [ObservableProperty] private string _eventName = "";
    [ObservableProperty] private int? _laps;
    [ObservableProperty] private DateTime? _date;
    public string State { get; init; } = "";
    public string Winner { get; init; } = "";
    public string Phase { get; init; } = "";
    public bool IsScored { get; init; }
    public bool IsProvisional { get; init; }
    public bool Dirty => Track != Event.Track || EventName != Event.EventName || Laps != Event.Laps || (Date is { } d ? DateOnly.FromDateTime(d) : (DateOnly?)null) != Event.Date;
}

public sealed partial class ScheduleViewModel(MainViewModel main) : PageViewModel(main)
{
    public override string Title => "Schedule";
    public ObservableCollection<ScheduleRowVm> Rows { get; } = [];
    [ObservableProperty] private ScheduleRowVm? _selected;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _newTrack = "";
    [ObservableProperty] private string _newEvent = "";

    public override void Load()
    {
        Rows.Clear();
        var r = Result;
        var revs = Seasons.GetRevisions(Season!.Id).Where(x => x.IsActive).ToDictionary(x => x.EventId);
        foreach (var e in Seasons.GetSchedule(Season.Id))
        {
            var sheet = r?.Races.FirstOrDefault(x => x.EventId == e.Id);
            var scored = sheet is { Scores.Count: > 0 };
            var phase = r is null ? "" : r.Format.IsPostseasonRace(e.RaceIndex)
                ? (r.Rules.Postseason!.IsElimination && r.Format.RoundIndexFor(r.Rules, e.RaceIndex) is var ri && ri >= 0 ? r.Rules.Postseason.Rounds[ri].Name : "Postseason")
                : "Regular season";
            Rows.Add(new ScheduleRowVm
            {
                Event = e, Track = e.Track, EventName = e.EventName, Laps = e.Laps, Date = e.Date?.ToDateTime(TimeOnly.MinValue),
                IsScored = scored, IsProvisional = sheet?.Provisional == true,
                State = !scored ? "Not run" : sheet!.Provisional ? $"Provisional (rev {revs.GetValueOrDefault(e.Id)?.RevisionNumber})" : $"Scored (rev {revs.GetValueOrDefault(e.Id)?.RevisionNumber})",
                Winner = sheet?.WinnerId is Guid w ? NameOf(w) : "",
                Phase = phase,
            });
        }
        Summary = $"{Rows.Count} races · {Rows.Count(x => x.IsScored)} scored · {Rows.Count(x => x.IsProvisional)} provisional";
    }

    [RelayCommand]
    private void SaveChanges()
    {
        var dirty = Rows.Where(r => r.Dirty).ToList();
        if (dirty.Count == 0) { Status = "No changes to save."; return; }
        if (Try(() =>
        {
            foreach (var r in dirty)
                Seasons.UpdateEvent(r.Event with { Track = r.Track.Trim(), EventName = r.EventName.Trim(), Laps = r.Laps, Date = r.Date is { } d ? DateOnly.FromDateTime(d) : null });
        }, $"Saved {dirty.Count} race(s).")) Load();
    }

    [RelayCommand]
    private void AddRace()
    {
        var track = string.IsNullOrWhiteSpace(NewTrack) ? "TBD" : NewTrack.Trim();
        if (Try(() => Seasons.AddEvent(Season!.Id, new NewScheduleEvent(track, string.IsNullOrWhiteSpace(NewEvent) ? $"Race {Rows.Count + 1}" : NewEvent.Trim())), "Race added. Standings were recalculated for the new calendar length."))
        { NewTrack = NewEvent = ""; Load(); }
    }

    [RelayCommand]
    private void MoveUp() { if (Selected is { Index: > 1 } s) Move(s, s.Index - 1); }
    [RelayCommand]
    private void MoveDown() { if (Selected is { } s && s.Index < Rows.Count) Move(s, s.Index + 1); }

    private void Move(ScheduleRowVm s, int to)
    {
        var id = s.Event.Id;
        if (Try(() => Seasons.MoveEvent(Season!.Id, id, to), "Race moved; all standings were recalculated."))
        {
            Load();
            Selected = Rows.FirstOrDefault(r => r.Event.Id == id);
        }
    }

    [RelayCommand]
    private void Remove()
    {
        if (Selected is null) return;
        var msg = Selected.IsScored
            ? $"Race {Selected.Index} ({Selected.EventName}) has results. Remove the race AND its results? Standings will be recalculated."
            : $"Remove race {Selected.Index} ({Selected.EventName}) from the schedule?";
        if (!Main.Dialogs.Confirm("Remove race", msg)) return;
        if (Try(() => Seasons.RemoveEvent(Season!.Id, Selected.Event.Id, deleteResults: true), "Race removed.")) Load();
    }

    [RelayCommand]
    private void ExportCsv()
    {
        var path = Main.Dialogs.SaveFile("Export schedule", "CSV files (*.csv)|*.csv", $"{Season!.Name} schedule.csv");
        if (path is null) return;
        Try(() => File.WriteAllText(path, ScheduleCsv.Write(Seasons.GetSchedule(Season.Id))), "Schedule exported.");
    }

    [RelayCommand]
    private void ImportResults() => Main.Navigate("Import");
}
