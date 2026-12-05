using NR2003.SeasonManager.Infrastructure.Catalog;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NR2003.SeasonManager.App.Controls;
using NR2003.SeasonManager.Core.Calculation;
using NR2003.SeasonManager.Core.Domain;

namespace NR2003.SeasonManager.App.ViewModels;

public sealed partial class DashboardViewModel(MainViewModel main) : PageViewModel(main)
{
    public override string Title => "Dashboard";

    [ObservableProperty] private string _seasonName = "";
    [ObservableProperty] private string _seriesName = "";
    [ObservableProperty] private string _racesText = "";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _leaderText = "—";
    [ObservableProperty] private string _leaderDetail = "";
    [ObservableProperty] private string? _leaderArt;
    [ObservableProperty] private string _nextRaceText = "—";
    [ObservableProperty] private string _nextRaceDetail = "";
    [ObservableProperty] private string _lastWinnerText = "—";
    [ObservableProperty] private string _lastWinnerDetail = "";
    [ObservableProperty] private string? _championText;
    [ObservableProperty] private string _phaseText = "";
    [ObservableProperty] private string _formatText = "";
    [ObservableProperty] private IReadOnlyList<ChartSeries>? _chart;
    [ObservableProperty] private int _chartMarker;
    [ObservableProperty] private bool _isDemo;
    [ObservableProperty] private string? _notes;
    public ObservableCollection<StandingRowVm> Top { get; } = [];
    public ObservableCollection<string> Alerts { get; } = [];

    public override void Load()
    {
        var s = Season!;
        var r = Result;
        SeasonName = s.Name;
        SeriesName = $"{s.SeriesName} · {s.Year}";
        IsDemo = s.IsDemo;
        Notes = s.Notes;
        Top.Clear();
        Alerts.Clear();
        if (r is null) { RacesText = "Calculation unavailable"; return; }

        RacesText = $"{r.CompletedRaces} of {r.Format.TotalRaces} races";
        Progress = r.Format.TotalRaces == 0 ? 0 : 100.0 * r.CompletedRaces / r.Format.TotalRaces;
        PhaseText = r.Current.Phase;
        FormatText = r.Rules.HasPostseason
            ? $"{r.Rules.Postseason!.DisplayName}: {r.Format.RegularSeasonRaces} regular-season races + {r.Format.PostseasonRaces} postseason races"
            : $"Full-season points, {r.Format.TotalRaces} races";

        var leader = r.Current.Rows.FirstOrDefault();
        if (leader is not null && r.CompletedRaces > 0)
        {
            LeaderText = leader.DriverName;
            LeaderDetail = $"{leader.Points:N0} pts · {leader.Wins} win(s)" + (r.Current.Rows.Count > 1 ? $" · +{r.Current.Rows[1].GapToLeader} over P2" : "");
            LeaderArt = Main.NumberArtPath(leader.DriverId);
        }
        else { LeaderText = "—"; LeaderDetail = "No races scored yet"; LeaderArt = null; }

        var schedule = Seasons.GetSchedule(s.Id);
        var scored = r.Races.Where(x => x.Scores.Count > 0).Select(x => x.RaceIndex).ToHashSet();
        var next = schedule.FirstOrDefault(e => !scored.Contains(e.RaceIndex));
        NextRaceText = next is null ? "Season complete" : $"Race {next.RaceIndex}: {next.EventName}";
        NextRaceDetail = next is null ? "" : $"{next.Track}{(next.Date is { } d ? " · " + d.ToString("MMM d") : "")}{(r.Format.IsPostseasonRace(next.RaceIndex) ? " · POSTSEASON" : "")}";

        var last = r.Races.Where(x => x.Scores.Count > 0).OrderBy(x => x.RaceIndex).LastOrDefault();
        if (last?.WinnerId is Guid w)
        {
            LastWinnerText = NameOf(w);
            LastWinnerDetail = $"Race {last.RaceIndex}: {last.Name}";
        }
        else { LastWinnerText = "—"; LastWinnerDetail = ""; }

        ChampionText = r.ChampionId is Guid c ? $"{NameOf(c)} — {r.ChampionExplanation}" : null;

        foreach (var row in r.Current.Rows.Take(12))
            Top.Add(new StandingRowVm(row, Main.Participant(row.DriverId)?.DefaultCarNumber ?? "", Main.NumberArtPath(row.DriverId), Main.Participant(row.DriverId)?.Team ?? "",
                r.Current.CutlineRank > 0 && row.Rank > r.Current.CutlineRank, r.Current.CutlineRank > 0 && row.Rank == r.Current.CutlineRank));

        // points progression of the current top 6
        var snaps = r.Snapshots.Where(x => x.AfterRaceIndex > 0).OrderBy(x => x.AfterRaceIndex).ToList();
        var ids = r.Current.Rows.Take(6).Select(x => x.DriverId).ToList();
        Chart = snaps.Count == 0 ? null : ids.Select((id, i) => new ChartSeries(NameOf(id), LineChart.Palette[i % LineChart.Palette.Length],
            snaps.Select(sn => (double)(sn.Rows.FirstOrDefault(x => x.DriverId == id)?.Points ?? 0)).ToList())).ToList();
        ChartMarker = r.Rules.HasPostseason ? r.Format.RegularSeasonRaces + 1 : 0;

        foreach (var p in r.Races.Where(x => x.Provisional))
            Alerts.Add($"Race {p.RaceIndex} is PROVISIONAL: {string.Join(" ", p.ProvisionalReasons)}");
        var review = Main.Participants.Count(p => p.Eligibility == EligibilityStatus.NeedsReview);
        if (review > 0) Alerts.Add($"{review} driver(s) need an eligibility decision (Driver Profiles).");
        if (Season is { } season)
        {
            var conflicts = Main.Participants.Count(p => Services.Catalog.Check(season.Series, season.Year, p.DisplayName, p.DefaultCarNumber, p.Team).NeedsAttention);
            if (conflicts > 0) Alerts.Add($"{conflicts} roster driver(s) pair a name and number differently from the {season.Year} number database — quick assign them in Drivers & Numbers › Season number check.");
        }
        foreach (var wmsg in r.Warnings) Alerts.Add(wmsg);
    }

    [RelayCommand] private void GoImport() => Main.Navigate("Import");
    [RelayCommand] private void GoStandings() => Main.Navigate("Standings");
    [RelayCommand] private void GoChase() => Main.Navigate("Chase");
}
