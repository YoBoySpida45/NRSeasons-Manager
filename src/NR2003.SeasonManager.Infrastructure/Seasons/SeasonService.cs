using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Data.Sqlite;
using NR2003.SeasonManager.Core.Calculation;
using NR2003.SeasonManager.Core.Domain;
using NR2003.SeasonManager.Core.Rules;
using NR2003.SeasonManager.Infrastructure.Catalog;
using NR2003.SeasonManager.Infrastructure.Persistence;

namespace NR2003.SeasonManager.Infrastructure.Seasons;

/// <summary>
/// Season persistence and championship recalculation. Every operation is scoped to one season id; the only
/// in-memory state is a per-season result cache that is invalidated on every change to that season.
/// </summary>
public sealed class SeasonService
{
    private readonly Database _db;
    private readonly ConcurrentDictionary<Guid, ChampionshipResult> _cache = new();

    public SeasonService(Database db, AppPaths paths, DriverCatalog catalog)
    {
        _db = db;
        Paths = paths;
        Catalog = catalog;
    }

    public AppPaths Paths { get; }
    public DriverCatalog Catalog { get; }
    public Database Db => _db;

    public event Action<Guid>? SeasonChanged;

    // ================================================================== seasons

    public Season CreateSeason(NewSeasonRequest req)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(req.Name)) errors.Add("Season name is required.");
        if (req.Year is < 1949 or > 2100) errors.Add("Championship year must be between 1949 and 2100.");
        if (req.Rules.Series != req.Series) errors.Add($"The rules '{req.Rules.Name}' are for {req.Rules.Series.Code()}, but the season is {req.Series.Code()}.");
        if (req.Events.Count < RulesetValidator.MinRaces || req.Events.Count > RulesetValidator.MaxRaces) errors.Add($"Schedule must have {RulesetValidator.MinRaces}–{RulesetValidator.MaxRaces} races (has {req.Events.Count}).");
        if (req.Rules.IsLocked && !RulesPresets.IsPresetId(req.Rules.Id)) errors.Add("Only the nine historical presets may be locked.");
        if (req.Rules.IsLocked && RulesPresets.IsPresetId(req.Rules.Id) && req.Rules.ComputeHash() != RulesPresets.Get(req.Rules.Id).ComputeHash())
            errors.Add($"'{req.Rules.Id}' was modified. Clone it to a Custom ruleset before editing; historical presets are immutable.");
        errors.AddRange(RulesetValidator.Validate(req.Rules, req.Events.Count).Where(i => i.IsError).Select(i => i.Message));
        if (errors.Count > 0) throw new SeasonValidationException(errors);

        var season = new Season
        {
            Id = Guid.NewGuid(),
            Name = req.Name.Trim(),
            Year = req.Year,
            Series = req.Series,
            DisplaySeriesName = string.IsNullOrWhiteSpace(req.DisplaySeriesName) ? null : req.DisplaySeriesName.Trim(),
            ResultsFolder = req.ResultsFolder,
            IsDemo = req.IsDemo,
            Notes = req.Notes,
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow,
        };
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        Database.Exec(c, tx, "INSERT INTO season(id,name,year,series_id,display_series_name,results_folder,is_demo,notes,created_utc,updated_utc) VALUES ($id,$n,$y,$s,$d,$f,$demo,$notes,$t,$t)",
            ("$id", season.Id), ("$n", season.Name), ("$y", season.Year), ("$s", season.Series.Code()), ("$d", season.DisplaySeriesName), ("$f", season.ResultsFolder), ("$demo", season.IsDemo), ("$notes", season.Notes), ("$t", Database.Now()));
        InsertSnapshot(c, tx, season.Id, req.Rules);
        var idx = 0;
        foreach (var e in req.Events)
        {
            idx++;
            Database.Exec(c, tx, "INSERT INTO schedule_event(id,season_id,series_id,race_index,track,event_name,event_date,laps) VALUES ($id,$sid,$s,$i,$tr,$n,$d,$l)",
                ("$id", Guid.NewGuid()), ("$sid", season.Id), ("$s", season.Series.Code()), ("$i", idx), ("$tr", e.Track.Trim()), ("$n", string.IsNullOrWhiteSpace(e.EventName) ? $"Race {idx}" : e.EventName.Trim()),
                ("$d", e.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ("$l", e.Laps));
        }
        var order = 0;
        foreach (var r in req.Roster)
        {
            order++;
            InsertParticipant(c, tx, season.Id, season.Series, r.DisplayName, r.CarNumber, r.Team, r.Eligibility, order);
        }
        Audit(c, tx, season.Id, "Season", "season", season.Id.ToString(), null, season.Name, $"Season created: {season.Name} ({season.Badge}) with rules '{req.Rules.Name}' [{req.Rules.Id}, hash {req.Rules.ComputeHash()[..12]}], {req.Events.Count} races, {req.Roster.Count} drivers.");
        tx.Commit();
        Recalculate(season.Id, "Season created");
        return season;
    }

    private static void InsertSnapshot(SqliteConnection c, SqliteTransaction tx, Guid seasonId, RulesetDefinition rules)
    {
        var copy = rules.DeepCopy(); // never share a reference with a preset or another season
        Database.Exec(c, tx, "UPDATE season_rules_snapshot SET is_active = 0 WHERE season_id = $s", ("$s", seasonId));
        Database.Exec(c, tx, "INSERT INTO season_rules_snapshot(id,season_id,ruleset_id,ruleset_version,hash,is_locked,json,is_active,created_utc) VALUES ($id,$s,$r,$v,$h,$l,$j,1,$t)",
            ("$id", Guid.NewGuid()), ("$s", seasonId), ("$r", copy.Id), ("$v", copy.Version), ("$h", copy.ComputeHash()), ("$l", copy.IsLocked), ("$j", copy.ToJson()), ("$t", Database.Now()));
    }

    public IReadOnlyList<Season> ListSeasonRecords()
    {
        using var c = _db.Open();
        return Database.Query(c, null, "SELECT * FROM season ORDER BY updated_utc DESC", MapSeason);
    }

    public IReadOnlyList<SeasonSummary> ListSeasons()
    {
        var list = new List<SeasonSummary>();
        foreach (var s in ListSeasonRecords())
        {
            var snap = GetRulesSnapshot(s.Id);
            var result = GetResult(s.Id);
            var leader = result.Current.Rows.FirstOrDefault(r => r.PointsEligible);
            var champion = result.ChampionId is Guid cid ? result.Current.Rows.FirstOrDefault(r => r.DriverId == cid)?.DriverName : null;
            list.Add(new SeasonSummary(s, snap.RulesetId, snap.Rules.Name, snap.IsLocked, result.CompletedRaces, result.Format.TotalRaces, leader?.DriverName, champion, result.Current.Phase));
        }
        return list;
    }

    public Season GetSeason(Guid id)
    {
        using var c = _db.Open();
        return Database.Query(c, null, "SELECT * FROM season WHERE id = $id", MapSeason, ("$id", id)).SingleOrDefault()
               ?? throw new KeyNotFoundException($"Season {id} not found.");
    }

    public void RenameSeason(Guid id, string name, string? displaySeriesName, string? resultsFolder)
    {
        var old = GetSeason(id);
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        Database.Exec(c, tx, "UPDATE season SET name=$n, display_series_name=$d, results_folder=$f, updated_utc=$t WHERE id=$id",
            ("$n", name.Trim()), ("$d", string.IsNullOrWhiteSpace(displaySeriesName) ? null : displaySeriesName), ("$f", resultsFolder), ("$t", Database.Now()), ("$id", id));
        Audit(c, tx, id, "Season", "season", id.ToString(), old.Name, name, "Season details edited.");
        tx.Commit();
        Changed(id);
    }

    public void DeleteSeason(Guid id)
    {
        using (var c = _db.Open())
        {
            Database.Exec(c, null, "DELETE FROM season WHERE id = $id", ("$id", id));
        }
        _cache.TryRemove(id, out _);
        var dir = Path.Combine(Paths.SeasonsDir, id.ToString("N"));
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); // only our own copies; original NR2003 files are never touched
        SeasonChanged?.Invoke(id);
    }

    private static Season MapSeason(SqliteDataReader r) => new()
    {
        Id = r.G("id"),
        Name = r.S("name"),
        Year = r.I("year"),
        Series = SeriesInfo.Parse(r.S("series_id")),
        DisplaySeriesName = r.SN("display_series_name"),
        ResultsFolder = r.SN("results_folder"),
        IsDemo = r.B("is_demo"),
        Notes = r.SN("notes"),
        CreatedUtc = DateTime.Parse(r.S("created_utc"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        UpdatedUtc = DateTime.Parse(r.S("updated_utc"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
    };

    // ================================================================== rules

    public SeasonRulesSnapshot GetRulesSnapshot(Guid seasonId)
    {
        using var c = _db.Open();
        return Database.Query(c, null, "SELECT * FROM season_rules_snapshot WHERE season_id=$s AND is_active=1", r =>
        {
            var rules = RulesetDefinition.FromJson(r.S("json"));
            var stored = r.S("hash");
            if (rules.ComputeHash() != stored) throw new InvalidDataException($"Rules snapshot for season {seasonId} failed its integrity hash check.");
            return new SeasonRulesSnapshot(r.G("id"), seasonId, r.S("ruleset_id"), r.I("ruleset_version"), stored, r.B("is_locked"), rules, DateTime.Parse(r.S("created_utc"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
        }, ("$s", seasonId)).Single();
    }

    /// <summary>Replaces a season's rules with a CUSTOM ruleset (or another preset). History is kept; standings recalculate.</summary>
    public void ReplaceRules(Guid seasonId, RulesetDefinition rules, string reason)
    {
        var season = GetSeason(seasonId);
        var old = GetRulesSnapshot(seasonId);
        var errors = new List<string>();
        if (rules.Series != season.Series) errors.Add("Rules must be for the season's series.");
        if (rules.IsLocked && (!RulesPresets.IsPresetId(rules.Id) || rules.ComputeHash() != RulesPresets.Get(rules.Id).ComputeHash()))
            errors.Add("A locked ruleset must be an unmodified historical preset.");
        errors.AddRange(RulesetValidator.Validate(rules, GetSchedule(seasonId).Count).Where(i => i.IsError).Select(i => i.Message));
        if (errors.Count > 0) throw new SeasonValidationException(errors);
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        InsertSnapshot(c, tx, seasonId, rules);
        Audit(c, tx, seasonId, "Rules", "season_rules_snapshot", seasonId.ToString(), $"{old.RulesetId} ({old.Hash[..12]})", $"{rules.Id} ({rules.ComputeHash()[..12]})", reason);
        tx.Commit();
        Changed(seasonId, "Rules changed");
    }

    public void SaveCustomRuleset(RulesetDefinition rules)
    {
        if (rules.IsLocked) throw new InvalidOperationException("Locked presets are not stored in the custom library.");
        using var c = _db.Open();
        Database.Exec(c, null, @"INSERT INTO custom_ruleset(id,name,derived_from_id,series_id,version,hash,json,created_utc,updated_utc) VALUES ($id,$n,$d,$s,$v,$h,$j,$t,$t)
            ON CONFLICT(id) DO UPDATE SET name=$n, version=$v, hash=$h, json=$j, updated_utc=$t",
            ("$id", rules.Id), ("$n", rules.Name), ("$d", rules.DerivedFromId), ("$s", rules.Series.Code()), ("$v", rules.Version), ("$h", rules.ComputeHash()), ("$j", rules.ToJson()), ("$t", Database.Now()));
    }

    public IReadOnlyList<RulesetDefinition> ListCustomRulesets()
    {
        using var c = _db.Open();
        return Database.Query(c, null, "SELECT json FROM custom_ruleset ORDER BY updated_utc DESC", r => RulesetDefinition.FromJson(r.S("json")));
    }

    public void DeleteCustomRuleset(string id)
    {
        using var c = _db.Open();
        Database.Exec(c, null, "DELETE FROM custom_ruleset WHERE id=$id", ("$id", id));
    }

    // ================================================================== schedule

    public IReadOnlyList<ScheduleEvent> GetSchedule(Guid seasonId)
    {
        using var c = _db.Open();
        return GetSchedule(c, null, seasonId);
    }

    private static List<ScheduleEvent> GetSchedule(SqliteConnection c, SqliteTransaction? tx, Guid seasonId) =>
        Database.Query(c, tx, "SELECT * FROM schedule_event WHERE season_id=$s ORDER BY race_index", r => new ScheduleEvent
        {
            Id = r.G("id"),
            SeasonId = seasonId,
            RaceIndex = r.I("race_index"),
            Track = r.S("track"),
            EventName = r.S("event_name"),
            Date = r.SN("event_date") is string d ? DateOnly.Parse(d, CultureInfo.InvariantCulture) : null,
            Laps = r.IN("laps"),
        }, ("$s", seasonId));

    public ScheduleEvent AddEvent(Guid seasonId, NewScheduleEvent e, int? atIndex = null)
    {
        var season = GetSeason(seasonId);
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        var events = GetSchedule(c, tx, seasonId);
        if (events.Count >= RulesetValidator.MaxRaces) throw new SeasonValidationException([$"A season can have at most {RulesetValidator.MaxRaces} races."]);
        var target = Math.Clamp(atIndex ?? events.Count + 1, 1, events.Count + 1);
        ShiftIndexes(c, tx, seasonId, from: target, delta: 1);
        var ev = new ScheduleEvent { Id = Guid.NewGuid(), SeasonId = seasonId, RaceIndex = target, Track = e.Track, EventName = string.IsNullOrWhiteSpace(e.EventName) ? $"Race {target}" : e.EventName, Date = e.Date, Laps = e.Laps };
        Database.Exec(c, tx, "INSERT INTO schedule_event(id,season_id,series_id,race_index,track,event_name,event_date,laps) VALUES ($id,$sid,$s,$i,$tr,$n,$d,$l)",
            ("$id", ev.Id), ("$sid", seasonId), ("$s", season.Series.Code()), ("$i", ev.RaceIndex), ("$tr", ev.Track), ("$n", ev.EventName), ("$d", ev.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ("$l", ev.Laps));
        Audit(c, tx, seasonId, "Schedule", "schedule_event", ev.Id.ToString(), null, $"{ev.RaceIndex}: {ev.EventName} @ {ev.Track}", "Race added to schedule.");
        tx.Commit();
        Changed(seasonId, "Schedule changed");
        return ev;
    }

    public void UpdateEvent(ScheduleEvent ev)
    {
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        Database.Exec(c, tx, "UPDATE schedule_event SET track=$tr, event_name=$n, event_date=$d, laps=$l WHERE id=$id AND season_id=$s",
            ("$tr", ev.Track), ("$n", ev.EventName), ("$d", ev.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ("$l", ev.Laps), ("$id", ev.Id), ("$s", ev.SeasonId));
        Audit(c, tx, ev.SeasonId, "Schedule", "schedule_event", ev.Id.ToString(), null, $"{ev.EventName} @ {ev.Track}", "Race details edited.");
        tx.Commit();
        Changed(ev.SeasonId);
    }

    /// <summary>Moves a race to a new calendar position. Results move with their event; standings replay in the new order.</summary>
    public void MoveEvent(Guid seasonId, Guid eventId, int newIndex)
    {
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        var events = GetSchedule(c, tx, seasonId);
        var ev = events.Single(e => e.Id == eventId);
        newIndex = Math.Clamp(newIndex, 1, events.Count);
        if (newIndex == ev.RaceIndex) { tx.Rollback(); return; }
        var reordered = events.Where(e => e.Id != eventId).ToList();
        reordered.Insert(newIndex - 1, ev);
        Renumber(c, tx, seasonId, reordered.Select(e => e.Id).ToList());
        Audit(c, tx, seasonId, "Schedule", "schedule_event", eventId.ToString(), ev.RaceIndex.ToString(CultureInfo.InvariantCulture), newIndex.ToString(CultureInfo.InvariantCulture), $"Race '{ev.EventName}' moved from position {ev.RaceIndex} to {newIndex}.");
        tx.Commit();
        Changed(seasonId, "Schedule reordered");
    }

    public void RemoveEvent(Guid seasonId, Guid eventId, bool deleteResults)
    {
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        var hasResults = Convert.ToInt32(Database.Scalar(c, tx, "SELECT COUNT(*) FROM scoring_revision WHERE event_id=$e", ("$e", eventId)), CultureInfo.InvariantCulture) > 0;
        if (hasResults && !deleteResults) throw new SeasonValidationException(["This race has imported results. Confirm deleting the results to remove it from the schedule."]);
        var events = GetSchedule(c, tx, seasonId);
        if (events.Count <= 1) throw new SeasonValidationException(["A season needs at least one race."]);
        var ev = events.Single(e => e.Id == eventId);
        Database.Exec(c, tx, "DELETE FROM schedule_event WHERE id=$e AND season_id=$s", ("$e", eventId), ("$s", seasonId));
        Renumber(c, tx, seasonId, events.Where(e => e.Id != eventId).Select(e => e.Id).ToList());
        Audit(c, tx, seasonId, "Schedule", "schedule_event", eventId.ToString(), $"{ev.RaceIndex}: {ev.EventName}", null, hasResults ? "Race and its results removed." : "Race removed.");
        tx.Commit();
        Changed(seasonId, "Schedule changed");
    }

    private static void ShiftIndexes(SqliteConnection c, SqliteTransaction tx, Guid seasonId, int from, int delta)
    {
        // two-phase to respect UNIQUE(season_id, race_index)
        Database.Exec(c, tx, "UPDATE schedule_event SET race_index = -(race_index + $d) WHERE season_id=$s AND race_index >= $f", ("$d", delta), ("$s", seasonId), ("$f", from));
        Database.Exec(c, tx, "UPDATE schedule_event SET race_index = -race_index WHERE season_id=$s AND race_index < 0", ("$s", seasonId));
    }

    private static void Renumber(SqliteConnection c, SqliteTransaction tx, Guid seasonId, List<Guid> orderedIds)
    {
        Database.Exec(c, tx, "UPDATE schedule_event SET race_index = -race_index - 1000 WHERE season_id=$s", ("$s", seasonId));
        for (var i = 0; i < orderedIds.Count; i++)
            Database.Exec(c, tx, "UPDATE schedule_event SET race_index=$i WHERE id=$id", ("$i", i + 1), ("$id", orderedIds[i]));
    }

    // ================================================================== participants

    public IReadOnlyList<Participant> GetParticipants(Guid seasonId)
    {
        using var c = _db.Open();
        return GetParticipants(c, null, seasonId);
    }

    internal static List<Participant> GetParticipants(SqliteConnection c, SqliteTransaction? tx, Guid seasonId) =>
        Database.Query(c, tx, "SELECT p.*, d.canonical_key FROM season_participant p JOIN driver_identity d ON d.id = p.driver_id WHERE p.season_id=$s ORDER BY p.registration_order", r => new Participant
        {
            Id = r.G("id"),
            SeasonId = seasonId,
            DriverId = r.G("driver_id"),
            DisplayName = r.S("display_name"),
            Team = r.SN("team"),
            DefaultCarNumber = r.SN("default_car_number"),
            Eligibility = ParseEligibility(r.S("eligibility")),
            RegistrationOrder = r.I("registration_order"),
            AttemptWaiver = r.B("attempt_waiver"),
            DashForCashWins = r.I("dash4cash_wins"),
            ChaseIneligible = r.B("chase_ineligible"),
            NumberLogoPath = r.SN("number_logo_path"),
            DriverKey = r.S("canonical_key"),
        }, ("$s", seasonId));

    public static EligibilityStatus ParseEligibility(string s) => s switch
    {
        "eligible" => EligibilityStatus.Eligible,
        "ineligible" => EligibilityStatus.Ineligible,
        _ => EligibilityStatus.NeedsReview,
    };

    public static string EligibilityCode(EligibilityStatus e) => e switch
    {
        EligibilityStatus.Eligible => "eligible",
        EligibilityStatus.Ineligible => "ineligible",
        _ => "needs_review",
    };

    /// <summary>Finds or creates the reference identity for a display name (exact canonical-key match only).</summary>
    internal Guid EnsureIdentity(SqliteConnection c, SqliteTransaction tx, string displayName, string? canonicalKey = null)
    {
        var key = canonicalKey ?? Catalog.KeyFor(displayName);
        var existing = Database.Scalar(c, tx, "SELECT id FROM driver_identity WHERE canonical_key=$k", ("$k", key)) as string;
        if (existing is not null)
        {
            AddAlias(c, tx, Guid.Parse(existing), displayName, "observed");
            return Guid.Parse(existing);
        }
        var id = Guid.NewGuid();
        Database.Exec(c, tx, "INSERT INTO driver_identity(id,canonical_key,display_name,created_utc) VALUES ($id,$k,$n,$t)", ("$id", id), ("$k", key), ("$n", displayName.Trim()), ("$t", Database.Now()));
        AddAlias(c, tx, id, displayName, "display");
        return id;
    }

    /// <summary>Stores a user-defined alias so future imports match this spelling to the driver automatically.</summary>
    public void AddAlias(Guid driverId, string alias)
    {
        if (string.IsNullOrWhiteSpace(alias)) throw new ArgumentException("Alias is empty.");
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        AddAlias(c, tx, driverId, alias.Trim(), "user");
        Audit(c, tx, null, "Roster", "driver_alias", driverId.ToString(), null, alias.Trim(), "Alias added by user.");
        tx.Commit();
    }

    internal static void AddAlias(SqliteConnection c, SqliteTransaction? tx, Guid driverId, string alias, string source)
    {
        var n = DriverNames.Normalize(alias);
        if (n.Length == 0) return;
        Database.Exec(c, tx, "INSERT OR IGNORE INTO driver_alias(id,driver_id,alias,normalized,source) VALUES ($id,$d,$a,$n,$s)",
            ("$id", Guid.NewGuid()), ("$d", driverId), ("$a", alias.Trim()), ("$n", n), ("$s", source));
    }

    public IReadOnlyList<(Guid DriverId, string Alias, string Normalized)> GetAliases(IEnumerable<Guid> driverIds)
    {
        var ids = driverIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        using var c = _db.Open();
        var list = new List<(Guid, string, string)>();
        foreach (var chunk in ids.Chunk(200))
        {
            var names = string.Join(",", chunk.Select((_, i) => "$p" + i));
            var args = chunk.Select((g, i) => ("$p" + i, (object?)g.ToString())).ToArray();
            list.AddRange(Database.Query(c, null, $"SELECT driver_id, alias, normalized FROM driver_alias WHERE driver_id IN ({names})", r => (r.G("driver_id"), r.S("alias"), r.S("normalized")), args));
        }
        return list;
    }

    internal Participant InsertParticipant(SqliteConnection c, SqliteTransaction tx, Guid seasonId, SeriesId series, string displayName, string? car, string? team, EligibilityStatus eligibility, int? order = null)
    {
        var driverId = EnsureIdentity(c, tx, displayName);
        var existing = GetParticipants(c, tx, seasonId).FirstOrDefault(p => p.DriverId == driverId);
        if (existing is not null) return existing;
        var reg = order ?? (Convert.ToInt32(Database.Scalar(c, tx, "SELECT IFNULL(MAX(registration_order),0) FROM season_participant WHERE season_id=$s", ("$s", seasonId)), CultureInfo.InvariantCulture) + 1);
        var p = new Participant
        {
            Id = Guid.NewGuid(),
            SeasonId = seasonId,
            DriverId = driverId,
            DisplayName = displayName.Trim(),
            Team = team,
            DefaultCarNumber = string.IsNullOrWhiteSpace(car) ? null : DriverNames.CarNumber(car),
            Eligibility = eligibility,
            RegistrationOrder = reg,
            DriverKey = Catalog.KeyFor(displayName),
        };
        Database.Exec(c, tx, "INSERT INTO season_participant(id,season_id,driver_id,display_name,team,default_car_number,eligibility,registration_order) VALUES ($id,$s,$d,$n,$t,$c,$e,$o)",
            ("$id", p.Id), ("$s", seasonId), ("$d", driverId), ("$n", p.DisplayName), ("$t", team), ("$c", p.DefaultCarNumber), ("$e", EligibilityCode(eligibility)), ("$o", reg));
        Database.Exec(c, tx, "INSERT OR REPLACE INTO declared_championship(id,season_id,driver_id,series_id,declared,source,updated_utc) VALUES ($id,$s,$d,$sr,$dec,$src,$t)",
            ("$id", Guid.NewGuid()), ("$s", seasonId), ("$d", driverId), ("$sr", series.Code()), ("$dec", eligibility == EligibilityStatus.Eligible), ("$src", eligibility == EligibilityStatus.NeedsReview ? "unknown — needs review" : "roster"), ("$t", Database.Now()));
        return p;
    }

    public Participant AddParticipant(Guid seasonId, NewRosterEntry entry)
    {
        var season = GetSeason(seasonId);
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        var p = InsertParticipant(c, tx, seasonId, season.Series, entry.DisplayName, entry.CarNumber, entry.Team, entry.Eligibility);
        Audit(c, tx, seasonId, "Roster", "season_participant", p.Id.ToString(), null, $"{p.DisplayName} #{p.DefaultCarNumber}", $"Driver added ({EligibilityCode(entry.Eligibility)}).");
        tx.Commit();
        Changed(seasonId, "Roster changed");
        return p;
    }

    /// <summary>Updates roster fields that affect eligibility/qualification; every change is audited with old/new values.</summary>
    public void UpdateParticipant(Participant updated, string explanation)
    {
        var season = GetSeason(updated.SeasonId);
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        var old = GetParticipants(c, tx, updated.SeasonId).Single(p => p.Id == updated.Id);
        Database.Exec(c, tx, @"UPDATE season_participant SET display_name=$n, team=$t, default_car_number=$c, eligibility=$e, attempt_waiver=$w,
            dash4cash_wins=$d4c, chase_ineligible=$ci, number_logo_path=$logo WHERE id=$id AND season_id=$s",
            ("$n", updated.DisplayName), ("$t", updated.Team), ("$c", updated.DefaultCarNumber), ("$e", EligibilityCode(updated.Eligibility)), ("$w", updated.AttemptWaiver),
            ("$d4c", updated.DashForCashWins), ("$ci", updated.ChaseIneligible), ("$logo", updated.NumberLogoPath), ("$id", updated.Id), ("$s", updated.SeasonId));
        if (old.Eligibility != updated.Eligibility)
            Database.Exec(c, tx, "INSERT OR REPLACE INTO declared_championship(id,season_id,driver_id,series_id,declared,source,updated_utc) VALUES ($id,$s,$d,$sr,$dec,$src,$t)",
                ("$id", Guid.NewGuid()), ("$s", updated.SeasonId), ("$d", updated.DriverId), ("$sr", season.Series.Code()), ("$dec", updated.Eligibility == EligibilityStatus.Eligible), ("$src", "manual: " + explanation), ("$t", Database.Now()));
        void Diff(string field, object? a, object? b)
        {
            var sa = Convert.ToString(a, CultureInfo.InvariantCulture);
            var sb = Convert.ToString(b, CultureInfo.InvariantCulture);
            if (sa != sb) Audit(c, tx, updated.SeasonId, "Roster", $"season_participant.{field}", updated.Id.ToString(), sa, sb, $"{updated.DisplayName}: {explanation}");
        }
        Diff("display_name", old.DisplayName, updated.DisplayName);
        Diff("team", old.Team, updated.Team);
        Diff("default_car_number", old.DefaultCarNumber, updated.DefaultCarNumber);
        Diff("eligibility", EligibilityCode(old.Eligibility), EligibilityCode(updated.Eligibility));
        Diff("attempt_waiver", old.AttemptWaiver, updated.AttemptWaiver);
        Diff("dash4cash_wins", old.DashForCashWins, updated.DashForCashWins);
        Diff("chase_ineligible", old.ChaseIneligible, updated.ChaseIneligible);
        Diff("number_logo_path", old.NumberLogoPath, updated.NumberLogoPath);
        tx.Commit();
        Changed(updated.SeasonId, "Roster changed");
    }

    public void RemoveParticipant(Guid seasonId, Guid participantId)
    {
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        var p = GetParticipants(c, tx, seasonId).Single(x => x.Id == participantId);
        var used = Convert.ToInt32(Database.Scalar(c, tx, "SELECT COUNT(*) FROM race_result WHERE season_id=$s AND driver_id=$d", ("$s", seasonId), ("$d", p.DriverId)), CultureInfo.InvariantCulture);
        if (used > 0) throw new SeasonValidationException([$"{p.DisplayName} has race results in this season and cannot be removed. Mark them ineligible instead."]);
        Database.Exec(c, tx, "DELETE FROM season_participant WHERE id=$id", ("$id", participantId));
        Audit(c, tx, seasonId, "Roster", "season_participant", participantId.ToString(), p.DisplayName, null, "Driver removed from roster.");
        tx.Commit();
        Changed(seasonId, "Roster changed");
    }

    // ================================================================== penalties & bonuses & overrides

    public IReadOnlyList<PenaltyRecord> GetPenalties(Guid seasonId)
    {
        using var c = _db.Open();
        return Database.Query(c, null, "SELECT * FROM penalty WHERE season_id=$s ORDER BY race_index, created_utc", r => new PenaltyRecord(r.G("id"), seasonId, r.G("driver_id"), r.I("race_index"), r.I("points_deducted"), r.B("remove_win_eligibility"), r.B("chase_ineligible"), r.S("reason"), Utc(r.S("created_utc"))), ("$s", seasonId));
    }

    public PenaltyRecord AddPenalty(Guid seasonId, Guid driverId, int raceIndex, int pointsDeducted, bool removeWinEligibility, bool chaseIneligible, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new SeasonValidationException(["A penalty needs an explanation."]);
        var p = new PenaltyRecord(Guid.NewGuid(), seasonId, driverId, raceIndex, pointsDeducted, removeWinEligibility, chaseIneligible, reason.Trim(), DateTime.UtcNow);
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        Database.Exec(c, tx, "INSERT INTO penalty(id,season_id,driver_id,race_index,points_deducted,remove_win_eligibility,chase_ineligible,reason,created_utc) VALUES ($id,$s,$d,$r,$p,$w,$c,$why,$t)",
            ("$id", p.Id), ("$s", seasonId), ("$d", driverId), ("$r", raceIndex), ("$p", pointsDeducted), ("$w", removeWinEligibility), ("$c", chaseIneligible), ("$why", p.Reason), ("$t", Database.Now()));
        Audit(c, tx, seasonId, "Penalty", "penalty", p.Id.ToString(), null, $"race {raceIndex}: −{pointsDeducted} pts{(removeWinEligibility ? ", win encumbered" : "")}{(chaseIneligible ? ", postseason ineligible" : "")}", p.Reason);
        tx.Commit();
        Changed(seasonId, "Penalty added");
        return p;
    }

    public void RemovePenalty(Guid seasonId, Guid penaltyId)
    {
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        Database.Exec(c, tx, "DELETE FROM penalty WHERE id=$id AND season_id=$s", ("$id", penaltyId), ("$s", seasonId));
        Audit(c, tx, seasonId, "Penalty", "penalty", penaltyId.ToString(), "penalty", null, "Penalty rescinded.");
        tx.Commit();
        Changed(seasonId, "Penalty removed");
    }

    public IReadOnlyList<BonusRecord> GetBonuses(Guid seasonId)
    {
        using var c = _db.Open();
        return Database.Query(c, null, "SELECT * FROM race_bonus WHERE season_id=$s ORDER BY race_index", r => new BonusRecord(r.G("id"), seasonId, r.G("driver_id"), r.I("race_index"), r.I("points"), r.S("reason"), Utc(r.S("created_utc"))), ("$s", seasonId));
    }

    public BonusRecord AddBonus(Guid seasonId, Guid driverId, int raceIndex, int points, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new SeasonValidationException(["A manual adjustment needs an explanation."]);
        var b = new BonusRecord(Guid.NewGuid(), seasonId, driverId, raceIndex, points, reason.Trim(), DateTime.UtcNow);
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        Database.Exec(c, tx, "INSERT INTO race_bonus(id,season_id,driver_id,race_index,points,reason,created_utc) VALUES ($id,$s,$d,$r,$p,$why,$t)",
            ("$id", b.Id), ("$s", seasonId), ("$d", driverId), ("$r", raceIndex), ("$p", points), ("$why", b.Reason), ("$t", Database.Now()));
        Audit(c, tx, seasonId, "Manual bonus", "race_bonus", b.Id.ToString(), null, $"race {raceIndex}: {points:+0;-0} pts", b.Reason);
        tx.Commit();
        Changed(seasonId, "Manual adjustment");
        return b;
    }

    public void RemoveBonus(Guid seasonId, Guid bonusId)
    {
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        Database.Exec(c, tx, "DELETE FROM race_bonus WHERE id=$id AND season_id=$s", ("$id", bonusId), ("$s", seasonId));
        Audit(c, tx, seasonId, "Manual bonus", "race_bonus", bonusId.ToString(), "bonus", null, "Manual adjustment removed.");
        tx.Commit();
        Changed(seasonId, "Manual adjustment removed");
    }

    public IReadOnlyList<EligibilityOverrideRecord> GetEligibilityOverrides(Guid seasonId)
    {
        using var c = _db.Open();
        return Database.Query(c, null, "SELECT * FROM eligibility_override WHERE season_id=$s", r => new EligibilityOverrideRecord(r.G("id"), seasonId, r.G("driver_id"), r.GN("event_id"), r.B("eligible"), r.S("reason"), Utc(r.S("created_utc"))), ("$s", seasonId));
    }

    /// <summary>Entry-specific eligibility (e.g. the 2016 finale restriction for certain 2015 Cup Chase drivers).</summary>
    public void SetEventEligibility(Guid seasonId, Guid driverId, Guid eventId, bool eligible, string reason)
    {
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        Database.Exec(c, tx, "DELETE FROM eligibility_override WHERE season_id=$s AND driver_id=$d AND event_id=$e", ("$s", seasonId), ("$d", driverId), ("$e", eventId));
        Database.Exec(c, tx, "INSERT INTO eligibility_override(id,season_id,driver_id,event_id,eligible,reason,created_utc) VALUES ($id,$s,$d,$e,$el,$r,$t)",
            ("$id", Guid.NewGuid()), ("$s", seasonId), ("$d", driverId), ("$e", eventId), ("$el", eligible), ("$r", reason), ("$t", Database.Now()));
        Audit(c, tx, seasonId, "Eligibility", "eligibility_override", driverId.ToString(), null, eligible ? "eligible" : "ineligible", $"Event-specific eligibility: {reason}");
        tx.Commit();
        Changed(seasonId, "Eligibility override");
    }

    // ================================================================== results access

    public IReadOnlyList<ScoringRevision> GetRevisions(Guid seasonId, Guid? eventId = null)
    {
        using var c = _db.Open();
        return GetRevisions(c, null, seasonId, eventId);
    }

    internal static List<ScoringRevision> GetRevisions(SqliteConnection c, SqliteTransaction? tx, Guid seasonId, Guid? eventId) =>
        Database.Query(c, tx, "SELECT * FROM scoring_revision WHERE season_id=$s AND ($e IS NULL OR event_id=$e) ORDER BY event_id, revision_number", r => new ScoringRevision
        {
            Id = r.G("id"),
            SeasonId = seasonId,
            EventId = r.G("event_id"),
            RevisionNumber = r.I("revision_number"),
            ImportedFileId = r.GN("imported_file_id"),
            IsActive = r.B("is_active"),
            TotalLaps = r.IN("total_laps"),
            LapsLedKnown = r.B("laps_led_known"),
            StagesKnown = r.B("stages_known"),
            FastestLapKnown = r.B("fastest_lap_known"),
            Reason = r.S("reason"),
            CreatedUtc = Utc(r.S("created_utc")),
        }, ("$s", seasonId), ("$e", eventId?.ToString()));

    public IReadOnlyList<StoredRaceResult> GetRevisionResults(Guid revisionId)
    {
        using var c = _db.Open();
        return GetRevisionResults(c, null, revisionId);
    }

    internal static List<StoredRaceResult> GetRevisionResults(SqliteConnection c, SqliteTransaction? tx, Guid revisionId) =>
        Database.Query(c, tx, "SELECT * FROM race_result WHERE revision_id=$r ORDER BY finish_position", MapResult, ("$r", revisionId));

    private static StoredRaceResult MapResult(SqliteDataReader r) => new()
    {
        Id = r.G("id"),
        RevisionId = r.G("revision_id"),
        DriverId = r.G("driver_id"),
        CarNumber = r.S("car_number"),
        RawDriverName = r.S("raw_driver_name"),
        FinishPosition = r.I("finish_position"),
        StartPosition = r.IN("start_position"),
        LapsCompleted = r.IN("laps_completed"),
        LapsLed = r.IN("laps_led"),
        Status = r.S("status"),
        Stage1Position = r.IN("stage1_position"),
        Stage2Position = r.IN("stage2_position"),
        FastestLap = r.B("fastest_lap"),
        Disqualified = r.B("disqualified"),
        LedLapOverride = r.BN("led_lap_override"),
        MostLapsLedOverride = r.BN("most_led_override"),
        EligibleOverride = r.BN("eligible_override"),
        EligibilityReason = r.SN("eligibility_reason"),
        DataOrigin = r.S("data_origin"),
        RawCellsJson = r.SN("raw_cells_json"),
    };

    public IReadOnlyList<ImportedFileRecord> GetImportedFiles(Guid seasonId)
    {
        using var c = _db.Open();
        return GetImportedFiles(c, null, seasonId);
    }

    internal static List<ImportedFileRecord> GetImportedFiles(SqliteConnection c, SqliteTransaction? tx, Guid seasonId) =>
        Database.Query(c, tx, "SELECT * FROM imported_file WHERE season_id=$s ORDER BY imported_utc", r => new ImportedFileRecord(r.G("id"), seasonId, r.G("event_id"), r.S("sha256"), r.S("original_path"), r.S("stored_path"), r.GetInt64(r.GetOrdinal("size_bytes")), r.S("parser_format"), r.D("confidence"), Utc(r.S("imported_utc"))), ("$s", seasonId));

    /// <summary>Event-specific car number for a driver (the number used at that race).</summary>
    public IReadOnlyDictionary<(Guid EventId, Guid DriverId), string> GetEntryNumbers(Guid seasonId)
    {
        using var c = _db.Open();
        return Database.Query(c, null, "SELECT event_id, driver_id, car_number FROM driver_entry WHERE season_id=$s", r => (r.G("event_id"), r.G("driver_id"), r.S("car_number")), ("$s", seasonId))
            .GroupBy(x => (x.Item1, x.Item2)).ToDictionary(g => g.Key, g => g.First().Item3);
    }

    public IReadOnlyList<AuditEventRecord> GetAudit(Guid? seasonId, int max = 2000)
    {
        using var c = _db.Open();
        return Database.Query(c, null, "SELECT * FROM audit_event WHERE ($s IS NULL OR season_id=$s) ORDER BY utc DESC LIMIT $m",
            r => new AuditEventRecord(r.G("id"), r.GN("season_id"), Utc(r.S("utc")), r.S("category"), r.S("entity"), r.SN("entity_id"), r.SN("old_value"), r.SN("new_value"), r.S("explanation")),
            ("$s", seasonId?.ToString()), ("$m", max));
    }

    // ================================================================== calculation

    public SeasonCalcInput BuildCalcInput(Guid seasonId)
    {
        using var c = _db.Open();
        var rules = GetRulesSnapshot(seasonId).Rules;
        var schedule = GetSchedule(c, null, seasonId);
        var participants = GetParticipants(c, null, seasonId);
        var overrides = GetEligibilityOverrides(seasonId);
        var results = new List<RaceResultInput>();
        foreach (var rev in GetRevisions(c, null, seasonId, null).Where(r => r.IsActive))
        {
            var ev = schedule.FirstOrDefault(e => e.Id == rev.EventId);
            if (ev is null) continue;
            var rows = GetRevisionResults(c, null, rev.Id);
            results.Add(new RaceResultInput
            {
                EventId = rev.EventId,
                RaceIndex = ev.RaceIndex,
                TotalLaps = rev.TotalLaps,
                LapsLedKnown = rev.LapsLedKnown,
                StagesKnown = rev.StagesKnown,
                FastestLapKnown = rev.FastestLapKnown,
                Entries = rows.Select(x =>
                {
                    var ov = overrides.FirstOrDefault(o => o.DriverId == x.DriverId && o.EventId == rev.EventId);
                    return new RaceEntryInput
                    {
                        DriverId = x.DriverId,
                        CarNumber = x.CarNumber,
                        FinishPosition = x.FinishPosition,
                        StartPosition = x.StartPosition,
                        LapsCompleted = x.LapsCompleted,
                        LapsLed = x.LapsLed,
                        Status = x.Status,
                        Stage1Position = x.Stage1Position,
                        Stage2Position = x.Stage2Position,
                        FastestLap = x.FastestLap,
                        Disqualified = x.Disqualified,
                        LedLapOverride = x.LedLapOverride,
                        MostLapsLedOverride = x.MostLapsLedOverride,
                        PointsEligibleOverride = ov?.Eligible ?? x.EligibleOverride,
                        EligibilityOverrideReason = ov?.Reason ?? x.EligibilityReason,
                    };
                }).ToList(),
            });
        }
        return new SeasonCalcInput
        {
            Rules = rules,
            Schedule = schedule.Select(e => new ScheduledRaceInput(e.Id, e.RaceIndex, e.EventName, e.Track)).ToList(),
            Results = results,
            Participants = participants.Select(p => new ParticipantInput
            {
                DriverId = p.DriverId,
                DisplayName = p.DisplayName,
                Eligibility = p.Eligibility,
                RegistrationOrder = p.RegistrationOrder,
                AttemptWaiver = p.AttemptWaiver,
                DashForCashWins = p.DashForCashWins,
                ChaseIneligible = p.ChaseIneligible,
            }).ToList(),
            Penalties = GetPenalties(seasonId).Select(p => new PenaltyInput { Id = p.Id, DriverId = p.DriverId, RaceIndex = p.RaceIndex, PointsDeducted = p.PointsDeducted, RemoveWinEligibility = p.RemoveWinEligibility, ChaseIneligible = p.ChaseIneligible, Reason = p.Reason }).ToList(),
            ManualBonuses = GetBonuses(seasonId).Select(b => new ManualBonusInput { DriverId = b.DriverId, RaceIndex = b.RaceIndex, Points = b.Points, Reason = b.Reason }).ToList(),
        };
    }

    public ChampionshipResult GetResult(Guid seasonId) => _cache.TryGetValue(seasonId, out var r) ? r : Recalculate(seasonId, "Load");

    /// <summary>Replays the season from race 1 under its own snapshot and stores the derived ledger in one transaction.</summary>
    public ChampionshipResult Recalculate(Guid seasonId, string reason)
    {
        var input = BuildCalcInput(seasonId);
        var result = RulesEngineFactory.Calculate(input);
        var schedule = input.Schedule.ToDictionary(s => s.RaceIndex);
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        foreach (var t in new[] { "race_points_ledger", "standings_snapshot", "chase_seed", "playoff_round", "playoff_round_driver_status" })
            Database.Exec(c, tx, $"DELETE FROM {t} WHERE season_id=$s", ("$s", seasonId));

        foreach (var sheet in result.Races)
        foreach (var s in sheet.Scores)
        {
            Database.Exec(c, tx, @"INSERT INTO race_points_ledger(season_id,event_id,race_index,driver_id,car_number,official_pos,base_points,win_bonus,led_lap_bonus,most_led_bonus,stage1_points,stage2_points,fastest_lap,manual_adj,penalty_adj,total,provisional,notes)
                VALUES ($s,$e,$r,$d,$c,$p,$b,$w,$l,$m,$s1,$s2,$f,$ma,$pa,$t,$pr,$n)",
                ("$s", seasonId), ("$e", sheet.EventId), ("$r", sheet.RaceIndex), ("$d", s.DriverId), ("$c", s.CarNumber), ("$p", s.OfficialPosition), ("$b", s.BasePoints), ("$w", s.WinBonus),
                ("$l", s.LedLapBonus), ("$m", s.MostLapsLedBonus), ("$s1", s.Stage1Points), ("$s2", s.Stage2Points), ("$f", s.FastestLapPoints), ("$ma", s.ManualAdjustment), ("$pa", s.PenaltyAdjustment),
                ("$t", s.Total), ("$pr", s.Provisional), ("$n", string.Join(" | ", s.Notes)));
        }
        foreach (var snap in result.Snapshots)
        foreach (var row in snap.Rows)
        {
            Database.Exec(c, tx, @"INSERT OR REPLACE INTO standings_snapshot(season_id,after_race,phase,driver_id,rank,points,season_points,wins,top5,top10,starts,points_race,chase_status,status_text)
                VALUES ($s,$a,$ph,$d,$r,$p,$sp,$w,$t5,$t10,$st,$pr,$cs,$tx)",
                ("$s", seasonId), ("$a", snap.AfterRaceIndex), ("$ph", snap.Phase), ("$d", row.DriverId), ("$r", row.Rank), ("$p", row.Points), ("$sp", row.SeasonPoints), ("$w", row.Wins), ("$t5", row.Top5),
                ("$t10", row.Top10), ("$st", row.Starts), ("$pr", row.PointsThisRace), ("$cs", row.ChaseStatus.ToString()), ("$tx", row.ChaseStatusText));
        }
        if (result.Chase is { IsProjection: false } chase)
        {
            foreach (var seed in chase.Seeds)
                Database.Exec(c, tx, "INSERT INTO chase_seed(season_id,driver_id,seed,start_points,qualified_by,explanation) VALUES ($s,$d,$n,$p,$q,$e)",
                    ("$s", seasonId), ("$d", seed.DriverId), ("$n", seed.Seed), ("$p", seed.StartingPoints), ("$q", seed.QualifiedBy.ToString()), ("$e", seed.Explanation));
            foreach (var round in chase.Rounds)
            {
                Database.Exec(c, tx, "INSERT INTO playoff_round(season_id,round_index,name,state,first_race,last_race) VALUES ($s,$i,$n,$st,$f,$l)",
                    ("$s", seasonId), ("$i", round.Index), ("$n", round.Definition.Name), ("$st", round.State.ToString()), ("$f", round.FirstRace), ("$l", round.LastRace));
                foreach (var d in round.Drivers)
                    Database.Exec(c, tx, "INSERT INTO playoff_round_driver_status(season_id,round_index,driver_id,points,status,explanation) VALUES ($s,$i,$d,$p,$st,$e)",
                        ("$s", seasonId), ("$i", round.Index), ("$d", d.DriverId), ("$p", d.Points), ("$st", d.Status.ToString()), ("$e", d.Explanation));
            }
        }
        var previousChampion = Database.Scalar(c, tx, "SELECT champion_id FROM calculation_run WHERE season_id=$s ORDER BY created_utc DESC LIMIT 1", ("$s", seasonId)) as string;
        Database.Exec(c, tx, "INSERT INTO calculation_run(id,season_id,rules_hash,completed_races,champion_id,reason,created_utc) VALUES ($id,$s,$h,$n,$c,$r,$t)",
            ("$id", Guid.NewGuid()), ("$s", seasonId), ("$h", result.RulesHash), ("$n", result.CompletedRaces), ("$c", result.ChampionId), ("$r", reason), ("$t", Database.Now()));
        if (reason != "Load" && previousChampion != result.ChampionId?.ToString())
            Audit(c, tx, seasonId, "Champion", "calculation_run", null, previousChampion, result.ChampionId?.ToString(), result.ChampionId is null ? "Champion cleared by recalculation." : result.ChampionExplanation);
        Database.Exec(c, tx, "UPDATE season SET updated_utc=$t WHERE id=$s", ("$t", Database.Now()), ("$s", seasonId));
        tx.Commit();
        _cache[seasonId] = result;
        return result;
    }

    internal void Changed(Guid seasonId, string reason = "Edit")
    {
        _cache.TryRemove(seasonId, out _);
        Recalculate(seasonId, reason);
        SeasonChanged?.Invoke(seasonId);
    }

    internal static void Audit(SqliteConnection c, SqliteTransaction? tx, Guid? seasonId, string category, string entity, string? entityId, string? oldValue, string? newValue, string explanation) =>
        Database.Exec(c, tx, "INSERT INTO audit_event(id,season_id,utc,category,entity,entity_id,old_value,new_value,explanation) VALUES ($id,$s,$t,$c,$e,$eid,$o,$n,$x)",
            ("$id", Guid.NewGuid()), ("$s", seasonId), ("$t", Database.Now()), ("$c", category), ("$e", entity), ("$eid", entityId), ("$o", oldValue), ("$n", newValue), ("$x", explanation));

    private static DateTime Utc(string s) => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
