using NR2003.SeasonManager.Core.Calculation;

namespace NR2003.SeasonManager.App.ViewModels;

/// <summary>One chip in a wizard's step header: done, current or upcoming.</summary>
public sealed record WizardStepVm(int Number, string Name, bool IsDone, bool IsCurrent)
{
    public string Label => IsDone ? $"✓ {Name}" : $"{Number}. {Name}";

    public static IReadOnlyList<WizardStepVm> For(IReadOnlyList<string> names, int current) =>
        names.Select((n, i) => new WizardStepVm(i + 1, n, i < current, i == current)).ToList();
}

public sealed record StandingRowVm(StandingRow Row, string CarNumber, string? ArtPath, string Team, bool BelowCut, bool IsCutline)
{
    public int Rank => Row.Rank;
    public string Driver => Row.DriverName;
    public int Points => Row.Points;
    public string ChaseText => Row.ChaseStatusText;
    public string? Note => Row.TieBreakNote;
    public string EligibilityText => Row.PointsEligible ? "" : "Not points-eligible";
}

public sealed record ScoreRowVm(DriverRaceScore Score, string Driver, string? ArtPath)
{
    public int Pos => Score.OfficialPosition;
    public int AsRun => Score.FinishPosition;
    public string Car => Score.CarNumber;
    public string Status => Score.Disqualified ? "DQ" : Score.Status;
    public string Laps => Score.LapsCompleted?.ToString() ?? "–";
    public string Led => Score.LapsLed?.ToString() ?? "?";
    public string Stage => Score.StagePoints == 0 ? "" : Score.StagePoints.ToString();
    public string Bonus => (Score.WinBonus + Score.LedLapBonus + Score.MostLapsLedBonus + Score.FastestLapPoints) is var b && b != 0 ? $"+{b}" : "";
    public string Adjust => (Score.ManualAdjustment + Score.PenaltyAdjustment) is var a && a != 0 ? a.ToString("+0;-0") : "";
    public int Total => Score.Total;
    public string Notes => string.Join(" · ", Score.Notes);
    public string Breakdown =>
        $"Finish {Score.BasePoints}" +
        (Score.WinBonus != 0 ? $" + win {Score.WinBonus}" : "") +
        (Score.LedLapBonus != 0 ? $" + led lap {Score.LedLapBonus}" : "") +
        (Score.MostLapsLedBonus != 0 ? $" + most led {Score.MostLapsLedBonus}" : "") +
        (Score.Stage1Points != 0 ? $" + stage 1 {Score.Stage1Points}" : "") +
        (Score.Stage2Points != 0 ? $" + stage 2 {Score.Stage2Points}" : "") +
        (Score.FastestLapPoints != 0 ? $" + fastest lap {Score.FastestLapPoints}" : "") +
        (Score.ManualAdjustment != 0 ? $" {Score.ManualAdjustment:+0;-0} manual" : "") +
        (Score.PenaltyAdjustment != 0 ? $" {Score.PenaltyAdjustment:+0;-0} penalty" : "") +
        $" = {Score.Total}";
}

public sealed record KeyValueVm(string Key, string Value, string? Hint = null);
