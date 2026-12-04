using NR2003.SeasonManager.Core.Rules;

namespace NR2003.SeasonManager.Core.Calculation;

public readonly record struct RaceFinish(int RaceIndex, int Position, bool ChampionshipWin, bool RaceWin);

/// <summary>Mutable per-driver accumulator used inside a single calculation run only.</summary>
public sealed class DriverStats
{
    public required Guid DriverId { get; init; }
    public string Name { get; set; } = "";
    public int RegistrationOrder { get; set; }
    public bool PointsEligible { get; set; } = true;
    public bool ChaseIneligible { get; set; }
    public bool AttemptWaiver { get; set; }
    public int DashForCashWins { get; set; }

    /// <summary>Championship points (reset at Chase/round boundaries for qualifiers).</summary>
    public int Points { get; set; }
    /// <summary>Raw season total of every point scored, never reset.</summary>
    public int SeasonPoints { get; set; }
    public int RegularSeasonPoints { get; set; }
    public List<RaceFinish> Finishes { get; } = [];
    public int StagePoints { get; set; }
    public int LapsLed { get; set; }
    public int Dnfs { get; set; }
    public int LastRacePoints { get; set; }
    public bool HasProvisional { get; set; }

    public int Starts => Finishes.Count;
    public int RaceWins => Finishes.Count(f => f.RaceWin);
    public int ChampionshipWins => Finishes.Count(f => f.ChampionshipWin);
    public int ChampionshipWinsIn(int fromRace, int toRace) => Finishes.Count(f => f.ChampionshipWin && f.RaceIndex >= fromRace && f.RaceIndex <= toRace);
    public int Top5 => Finishes.Count(f => f.Position <= 5);
    public int Top10 => Finishes.Count(f => f.Position <= 10);
    public double AverageFinish => Finishes.Count == 0 ? 0 : Finishes.Average(f => f.Position);
}

/// <summary>Context for a tie-break comparison: which races count and the Chase seeds (if any).</summary>
public sealed record TieScope(int FromRace, int ToRace, IReadOnlyDictionary<Guid, int>? Seeds = null, string Label = "season")
{
    public static TieScope Season(int toRace) => new(1, toRace);
}

public static class TieBreaker
{
    public static string Describe(TieBreakMethod m) => m switch
    {
        TieBreakMethod.MostWins => "most wins",
        TieBreakMethod.FinishCountback => "count-back of finishes (most 2nds, then 3rds, …)",
        TieBreakMethod.BestFinishInMostRecentRace => "better finish in the most recent race either driver started",
        TieBreakMethod.BestFinishInRound => "best single finish in the round",
        TieBreakMethod.EarliestBestFinishInRound => "earlier race in which that best finish was achieved",
        TieBreakMethod.HigherChaseSeed => "higher Chase seed",
        TieBreakMethod.RegistrationOrder => "registration order (no sporting tie-break could separate them)",
        _ => m.ToString(),
    };

    public static string DescribeAll(IEnumerable<TieBreakMethod> methods) => string.Join(" → ", methods.Select(Describe));

    /// <summary>
    /// Compares two drivers already tied on points. Negative = <paramref name="a"/> ranks ahead.
    /// Returns a human-readable reason for the decision.
    /// </summary>
    public static (int Result, string Reason) Compare(DriverStats a, DriverStats b, IReadOnlyList<TieBreakMethod> methods, TieScope scope)
    {
        var fa = a.Finishes.Where(f => f.RaceIndex >= scope.FromRace && f.RaceIndex <= scope.ToRace).ToList();
        var fb = b.Finishes.Where(f => f.RaceIndex >= scope.FromRace && f.RaceIndex <= scope.ToRace).ToList();

        foreach (var m in methods)
        {
            switch (m)
            {
                case TieBreakMethod.MostWins:
                {
                    int wa = fa.Count(f => f.Position == 1), wb = fb.Count(f => f.Position == 1);
                    if (wa != wb) return (wb.CompareTo(wa), $"ahead on {Describe(m)} ({wa} vs {wb})");
                    break;
                }
                case TieBreakMethod.FinishCountback:
                {
                    var max = Math.Max(fa.Select(f => f.Position).DefaultIfEmpty(0).Max(), fb.Select(f => f.Position).DefaultIfEmpty(0).Max());
                    for (var p = 1; p <= max; p++)
                    {
                        int ca = fa.Count(f => f.Position == p), cb = fb.Count(f => f.Position == p);
                        if (ca != cb) return (cb.CompareTo(ca), $"ahead on count-back: more P{p} finishes ({ca} vs {cb})");
                    }
                    break;
                }
                case TieBreakMethod.BestFinishInMostRecentRace:
                {
                    var races = fa.Select(f => f.RaceIndex).Union(fb.Select(f => f.RaceIndex)).OrderByDescending(x => x);
                    foreach (var r in races)
                    {
                        int pa = fa.FirstOrDefault(f => f.RaceIndex == r).Position, pb = fb.FirstOrDefault(f => f.RaceIndex == r).Position;
                        pa = pa == 0 ? int.MaxValue : pa; pb = pb == 0 ? int.MaxValue : pb;
                        if (pa != pb) return (pa.CompareTo(pb), $"better finish in race {r} (P{Fmt(pa)} vs P{Fmt(pb)})");
                    }
                    break;
                }
                case TieBreakMethod.BestFinishInRound:
                {
                    int ba = fa.Select(f => f.Position).DefaultIfEmpty(int.MaxValue).Min(), bb = fb.Select(f => f.Position).DefaultIfEmpty(int.MaxValue).Min();
                    if (ba != bb) return (ba.CompareTo(bb), $"better best finish in the {scope.Label} (P{Fmt(ba)} vs P{Fmt(bb)})");
                    break;
                }
                case TieBreakMethod.EarliestBestFinishInRound:
                {
                    int ba = fa.Select(f => f.Position).DefaultIfEmpty(int.MaxValue).Min();
                    if (ba == int.MaxValue) break;
                    int ra = fa.Where(f => f.Position == ba).Min(f => f.RaceIndex);
                    int rb = fb.Where(f => f.Position == ba).Select(f => f.RaceIndex).DefaultIfEmpty(int.MaxValue).Min();
                    if (ra != rb) return (ra.CompareTo(rb), $"achieved P{ba} earlier (race {ra} vs race {Fmt(rb)})");
                    break;
                }
                case TieBreakMethod.HigherChaseSeed:
                {
                    if (scope.Seeds is null) break;
                    int sa = scope.Seeds.TryGetValue(a.DriverId, out var x) ? x : int.MaxValue;
                    int sb = scope.Seeds.TryGetValue(b.DriverId, out var y) ? y : int.MaxValue;
                    if (sa != sb) return (sa.CompareTo(sb), $"higher Chase seed (#{Fmt(sa)} vs #{Fmt(sb)})");
                    break;
                }
                case TieBreakMethod.RegistrationOrder:
                {
                    if (a.RegistrationOrder != b.RegistrationOrder)
                        return (a.RegistrationOrder.CompareTo(b.RegistrationOrder), "UNRESOLVED sporting tie — ordered by registration only");
                    break;
                }
            }
        }
        return (a.DriverId.CompareTo(b.DriverId), "UNRESOLVED sporting tie — ordered by internal id only");
    }

    private static string Fmt(int v) => v == int.MaxValue ? "—" : v.ToString();

    /// <summary>
    /// Orders drivers by a key (descending) then by the tie-break chain. Returns notes for drivers
    /// that were separated from the driver directly above them by a tie-break.
    /// </summary>
    public static List<(DriverStats Driver, string? TieNote)> Rank(
        IEnumerable<DriverStats> drivers,
        Func<DriverStats, int> key,
        IReadOnlyList<TieBreakMethod> methods,
        TieScope scope)
    {
        var list = drivers.ToList();
        list.Sort((a, b) =>
        {
            var ka = key(a); var kb = key(b);
            if (ka != kb) return kb.CompareTo(ka);
            return Compare(a, b, methods, scope).Result;
        });
        var result = new List<(DriverStats, string?)>(list.Count);
        for (var i = 0; i < list.Count; i++)
        {
            string? note = null;
            if (i > 0 && key(list[i]) == key(list[i - 1]))
            {
                var (_, reason) = Compare(list[i - 1], list[i], methods, scope);
                note = $"Tied on {key(list[i])} with {list[i - 1].Name}; {list[i - 1].Name} {reason}.";
            }
            result.Add((list[i], note));
        }
        return result;
    }
}
