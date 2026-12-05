using NR2003.SeasonManager.Core.Domain;

namespace NR2003.SeasonManager.Infrastructure.Catalog;

public enum PairingStatus
{
    /// <summary>The driver ran this number in this series and season.</summary>
    Match,
    /// <summary>The driver is listed for the season, but with a different number.</summary>
    Mismatch,
    /// <summary>The driver is not listed for the season, but the number is (another driver's car).</summary>
    DriverNotListed,
    /// <summary>Neither the driver nor the number is listed for the season.</summary>
    NotInDatabase,
    /// <summary>No car number was given.</summary>
    NoNumber,
}

public enum PairingKind
{
    /// <summary>Keep the driver, use the number (and team) the driver ran that season.</summary>
    DriversNumber,
    /// <summary>Keep the number, use the driver (and team) who ran that car that season.</summary>
    NumbersDriver,
}

public sealed record PairingSuggestion(
    PairingKind Kind,
    string DriverName,
    string DriverKey,
    string CarNumber,
    string? Team,
    string? FontId,
    string? FontLabel,
    bool IsMain,
    int? Starts,
    bool TeamMatches,
    double Score,
    string Source)
{
    public string RoleText => IsMain ? "main driver" : Starts is int s ? $"{s} start(s)" : "part-time";

    public string Label => Kind == PairingKind.DriversNumber
        ? $"Use #{CarNumber} for {DriverName}{(Team is { Length: > 0 } t ? $" · {t}" : "")}"
        : $"#{CarNumber} is {DriverName}{(Team is { Length: > 0 } t2 ? $" · {t2}" : "")}";

    public string Detail => $"{RoleText}{(TeamMatches ? " · team matches" : "")}{(FontLabel is { } f ? $" · {f}" : "")}";

    public override string ToString() => Label;
}

public sealed record PairingCheck(
    SeriesId Series,
    int Year,
    string DriverName,
    string CarNumber,
    string? Team,
    PairingStatus Status,
    string Message,
    IReadOnlyList<PairingSuggestion> Suggestions,
    DriverSeasonNumber? MatchedRow)
{
    public PairingSuggestion? Best => Suggestions.FirstOrDefault();
    public bool NeedsAttention => Status is PairingStatus.Mismatch or PairingStatus.DriverNotListed && Suggestions.Count > 0;
}

/// <summary>
/// Checks a driver name + car number (+ team) against the number database for one series and season, and
/// proposes the pairing the data supports. Team agreement decides between "the driver's number" and
/// "the number's driver"; with no team information the driver name is trusted first.
/// </summary>
public static class NumberPairing
{
    public static PairingCheck Check(this DriverCatalog catalog, SeriesId series, int year, string driverName, string? carNumber, string? team = null)
    {
        var db = catalog.Numbers;
        var key = catalog.KeyFor(driverName);
        var num = DriverNames.CarNumber(carNumber);
        var label = SeriesInfo.ShortName(series);
        var driverRows = db.ForDriver(series, year, key);
        var numberRows = num.Length == 0 ? [] : db.ForNumber(series, year, num);

        PairingSuggestion FromRow(DriverSeasonNumber r, PairingKind kind)
        {
            var teamOk = NumberDatabase.TeamMatches(team, r);
            var score = (kind == PairingKind.DriversNumber ? 0.6 : 0.5)
                        + (teamOk ? 0.35 : 0)
                        + (r.IsMain ? 0.08 : 0)
                        + Math.Min(r.Starts ?? 0, 36) / 36.0 * 0.02;
            return new PairingSuggestion(kind, r.DriverName, r.DriverKey, r.CarNumber, r.Team, r.FontId, db.Font(r.FontId)?.Label, r.IsMain, r.Starts, teamOk, Math.Round(score, 3), "number database");
        }

        static string Who(DriverSeasonNumber r) => $"{r.DriverName} ({r.Team}{(r.IsMain ? "" : r.Starts is int s ? $", {s} start(s)" : ", part-time")})";

        if (num.Length == 0)
        {
            var s = driverRows.Select(r => FromRow(r, PairingKind.DriversNumber)).OrderByDescending(x => x.Score).ToList();
            return new PairingCheck(series, year, driverName, num, team, PairingStatus.NoNumber,
                s.Count == 0 ? "No car number." : $"No car number. {year} {label}: {string.Join(", ", driverRows.Select(r => "#" + r.CarNumber).Distinct())}.", s, null);
        }

        var match = driverRows.FirstOrDefault(r => r.CarNumber == num);
        if (match is not null)
            return new PairingCheck(series, year, driverName, num, team, PairingStatus.Match,
                $"#{num} {match.DriverName} · {match.Team} ({year}, {(match.IsCandidate ? "artwork-CSV candidate, unverified" : match.IsMain ? "main" : "part-time")})", [], match);

        var suggestions = new List<PairingSuggestion>();
        suggestions.AddRange(driverRows.Select(r => FromRow(r, PairingKind.DriversNumber)));
        suggestions.AddRange(numberRows.Where(r => r.DriverKey != key).Select(r => FromRow(r, PairingKind.NumbersDriver)));
        suggestions = suggestions
            .GroupBy(x => (x.Kind, x.DriverKey, x.CarNumber)).Select(g => g.OrderByDescending(x => x.Score).First())
            .OrderByDescending(x => x.Score).ThenBy(x => x.DriverName, StringComparer.Ordinal).ToList();

        if (driverRows.Count > 0)
        {
            var msg = $"{year} {label}: {driverRows[0].DriverName} ran #{string.Join("/#", driverRows.Select(r => r.CarNumber).Distinct())}"
                      + (numberRows.Count > 0 ? $"; #{num} was {string.Join(", ", numberRows.OrderByDescending(r => r.IsMain).Take(3).Select(Who))}" : $"; #{num} is not listed");
            return new PairingCheck(series, year, driverName, num, team, PairingStatus.Mismatch, msg, suggestions, null);
        }
        if (numberRows.Count > 0)
            return new PairingCheck(series, year, driverName, num, team, PairingStatus.DriverNotListed,
                $"{driverName} is not in the {year} {label} list; #{num} was {string.Join(", ", numberRows.OrderByDescending(r => r.IsMain).Take(3).Select(Who))}", suggestions, null);

        // Not in the number database: fall back to race-level data for the driver, if any.
        var raceData = catalog.Season(series, year).Where(a => a.DriverKey == key && !a.InNumberDatabase).ToList();
        if (raceData.Count > 0 && raceData.All(a => a.CarNumber != num))
        {
            var s = raceData.OrderByDescending(a => a.Races).Select(a => new PairingSuggestion(PairingKind.DriversNumber, a.DriverName, a.DriverKey, a.CarNumber,
                a.Teams.FirstOrDefault(), a.FontId, catalog.Numbers.Font(a.FontId)?.Label, false, a.Races, NumberDatabase.SameTeam(team, a.Teams.FirstOrDefault()), 0.5, "race data")).ToList();
            return new PairingCheck(series, year, driverName, num, team, PairingStatus.Mismatch,
                $"Race data has {raceData[0].DriverName} in #{string.Join("/#", raceData.Select(a => a.CarNumber).Distinct())} in {year} {label}, not #{num}", s, null);
        }
        if (raceData.Count > 0)
            return new PairingCheck(series, year, driverName, num, team, PairingStatus.Match, $"#{num} {raceData[0].DriverName}: confirmed by race data ({year} {label})", [], null);
        return new PairingCheck(series, year, driverName, num, team, PairingStatus.NotInDatabase, $"Neither {driverName} nor #{num} is in the {year} {label} number database", [], null);
    }
}
