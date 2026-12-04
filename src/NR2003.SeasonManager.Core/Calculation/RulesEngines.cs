using NR2003.SeasonManager.Core.Rules;

namespace NR2003.SeasonManager.Core.Calculation;

/// <summary>
/// A championship engine for one mechanism family. Engines are stateless: every call recalculates the
/// whole season from the first race using only the season's own ruleset snapshot.
/// </summary>
public interface IRulesEngine
{
    MechanismFamily Family { get; }
    ChampionshipResult Calculate(SeasonCalcInput input);
}

public static class RulesEngineFactory
{
    public static IRulesEngine For(RulesetDefinition rules) => rules.Mechanism switch
    {
        MechanismFamily.NonEliminationChase2026 => new NonEliminationChase2026Engine(),
        MechanismFamily.EliminationPlayoffs2016 => new EliminationPlayoffs2016Engine(),
        MechanismFamily.ClassicChase2012 => new ClassicChase2012Engine(),
        MechanismFamily.FullSeasonClassic2012 => new FullSeasonClassic2012Engine(),
        _ => throw new NotSupportedException($"No engine for {rules.Mechanism}."),
    };

    public static ChampionshipResult Calculate(SeasonCalcInput input) => For(input.Rules).Calculate(input);
}

public sealed class NonEliminationChase2026Engine : ChampionshipEngineBase
{
    public override MechanismFamily Family => MechanismFamily.NonEliminationChase2026;
    protected override void ValidateStructure(RulesetDefinition r)
    {
        if (!r.HasPostseason || r.Postseason!.IsElimination)
            throw new InvalidOperationException("A non-elimination Chase ruleset must define a continuous postseason without rounds.");
    }
}

public sealed class ClassicChase2012Engine : ChampionshipEngineBase
{
    public override MechanismFamily Family => MechanismFamily.ClassicChase2012;
    protected override void ValidateStructure(RulesetDefinition r)
    {
        if (!r.HasPostseason || r.Postseason!.IsElimination)
            throw new InvalidOperationException("A classic Chase ruleset must define a continuous postseason without rounds.");
    }
}

public sealed class EliminationPlayoffs2016Engine : ChampionshipEngineBase
{
    public override MechanismFamily Family => MechanismFamily.EliminationPlayoffs2016;
    protected override void ValidateStructure(RulesetDefinition r)
    {
        if (!r.HasPostseason || !r.Postseason!.IsElimination)
            throw new InvalidOperationException("An elimination ruleset must define elimination rounds.");
    }
}

public sealed class FullSeasonClassic2012Engine : ChampionshipEngineBase
{
    public override MechanismFamily Family => MechanismFamily.FullSeasonClassic2012;
    protected override void ValidateStructure(RulesetDefinition r)
    {
        if (r.HasPostseason) throw new InvalidOperationException("A full-season ruleset cannot have a postseason.");
    }
}

/// <summary>Shared deterministic replay of ordered race records.</summary>
public abstract class ChampionshipEngineBase : IRulesEngine
{
    public abstract MechanismFamily Family { get; }
    protected abstract void ValidateStructure(RulesetDefinition rules);

    public ChampionshipResult Calculate(SeasonCalcInput input)
    {
        var rules = input.Rules;
        if (rules.Mechanism != Family)
            throw new InvalidOperationException($"Ruleset '{rules.Id}' uses {rules.Mechanism}; it cannot be calculated by the {Family} engine.");
        ValidateStructure(rules);
        return new Run(rules, input).Execute();
    }

    private sealed class Run
    {
        private readonly RulesetDefinition _rules;
        private readonly SeasonCalcInput _input;
        private readonly SeasonFormat _format;
        private readonly Dictionary<Guid, ParticipantInput> _participants;
        private readonly Dictionary<Guid, DriverStats> _stats = [];
        private readonly List<string> _warnings = [];
        private readonly List<AuditEntry> _audit = [];
        private readonly List<RaceScoreSheet> _sheets = [];
        private readonly List<StandingsSnapshot> _snapshots = [];
        private readonly HashSet<int> _completed = [];

        // Postseason state
        private bool _chaseStarted;
        private List<ChaseSeedResult> _seeds = [];
        private Dictionary<Guid, int> _seedMap = [];
        private StandingsSnapshot? _regularFinal;
        private int _currentRound = -1;
        private List<DriverStats> _active = [];
        private readonly Dictionary<Guid, int> _eliminatedInRound = [];
        private readonly Dictionary<int, RoundResult> _closedRounds = [];
        private List<AdvancementLine>? _finale;
        private readonly List<string> _chaseNotes = [];

        public Run(RulesetDefinition rules, SeasonCalcInput input)
        {
            _rules = rules;
            _input = input;
            _format = RulesetValidator.FormatFor(rules, input.Schedule.Count);
            _participants = [];
            foreach (var p in input.Participants)
            {
                if (!_participants.TryAdd(p.DriverId, p)) _warnings.Add($"Duplicate participant entry for {p.DisplayName}; first one used.");
            }
            foreach (var p in _participants.Values)
            {
                _stats[p.DriverId] = new DriverStats
                {
                    DriverId = p.DriverId,
                    Name = p.DisplayName,
                    RegistrationOrder = p.RegistrationOrder,
                    PointsEligible = p.Eligibility != EligibilityStatus.Ineligible,
                    ChaseIneligible = p.ChaseIneligible,
                    AttemptWaiver = p.AttemptWaiver,
                    DashForCashWins = p.DashForCashWins,
                };
            }
            foreach (var pen in input.Penalties.Where(p => p.ChaseIneligible))
                if (_stats.TryGetValue(pen.DriverId, out var s)) s.ChaseIneligible = true;
        }

        private bool HasPost => _rules.HasPostseason;
        private bool IsElim => HasPost && _rules.Postseason!.IsElimination;
        private PostseasonRule Post => _rules.Postseason!;

        public ChampionshipResult Execute()
        {
            var issues = RulesetValidator.Validate(_rules, _input.Schedule.Count).Where(i => i.IsError).ToList();
            foreach (var i in issues) _warnings.Add($"Rules validation: {i.Message}");
            if (issues.Count > 0)
                return Finish(); // never compute a championship on an invalid format

            var schedule = _input.Schedule.OrderBy(s => s.RaceIndex).ToList();
            for (var i = 0; i < schedule.Count; i++)
                if (schedule[i].RaceIndex != i + 1) { _warnings.Add("Schedule race indexes must run 1..N without gaps."); return Finish(); }

            var byEvent = schedule.ToDictionary(s => s.EventId);
            var results = new SortedDictionary<int, (RaceResultInput Result, ScheduledRaceInput Event)>();
            foreach (var r in _input.Results)
            {
                if (!byEvent.TryGetValue(r.EventId, out var ev)) { _warnings.Add($"A result references an event that is not on this season's schedule; ignored."); continue; }
                if (results.ContainsKey(ev.RaceIndex)) { _warnings.Add($"Race {ev.RaceIndex} has more than one scored result; only the first is used."); continue; }
                results[ev.RaceIndex] = (r with { RaceIndex = ev.RaceIndex }, ev);
            }

            foreach (var (k, (result, ev)) in results)
            {
                if (HasPost && !_chaseStarted && k > _format.RegularSeasonRaces) StartChase(k - 1);
                if (IsElim && _chaseStarted)
                {
                    var target = _format.RoundIndexFor(_rules, k);
                    while (_currentRound < target) CloseRound(_currentRound, k - 1);
                }

                EnsureParticipants(result);
                var isPost = _format.IsPostseasonRace(k);
                var sheet = RaceScorer.Score(_rules, result, _participants, _input.Penalties, _input.ManualBonuses, ev.Name, isPost, _format.RoundIndexFor(_rules, k));
                Apply(sheet, isPost);
                _sheets.Add(sheet);
                _completed.Add(k);

                if (HasPost && !_chaseStarted && k == _format.RegularSeasonRaces) StartChase(k);
                if (IsElim && _chaseStarted && k == _format.LastRaceOfRound(_rules, _currentRound))
                {
                    if (_currentRound < Post.Rounds.Count - 1) CloseRound(_currentRound, k);
                    else DecideFinale(k);
                }
                _snapshots.Add(BuildSnapshot(k));
            }

            for (var k = 1; k <= (_completed.Count == 0 ? 0 : _completed.Max()); k++)
                if (!_completed.Contains(k)) _warnings.Add($"Race {k} ({schedule[k - 1].Name}) has no imported results; later standings skip it.");

            return Finish();
        }

        private void EnsureParticipants(RaceResultInput race)
        {
            foreach (var e in race.Entries)
            {
                if (_participants.ContainsKey(e.DriverId)) continue;
                var p = new ParticipantInput { DriverId = e.DriverId, DisplayName = $"Unregistered #{e.CarNumber}", Eligibility = EligibilityStatus.NeedsReview, RegistrationOrder = int.MaxValue - _participants.Count };
                _participants[e.DriverId] = p;
                _stats[e.DriverId] = new DriverStats { DriverId = e.DriverId, Name = p.DisplayName, RegistrationOrder = p.RegistrationOrder };
                _warnings.Add($"Race {race.RaceIndex}: car #{e.CarNumber} is not on the season roster; scored provisionally (needs review).");
            }
        }

        private void Apply(RaceScoreSheet sheet, bool isPost)
        {
            foreach (var s in _stats.Values) s.LastRacePoints = 0;
            foreach (var sc in sheet.Scores)
            {
                var st = _stats[sc.DriverId];
                st.Points += sc.Total;
                st.SeasonPoints += sc.Total;
                if (!isPost) st.RegularSeasonPoints += sc.Total;
                st.LastRacePoints += sc.Total;
                st.StagePoints += sc.StagePoints;
                st.HasProvisional |= sc.Provisional;
                if (sc.OfficialPosition > 0 && sc.FinishPosition > 0)
                {
                    st.Finishes.Add(new RaceFinish(sheet.RaceIndex, sc.OfficialPosition, sc.CountsAsChampionshipWin, sc.IsRaceWinner));
                    st.LapsLed += sc.LapsLed ?? 0;
                    if (!string.IsNullOrWhiteSpace(sc.Status) && !sc.Status.Equals("Running", StringComparison.OrdinalIgnoreCase) && !sc.Status.Equals("Finished", StringComparison.OrdinalIgnoreCase)) st.Dnfs++;
                }
                foreach (var n in sc.Notes) _audit.Add(new AuditEntry(sheet.RaceIndex, sc.DriverId, "Race points", $"Race {sheet.RaceIndex}: {st.Name} — {n}"));
                _audit.Add(new AuditEntry(sheet.RaceIndex, sc.DriverId, "Race points", $"Race {sheet.RaceIndex}: {st.Name} total {sc.Total} pts{(sc.Provisional ? " (provisional)" : "")}."));
            }
            foreach (var r in sheet.ProvisionalReasons) _audit.Add(new AuditEntry(sheet.RaceIndex, null, "Data quality", $"Race {sheet.RaceIndex}: {r}"));
        }

        private IEnumerable<DriverStats> Eligible => _stats.Values.Where(s => s.PointsEligible && (s.Starts > 0 || s.Points != 0));

        private List<RankedDriver> RankRegular(int throughRace)
        {
            var ranked = TieBreaker.Rank(Eligible, s => s.Points, _rules.StandingsTieBreaks, TieScope.Season(throughRace));
            return ranked.Select((x, i) => new RankedDriver(x.Driver, i + 1)).ToList();
        }

        private IReadOnlyCollection<int> RegularRacesHeld() => _completed.Where(k => k <= _format.RegularSeasonRaces).ToList();

        private void StartChase(int afterRace)
        {
            _chaseStarted = true;
            var missing = Enumerable.Range(1, _format.RegularSeasonRaces).Where(k => !_completed.Contains(k)).ToList();
            if (missing.Count > 0) _warnings.Add($"The {Post.DisplayName} field was set with {missing.Count} regular-season race(s) missing results ({string.Join(", ", missing)}).");

            _regularFinal = BuildSnapshot(afterRace, forcePhase: "Regular season (final)");
            var ranked = RankRegular(afterRace);
            _seeds = ChaseQualification.Qualify(_rules, ranked, RegularRacesHeld(), _chaseNotes).ToList();
            _seedMap = _seeds.ToDictionary(s => s.DriverId, s => s.Seed);
            foreach (var seed in _seeds)
            {
                var st = _stats[seed.DriverId];
                _audit.Add(new AuditEntry(afterRace, seed.DriverId, "Postseason", $"{st.Name}: {seed.Explanation} (points {st.Points} → {seed.StartingPoints})."));
                st.Points = seed.StartingPoints;
            }
            foreach (var n in _chaseNotes) _audit.Add(new AuditEntry(afterRace, null, "Postseason", n));
            if (IsElim)
            {
                _currentRound = 0;
                _active = _seeds.Select(s => _stats[s.DriverId]).ToList();
            }
        }

        private TieScope RoundScope(int round) => new(_format.FirstRaceOfRound(_rules, round), _format.LastRaceOfRound(_rules, round), _seedMap, Post.Rounds[round].Name);

        private void CloseRound(int round, int afterRace)
        {
            var next = Post.Rounds[round + 1];
            var lines = RoundAdvancement.Evaluate(_rules, _active, next.Drivers, RoundScope(round), roundComplete: true, roundStarted: true);
            _closedRounds[round] = MakeRound(round, RoundState.Complete, lines);
            var advancing = new List<DriverStats>();
            foreach (var l in lines)
            {
                _audit.Add(new AuditEntry(afterRace, l.Driver.DriverId, "Postseason", $"{Post.Rounds[round].Name}: {l.Driver.Name} — {l.Explanation}"));
                if (l.Status == ChaseStatus.Eliminated) _eliminatedInRound[l.Driver.DriverId] = round;
                else advancing.Add(l.Driver);
            }
            foreach (var a in advancing)
            {
                _audit.Add(new AuditEntry(afterRace, a.DriverId, "Postseason", $"{next.Name}: {a.Name} reset to {next.ResetPoints} (from {a.Points})."));
                a.Points = next.ResetPoints;
            }
            _active = advancing;
            _currentRound = round + 1;
        }

        private void DecideFinale(int finaleRace)
        {
            _finale = RoundAdvancement.DecideFinale(_active, finaleRace, _seedMap).ToList();
            _closedRounds[_currentRound] = MakeRound(_currentRound, RoundState.Complete, _finale);
            foreach (var l in _finale) _audit.Add(new AuditEntry(finaleRace, l.Driver.DriverId, "Postseason", $"{Post.Rounds[_currentRound].Name}: {l.Driver.Name} — {l.Explanation}"));
        }

        private int RoundStartPoints(int round, Guid driverId) => round == 0
            ? _seeds.FirstOrDefault(s => s.DriverId == driverId)?.StartingPoints ?? Post.Rounds[0].ResetPoints
            : Post.Rounds[round].ResetPoints;

        private RoundResult MakeRound(int round, RoundState state, IReadOnlyList<AdvancementLine> lines)
        {
            var scope = RoundScope(round);
            return new RoundResult
            {
                Index = round,
                Definition = Post.Rounds[round],
                State = state,
                FirstRace = scope.FromRace,
                LastRace = scope.ToRace,
                Drivers = lines.Select(l => new RoundDriverResult
                {
                    DriverId = l.Driver.DriverId,
                    Points = l.Driver.Points,
                    RoundPointsEarned = l.Driver.Points - RoundStartPoints(round, l.Driver.DriverId),
                    RoundWins = l.RoundWins,
                    BestFinish = l.BestFinish,
                    Status = l.Status,
                    Explanation = l.Explanation,
                }).ToList(),
            };
        }

        // ------------------------------------------------------------------ standings

        private StandingsSnapshot BuildSnapshot(int afterRace, string? forcePhase = null)
        {
            var ordered = new List<(DriverStats Driver, string? Tie, ChaseStatus Status, string StatusText)>();
            var phase = "Regular season";
            var cutline = 0;
            var season = TieScope.Season(afterRace);
            var methods = _rules.StandingsTieBreaks;

            if (!HasPost)
            {
                phase = _rules.Mechanism == MechanismFamily.FullSeasonClassic2012 ? "Full-season championship" : "Season";
                foreach (var (d, t) in TieBreaker.Rank(Eligible, s => s.Points, methods, season)) ordered.Add((d, t, ChaseStatus.None, ""));
            }
            else if (!_chaseStarted || forcePhase is not null)
            {
                var ranked = RankRegular(afterRace);
                var notes = new List<string>();
                var projected = _completed.Count > 0 ? ChaseQualification.Qualify(_rules, ranked, RegularRacesHeld(), notes) : [];
                var projectedIds = projected.ToDictionary(p => p.DriverId);
                cutline = Post.FieldSize;
                var final = forcePhase is not null;
                foreach (var r in ranked)
                {
                    var inField = projectedIds.TryGetValue(r.Stats.DriverId, out var seed);
                    var status = r.Stats.ChaseIneligible ? ChaseStatus.NotEligible
                        : inField ? (final ? ChaseStatus.Qualified : ChaseStatus.ProjectedIn)
                        : (final ? ChaseStatus.NotQualified : ChaseStatus.ProjectedOut);
                    var text = inField ? (final ? "Qualified" : "Projected in") + $" — {Describe(seed!.QualifiedBy)}" : status == ChaseStatus.NotEligible ? "Barred from postseason" : final ? "Did not qualify" : "Projected out";
                    ordered.Add((r.Stats, null, status, text));
                }
                // tie notes
                var withNotes = TieBreaker.Rank(Eligible, s => s.Points, methods, season).ToDictionary(x => x.Driver.DriverId, x => x.TieNote);
                ordered = ordered.Select(o => (o.Driver, withNotes.GetValueOrDefault(o.Driver.DriverId), o.Status, o.StatusText)).ToList();
                phase = forcePhase ?? "Regular season";
            }
            else if (!IsElim)
            {
                phase = Post.DisplayName;
                var chaseIds = _seedMap.Keys.ToHashSet();
                foreach (var (d, t) in TieBreaker.Rank(Eligible.Where(s => chaseIds.Contains(s.DriverId)), s => s.Points, methods, season))
                    ordered.Add((d, t, ChaseStatus.Active, $"Chase seed #{_seedMap[d.DriverId]}"));
                cutline = ordered.Count;
                foreach (var (d, t) in TieBreaker.Rank(Eligible.Where(s => !chaseIds.Contains(s.DriverId)), s => s.Points, methods, season))
                    ordered.Add((d, t, ChaseStatus.NotQualified, "Not in the Chase"));
                if (afterRace == _format.TotalRaces && ordered.Count > 0 && ordered[0].Status == ChaseStatus.Active)
                    ordered[0] = (ordered[0].Driver, ordered[0].Tie, ChaseStatus.Champion, "Champion");
            }
            else
            {
                var round = Post.Rounds[Math.Min(_currentRound, Post.Rounds.Count - 1)];
                phase = $"{Post.DisplayName} — {round.Name}";
                if (_finale is not null)
                {
                    phase = $"{Post.DisplayName} — Final";
                    foreach (var l in _finale) ordered.Add((l.Driver, null, l.Status, l.Explanation));
                }
                else
                {
                    var roundIdx = _currentRound;
                    var scope = RoundScope(roundIdx);
                    var started = _completed.Any(k => k >= scope.FromRace && k <= scope.ToRace);
                    var nextDrivers = roundIdx < Post.Rounds.Count - 1 ? Post.Rounds[roundIdx + 1].Drivers : 1;
                    if (roundIdx < Post.Rounds.Count - 1)
                    {
                        foreach (var l in RoundAdvancement.Evaluate(_rules, _active, nextDrivers, scope, roundComplete: false, roundStarted: started))
                            ordered.Add((l.Driver, null, l.Status, l.Explanation));
                    }
                    else
                    {
                        foreach (var (d, t) in TieBreaker.Rank(_active, s => s.Points, _rules.RoundTieBreaks, scope))
                            ordered.Add((d, t, ChaseStatus.Finalist, "Championship 4 — best finish in the finale wins the title"));
                    }
                }
                cutline = ordered.Count;
                foreach (var grp in _eliminatedInRound.GroupBy(kv => kv.Value).OrderByDescending(g => g.Key))
                {
                    var ids = grp.Select(g => g.Key).ToHashSet();
                    foreach (var (d, t) in TieBreaker.Rank(_stats.Values.Where(s => ids.Contains(s.DriverId)), s => s.Points, methods, season))
                        ordered.Add((d, t, ChaseStatus.Eliminated, $"Eliminated in the {Post.Rounds[grp.Key].Name}"));
                }
                var chaseIds = _seedMap.Keys.ToHashSet();
                foreach (var (d, t) in TieBreaker.Rank(Eligible.Where(s => !chaseIds.Contains(s.DriverId)), s => s.Points, methods, season))
                    ordered.Add((d, t, ChaseStatus.NotQualified, "Not in the Chase"));
            }

            // Drivers who raced without driver-points eligibility are listed last, unranked for the title.
            foreach (var d in _stats.Values.Where(s => !s.PointsEligible && s.Starts > 0).OrderBy(s => s.AverageFinish).ThenBy(s => s.RegistrationOrder))
                ordered.Add((d, null, ChaseStatus.NotEligible, "Not eligible for driver points in this series"));

            var prev = _snapshots.Count > 0 && forcePhase is null ? _snapshots[^1].Rows.ToDictionary(r => r.DriverId, r => r.Rank) : null;
            var leader = ordered.Count > 0 ? ordered[0].Driver.Points : 0;
            var rows = new List<StandingRow>(ordered.Count);
            for (var i = 0; i < ordered.Count; i++)
            {
                var (d, tie, status, text) = ordered[i];
                rows.Add(new StandingRow
                {
                    Rank = i + 1,
                    DriverId = d.DriverId,
                    DriverName = d.Name,
                    Points = d.PointsEligible ? d.Points : 0,
                    SeasonPoints = d.SeasonPoints,
                    GapToLeader = d.PointsEligible ? leader - d.Points : 0,
                    GapToNext = i == 0 || !d.PointsEligible ? 0 : ordered[i - 1].Driver.Points - d.Points,
                    Wins = d.RaceWins,
                    Top5 = d.Top5,
                    Top10 = d.Top10,
                    Starts = d.Starts,
                    StagePoints = d.StagePoints,
                    LapsLed = d.LapsLed,
                    Dnfs = d.Dnfs,
                    AverageFinish = Math.Round(d.AverageFinish, 1),
                    PointsThisRace = d.LastRacePoints,
                    PreviousRank = prev is not null && prev.TryGetValue(d.DriverId, out var pr) ? pr : null,
                    PointsEligible = d.PointsEligible,
                    IsChaseDriver = _seedMap.ContainsKey(d.DriverId),
                    ChaseSeed = _seedMap.TryGetValue(d.DriverId, out var sd) ? sd : null,
                    ChaseStatus = status,
                    ChaseStatusText = text,
                    TieBreakNote = tie,
                    HasProvisionalPoints = d.HasProvisional,
                });
            }
            return new StandingsSnapshot { AfterRaceIndex = afterRace, Phase = phase, Rows = rows, CutlineRank = cutline };
        }

        private static string Describe(QualificationReason r) => r switch
        {
            QualificationReason.Points => "points",
            QualificationReason.RaceWin => "win-and-in",
            QualificationReason.DashForCash => "Dash 4 Cash",
            QualificationReason.AutomaticTop => "automatic (top 10)",
            QualificationReason.Wildcard => "wild card",
            _ => r.ToString(),
        };

        // ------------------------------------------------------------------ result

        private ChampionshipResult Finish()
        {
            var lastRace = _completed.Count == 0 ? 0 : _completed.Max();
            var current = _snapshots.Count > 0 ? _snapshots[^1] : new StandingsSnapshot { Phase = "No races imported" };
            var complete = _input.Schedule.Count > 0 && _completed.Count == _input.Schedule.Count;

            Guid? champion = null;
            var why = "";
            if (complete && current.Rows.Count > 0)
            {
                if (IsElim && _finale is { Count: > 0 })
                {
                    champion = _finale[0].Driver.DriverId;
                    why = $"{_finale[0].Driver.Name}: {_finale[0].Explanation}";
                }
                else if (HasPost)
                {
                    var top = current.Rows.FirstOrDefault(r => r.IsChaseDriver);
                    if (top is not null) { champion = top.DriverId; why = $"{top.DriverName} has the most {Post.DisplayName} points ({top.Points}) after the final race{(top.TieBreakNote is null ? "" : "")}. The final-race winner is not automatically champion."; }
                }
                else
                {
                    var top = current.Rows[0];
                    if (top.PointsEligible) { champion = top.DriverId; why = $"{top.DriverName} leads the full-season standings with {top.Points} points after the final race."; }
                }
                if (champion is not null) _audit.Add(new AuditEntry(lastRace, champion, "Champion", why));
            }

            ChaseSummary? chase = null;
            if (HasPost)
            {
                List<ChaseSeedResult> seeds = _seeds;
                var isProjection = !_chaseStarted;
                if (isProjection && _completed.Count > 0)
                {
                    var notes = new List<string>();
                    seeds = ChaseQualification.Qualify(_rules, RankRegular(lastRace), RegularRacesHeld(), notes).ToList();
                }
                var rounds = new List<RoundResult>();
                if (IsElim)
                {
                    for (var i = 0; i < Post.Rounds.Count; i++)
                    {
                        if (_closedRounds.TryGetValue(i, out var closed)) { rounds.Add(closed); continue; }
                        if (_chaseStarted && i == _currentRound)
                        {
                            var scope = RoundScope(i);
                            var started = _completed.Any(k => k >= scope.FromRace && k <= scope.ToRace);
                            IReadOnlyList<AdvancementLine> lines = i < Post.Rounds.Count - 1
                                ? RoundAdvancement.Evaluate(_rules, _active, Post.Rounds[i + 1].Drivers, scope, false, started)
                                : _active.Select(a => new AdvancementLine(a, ChaseStatus.Finalist, "Championship 4 — best finish in the finale wins the title", 0, null)).ToList();
                            rounds.Add(MakeRound(i, started ? RoundState.InProgress : RoundState.NotStarted, lines));
                        }
                        else
                        {
                            var first = _format.FirstRaceOfRound(_rules, i);
                            rounds.Add(new RoundResult { Index = i, Definition = Post.Rounds[i], State = RoundState.NotStarted, FirstRace = first, LastRace = _format.LastRaceOfRound(_rules, i) });
                        }
                    }
                }
                chase = new ChaseSummary { IsProjection = isProjection, Seeds = seeds, Rounds = rounds, Notes = _chaseNotes.ToList() };
            }

            return new ChampionshipResult
            {
                Rules = _rules,
                RulesHash = _rules.ComputeHash(),
                Format = _format,
                CompletedRaces = _completed.Count,
                Races = _sheets,
                Snapshots = _snapshots,
                Current = current,
                RegularSeasonFinal = _regularFinal,
                Chase = chase,
                ChampionId = champion,
                ChampionExplanation = why,
                IsSeasonComplete = complete,
                Warnings = _warnings,
                Audit = _audit,
            };
        }
    }
}
