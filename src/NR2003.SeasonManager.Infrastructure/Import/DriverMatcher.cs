using NR2003.SeasonManager.Core.Domain;
using NR2003.SeasonManager.Infrastructure.Catalog;
using NR2003.SeasonManager.Infrastructure.Seasons;

namespace NR2003.SeasonManager.Infrastructure.Import;

public enum MatchKind
{
    RosterExact,
    RosterAlias,
    Catalog,
    Fuzzy,
    NumberOnly,
    New,
}

public sealed record MatchCandidate(Guid? DriverId, string DisplayName, MatchKind Kind, double Confidence, string Reason, string? CatalogNumber = null, string? Team = null);

public sealed record DriverMatch(MatchCandidate Best, IReadOnlyList<MatchCandidate> Candidates, bool NeedsReview, IReadOnlyList<string> Warnings);

/// <summary>
/// Matches parsed export rows to season drivers. Normalization is used for matching only; low-confidence
/// matches are surfaced for review and are never merged automatically.
/// </summary>
public sealed class DriverMatcher
{
    public const double ReviewThreshold = 0.85;
    private readonly IReadOnlyList<Participant> _roster;
    private readonly ILookup<string, Guid> _aliases;
    private readonly DriverCatalog _catalog;
    private readonly SeriesId _series;
    private readonly int _year;

    public DriverMatcher(IReadOnlyList<Participant> roster, IEnumerable<(Guid DriverId, string Alias, string Normalized)> aliases, DriverCatalog catalog, SeriesId series, int year)
    {
        _roster = roster;
        _aliases = aliases.ToLookup(a => a.Normalized, a => a.DriverId);
        _catalog = catalog;
        _series = series;
        _year = year;
    }

    public DriverMatch Match(string rawName, string carNumber, int raceIndex)
    {
        var norm = DriverNames.Normalize(rawName);
        var warnings = new List<string>();
        var candidates = new List<MatchCandidate>();

        // 1. exact roster name
        foreach (var p in _roster.Where(p => DriverNames.Normalize(p.DisplayName) == norm))
            candidates.Add(new MatchCandidate(p.DriverId, p.DisplayName, MatchKind.RosterExact, 1.0, "Exact roster name"));
        // 2. alias
        foreach (var id in _aliases[norm].Distinct())
        {
            var p = _roster.FirstOrDefault(r => r.DriverId == id);
            if (p is not null && candidates.All(c => c.DriverId != id))
                candidates.Add(new MatchCandidate(p.DriverId, p.DisplayName, MatchKind.RosterAlias, 0.97, $"Known alias of {p.DisplayName}"));
        }
        // 3. historical catalog (same series + year)
        var key = _catalog.KeyFor(rawName);
        var catalogHits = _catalog.Season(_series, _year).Where(a => a.DriverKey == key).ToList();
        if (catalogHits.Count > 0 && candidates.Count == 0)
        {
            var best = catalogHits.FirstOrDefault(a => a.CarNumber == carNumber) ?? catalogHits.OrderByDescending(a => a.Races).First();
            var raceSpecific = catalogHits.Any(a => a.RaceIndexes.Contains(raceIndex) && a.CarNumber == carNumber);
            candidates.Add(new MatchCandidate(null, best.DriverName, MatchKind.Catalog, 0.92,
                $"Historical {SeriesInfo.ShortName(_series)} {_year} driver ({best.Source}{(raceSpecific ? ", same car at this race" : "")})", best.CarNumber, best.Teams.FirstOrDefault()));
        }
        // 4. fuzzy roster names
        if (candidates.Count == 0)
        {
            foreach (var p in _roster)
            {
                var sim = DriverNames.Similarity(p.DisplayName, rawName);
                if (sim >= 0.75)
                    candidates.Add(new MatchCandidate(p.DriverId, p.DisplayName, MatchKind.Fuzzy, Math.Round(sim * 0.9, 2), $"Similar name ({sim:P0}) — please confirm"));
            }
        }
        // 5. car number only
        if (carNumber.Length > 0)
        {
            foreach (var p in _roster.Where(p => p.DefaultCarNumber == carNumber && candidates.All(c => c.DriverId != p.DriverId)))
                candidates.Add(new MatchCandidate(p.DriverId, p.DisplayName, MatchKind.NumberOnly, 0.4, $"Same car #{carNumber} on the roster, different name — possible one-race replacement"));
        }

        var ordered = candidates.OrderByDescending(c => c.Confidence).ToList();
        var top = ordered.FirstOrDefault();
        MatchCandidate chosen;
        if (top is null || top.Confidence < ReviewThreshold)
        {
            // Never merge on a weak match: default is a NEW driver; weaker suggestions stay visible for review.
            chosen = new MatchCandidate(null, rawName.Trim(), MatchKind.New, 0, top is null ? "No match: a new driver will be added (eligibility needs review)" : "Low-confidence suggestions only: added as a new driver unless you choose a suggestion");
        }
        else chosen = top;

        if (ordered.Count(c => c.Confidence >= ReviewThreshold && c.DriverId is not null) > 1)
            warnings.Add($"'{rawName}' matches more than one roster driver — choose the right one.");

        // number conflicts: the event number is always kept; we only warn.
        if (chosen.DriverId is Guid chosenId)
        {
            var p = _roster.First(r => r.DriverId == chosenId);
            if (carNumber.Length > 0 && p.DefaultCarNumber is string rn && rn != carNumber)
                warnings.Add($"Roster lists {p.DisplayName} in #{rn}; this export has #{carNumber}. The event-specific number #{carNumber} is recorded for this race.");
        }
        var hist = catalogHits.Count > 0 ? catalogHits : (chosen.DriverId is Guid d2 ? _catalog.Season(_series, _year).Where(a => a.DriverKey == _roster.First(r => r.DriverId == d2).DriverKey).ToList() : []);
        if (carNumber.Length > 0 && hist.Count > 0 && hist.All(a => a.CarNumber != carNumber))
            warnings.Add($"Historical {_year} data has {chosen.DisplayName} in #{string.Join("/#", hist.Select(a => a.CarNumber).Distinct())}, not #{carNumber} (fine for a fictional season).");

        return new DriverMatch(chosen, ordered, chosen.Kind is MatchKind.New ? ordered.Count > 0 : chosen.Confidence < ReviewThreshold, warnings);
    }
}
