using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NR2003.SeasonManager.Core.Calculation;
using NR2003.SeasonManager.Core.Domain;
using NR2003.SeasonManager.Infrastructure.Catalog;
using NR2003.SeasonManager.Infrastructure.Persistence;
using NR2003.SeasonManager.Infrastructure.Seasons;

namespace NR2003.SeasonManager.Infrastructure.Import;

public enum DuplicateStatus
{
    New,
    /// <summary>The identical file was already imported into this race.</summary>
    SameFileSameEvent,
    /// <summary>The identical file is already scored for a DIFFERENT race of this season.</summary>
    SameFileOtherEvent,
    /// <summary>This race already has results from another file.</summary>
    EventAlreadyScored,
}

public enum ImportMode
{
    New,
    ReplaceWithRevision,
    ReassignFromOtherEvent,
}

public sealed record ImportRowPreview
{
    public required ParsedResultRow Row { get; init; }
    public required DriverMatch Match { get; init; }
    public Guid PreviewDriverId { get; init; }
    public DriverRaceScore? PreviewScore { get; init; }
    /// <summary>Driver name + car number (+ team) checked against the number database for the season.</summary>
    public PairingCheck? Pairing { get; init; }
}

public sealed record ImportPreview
{
    public Guid SeasonId { get; init; }
    public Guid EventId { get; init; }
    public int RaceIndex { get; init; }
    public string EventName { get; init; } = "";
    public string FilePath { get; init; } = "";
    public string Sha256 { get; init; } = "";
    public long SizeBytes { get; init; }
    public string Html { get; init; } = "";
    public byte[] SourceBytes { get; init; } = [];
    public required ParsedExport Parsed { get; init; }
    public IReadOnlyList<ImportRowPreview> Rows { get; init; } = [];
    public DuplicateStatus Duplicate { get; init; }
    public string? DuplicateMessage { get; init; }
    public Guid? OtherEventId { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public IReadOnlyList<string> Errors { get; init; } = [];
    public bool RulesUseStages { get; init; }
    public bool RulesUseFastestLap { get; init; }
    public bool RulesUseLapLeaderBonuses { get; init; }
    public RaceScoreSheet? PointsPreview { get; init; }
    public StandingsSnapshot? StandingsPreview { get; init; }
    public bool CanCommit => Parsed.Success && Errors.Count == 0;
}

public sealed record RowDecision
{
    /// <summary>Map the row to this existing season driver (identity id).</summary>
    public Guid? MapToDriverId { get; init; }
    /// <summary>Create a new driver even if a suggestion exists.</summary>
    public bool ForceNewDriver { get; init; }
    /// <summary>Accept the best (even low-confidence) suggestion.</summary>
    public bool AcceptSuggestion { get; init; }
    public int? Stage1Position { get; init; }
    public int? Stage2Position { get; init; }
    public bool FastestLap { get; init; }
    public bool? LedLap { get; init; }
    public bool? MostLapsLed { get; init; }
    public bool Disqualified { get; init; }
    public bool? EligibleOverride { get; init; }
    public string? EligibilityReason { get; init; }
    /// <summary>Quick assign: record this row as this driver (number-database spelling), matched to the roster or added.</summary>
    public string? PairDriverName { get; init; }
    /// <summary>Quick assign: the car number to record (the number the driver ran that season).</summary>
    public string? PairCarNumber { get; init; }
    /// <summary>Quick assign: team for the driver's season roster entry.</summary>
    public string? PairTeam { get; init; }
}

public sealed record ImportDecisions
{
    public ImportMode Mode { get; init; } = ImportMode.New;
    public IReadOnlyDictionary<int, RowDecision> Rows { get; init; } = new Dictionary<int, RowDecision>();
    public bool StagesKnown { get; init; }
    public bool FastestLapKnown { get; init; }
    /// <summary>Set true when the user supplied laps-led data for an export that lacked it.</summary>
    public bool? LapsLedKnownOverride { get; init; }
    public EligibilityStatus NewDriverEligibility { get; init; } = EligibilityStatus.NeedsReview;
    public string Reason { get; init; } = "Imported NR2003 HTML results";
}

public sealed record ImportCommitResult(Guid RevisionId, Guid ImportedFileId, int RevisionNumber, ChampionshipResult Result, IReadOnlyList<string> Messages);

public sealed record ResultCorrection
{
    public Guid DriverId { get; init; }
    public int? FinishPosition { get; init; }
    public string? CarNumber { get; init; }
    public int? LapsLed { get; init; }
    public bool? LedLap { get; init; }
    public bool? MostLapsLed { get; init; }
    public int? Stage1Position { get; init; }
    public int? Stage2Position { get; init; }
    public bool? FastestLap { get; init; }
    public bool? Disqualified { get; init; }
    public bool? EligibleOverride { get; init; }
    public string? EligibilityReason { get; init; }
    public Guid? ReassignToDriverId { get; init; }
    public bool ClearStageData { get; init; }
}

public sealed class ImportException(string message, DuplicateStatus? duplicate = null) : Exception(message)
{
    public DuplicateStatus? Duplicate { get; } = duplicate;
}

/// <summary>NR2003 HTML import pipeline: preview → match → supplement → commit (transaction) → recalculate.</summary>
public sealed class ImportService
{
    private readonly SeasonService _seasons;

    public ImportService(SeasonService seasons) => _seasons = seasons;

    public static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static string DecodeHtml(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); } // old Windows exports
    }

    public ImportPreview Preview(Guid seasonId, Guid eventId, string filePath)
    {
        if (!File.Exists(filePath)) throw new ImportException($"File not found: {filePath}");
        var bytes = File.ReadAllBytes(filePath);
        return Preview(seasonId, eventId, bytes, filePath);
    }

    public ImportPreview Preview(Guid seasonId, Guid eventId, byte[] bytes, string sourcePath)
    {
        var season = _seasons.GetSeason(seasonId);
        var schedule = _seasons.GetSchedule(seasonId);
        var ev = schedule.FirstOrDefault(e => e.Id == eventId) ?? throw new ImportException("The selected race is not on this season's schedule.");
        var rules = _seasons.GetRulesSnapshot(seasonId).Rules;
        var html = DecodeHtml(bytes);
        var hash = Sha256Hex(bytes);
        var parsed = Nr2003ResultsParser.Parse(html, Path.GetFileName(sourcePath));

        var warnings = parsed.Warnings.Select(w => w.Message).ToList();
        var errors = parsed.Errors.Select(e => e.Message).ToList();

        // duplicate / idempotency checks
        var files = _seasons.GetImportedFiles(seasonId);
        var revisions = _seasons.GetRevisions(seasonId);
        var sameFile = files.Where(f => f.Sha256 == hash).ToList();
        var activeFileIds = revisions.Where(r => r.IsActive && r.ImportedFileId is not null).Select(r => r.ImportedFileId!.Value).ToHashSet();
        var dup = DuplicateStatus.New;
        string? dupMsg = null;
        Guid? otherEvent = null;
        var sameHere = sameFile.FirstOrDefault(f => f.EventId == eventId && activeFileIds.Contains(f.Id));
        var sameElsewhere = sameFile.FirstOrDefault(f => f.EventId != eventId && activeFileIds.Contains(f.Id));
        if (sameHere is not null)
        {
            dup = DuplicateStatus.SameFileSameEvent;
            dupMsg = $"This exact file (SHA-256 {hash[..12]}…) is already the scored result for race {ev.RaceIndex}. Importing it again changes nothing. View the existing result, or replace it with a new revision.";
        }
        else if (sameElsewhere is not null)
        {
            var other = schedule.First(e => e.Id == sameElsewhere.EventId);
            dup = DuplicateStatus.SameFileOtherEvent;
            otherEvent = other.Id;
            dupMsg = $"This exact file is already scored as race {other.RaceIndex} ({other.EventName}). Importing it here requires an explicit reassignment, which removes it from race {other.RaceIndex}.";
        }
        else if (revisions.Any(r => r.IsActive && r.EventId == eventId))
        {
            dup = DuplicateStatus.EventAlreadyScored;
            dupMsg = $"Race {ev.RaceIndex} already has results. Reconcile changes by replacing them with a new revision (all later standings are recalculated).";
        }

        if (parsed.SeriesHint is string hint && SeriesInfo.TryParse(hint, out var hinted) && hinted != season.Series)
            warnings.Add($"The export mentions the {SeriesInfo.ShortName(hinted)} series, but this season is {SeriesInfo.ShortName(season.Series)}. Check you picked the right season.");
        if (ev.Laps is int laps && parsed.TotalLaps is int pl && pl > laps)
            warnings.Add($"Export shows {pl} laps but the schedule lists {laps}.");

        // matching
        var roster = _seasons.GetParticipants(seasonId);
        var matcher = new DriverMatcher(roster, _seasons.GetAliases(roster.Select(r => r.DriverId)), _seasons.Catalog, season.Series, season.Year);
        var rows = new List<ImportRowPreview>();
        var tempIds = new Dictionary<int, Guid>();
        foreach (var row in parsed.Rows)
        {
            var match = matcher.Match(row.DriverName, row.CarNumber, ev.RaceIndex);
            var id = match.Best.DriverId ?? DeterministicTempId(row.RowNumber);
            if (match.Best.DriverId is null) tempIds[row.RowNumber] = id;
            var rosterDriver = match.Best.DriverId is Guid mid ? roster.FirstOrDefault(p => p.DriverId == mid) : null;
            var pairing = _seasons.Catalog.Check(season.Series, season.Year, match.Best.Kind == MatchKind.New ? row.DriverName : match.Best.DisplayName, row.CarNumber, row.Team ?? rosterDriver?.Team ?? match.Best.Team);
            rows.Add(new ImportRowPreview { Row = row, Match = match, PreviewDriverId = id, Pairing = pairing });
            warnings.AddRange(match.Warnings.Select(w => $"Row {row.RowNumber}: {w}"));
            if (match.NeedsReview) warnings.Add($"Row {row.RowNumber}: '{row.DriverName}' needs review ({match.Best.Reason}).");
        }
        foreach (var g in rows.Where(r => r.Match.Best.DriverId is not null).GroupBy(r => r.Match.Best.DriverId))
            if (g.Count() > 1) errors.Add($"{g.First().Match.Best.DisplayName} is matched by {g.Count()} rows ({string.Join(", ", g.Select(r => r.Row.DriverName))}); map them to different drivers.");

        // points preview: replay the season with this race in place (nothing is written)
        RaceScoreSheet? sheet = null;
        StandingsSnapshot? standings = null;
        if (parsed.Success && errors.Count == 0)
        {
            var input = _seasons.BuildCalcInput(seasonId);
            var entries = rows.Select(r => new RaceEntryInput
            {
                DriverId = r.PreviewDriverId,
                CarNumber = r.Row.CarNumber,
                FinishPosition = r.Row.Position ?? 0,
                StartPosition = r.Row.StartPosition,
                LapsCompleted = r.Row.Laps,
                LapsLed = r.Row.LapsLed,
                Status = r.Row.Status,
            }).ToList();
            var participants = input.Participants.ToList();
            foreach (var r in rows.Where(r => tempIds.ContainsKey(r.Row.RowNumber)))
                participants.Add(new ParticipantInput { DriverId = r.PreviewDriverId, DisplayName = r.Row.DriverName, Eligibility = EligibilityStatus.NeedsReview, RegistrationOrder = 100000 + r.Row.RowNumber });
            var results = input.Results.Where(x => x.EventId != eventId && (dup != DuplicateStatus.SameFileOtherEvent || x.EventId != otherEvent)).ToList();
            results.Add(new RaceResultInput { EventId = eventId, RaceIndex = ev.RaceIndex, TotalLaps = parsed.TotalLaps, LapsLedKnown = parsed.HasLapsLed, Entries = entries });
            var calc = RulesEngineFactory.Calculate(input with { Results = results, Participants = participants });
            sheet = calc.Races.FirstOrDefault(x => x.EventId == eventId);
            standings = calc.Snapshots.FirstOrDefault(s => s.AfterRaceIndex == ev.RaceIndex) ?? calc.Current;
            if (sheet is not null)
                rows = rows.Select(r => r with { PreviewScore = sheet.Scores.FirstOrDefault(s => s.DriverId == r.PreviewDriverId) }).ToList();
        }

        return new ImportPreview
        {
            SeasonId = seasonId,
            EventId = eventId,
            RaceIndex = ev.RaceIndex,
            EventName = ev.EventName,
            FilePath = sourcePath,
            Sha256 = hash,
            SizeBytes = bytes.Length,
            Html = html,
            SourceBytes = bytes,
            Parsed = parsed,
            Rows = rows,
            Duplicate = dup,
            DuplicateMessage = dupMsg,
            OtherEventId = otherEvent,
            Warnings = warnings.Distinct().ToList(),
            Errors = errors,
            RulesUseStages = rules.Bonuses.UsesStages,
            RulesUseFastestLap = rules.Bonuses.UsesFastestLap,
            RulesUseLapLeaderBonuses = rules.Bonuses.UsesLapLeaderBonuses,
            PointsPreview = sheet,
            StandingsPreview = standings,
        };
    }

    private static Guid DeterministicTempId(int row) => new($"ffffffff-0000-0000-0000-{row:D12}");

    public ImportCommitResult Commit(ImportPreview preview, ImportDecisions? decisions = null)
    {
        decisions ??= new ImportDecisions();
        if (!preview.CanCommit) throw new ImportException("This export has errors and cannot be imported: " + string.Join(" ", preview.Errors.Concat(preview.Parsed.Errors.Select(e => e.Message))));
        switch (preview.Duplicate)
        {
            case DuplicateStatus.SameFileSameEvent when decisions.Mode != ImportMode.ReplaceWithRevision:
                throw new ImportException(preview.DuplicateMessage!, preview.Duplicate);
            case DuplicateStatus.SameFileOtherEvent when decisions.Mode != ImportMode.ReassignFromOtherEvent:
                throw new ImportException(preview.DuplicateMessage!, preview.Duplicate);
            case DuplicateStatus.EventAlreadyScored when decisions.Mode != ImportMode.ReplaceWithRevision:
                throw new ImportException(preview.DuplicateMessage!, preview.Duplicate);
        }

        var season = _seasons.GetSeason(preview.SeasonId);
        var messages = new List<string>();
        var importsDir = _seasons.Paths.SeasonImportsDir(preview.SeasonId);
        var stored = Path.Combine(importsDir, preview.Sha256 + ".html");
        if (!File.Exists(stored))
        {
            // immutable copy of the source HTML; the original NR2003 file is never modified or moved
            var tmp = stored + ".tmp";
            File.WriteAllBytes(tmp, preview.SourceBytes.Length > 0 ? preview.SourceBytes : Encoding.UTF8.GetBytes(preview.Html));
            File.Move(tmp, stored);
        }

        Guid revisionId, fileId;
        int revNo;
        using (var c = _seasons.Db.Open())
        using (var tx = c.BeginTransaction())
        {
            if (decisions.Mode == ImportMode.ReassignFromOtherEvent && preview.OtherEventId is Guid other)
            {
                Database.Exec(c, tx, "UPDATE scoring_revision SET is_active=0 WHERE season_id=$s AND event_id=$e", ("$s", preview.SeasonId), ("$e", other));
                SeasonService.Audit(c, tx, preview.SeasonId, "Import", "scoring_revision", other.ToString(), "active", "inactive", $"File {preview.Sha256[..12]} reassigned to race {preview.RaceIndex} by explicit user choice.");
                messages.Add("Removed the file's results from the previously assigned race.");
            }

            fileId = Guid.NewGuid();
            Database.Exec(c, tx, "INSERT INTO imported_file(id,season_id,event_id,sha256,original_path,stored_path,size_bytes,parser_format,confidence,imported_utc) VALUES ($id,$s,$e,$h,$o,$p,$z,$f,$c,$t)",
                ("$id", fileId), ("$s", preview.SeasonId), ("$e", preview.EventId), ("$h", preview.Sha256), ("$o", preview.FilePath), ("$p", stored), ("$z", preview.SizeBytes), ("$f", preview.Parsed.FormatName), ("$c", preview.Parsed.Confidence), ("$t", Database.Now()));

            Database.Exec(c, tx, "UPDATE scoring_revision SET is_active=0 WHERE season_id=$s AND event_id=$e", ("$s", preview.SeasonId), ("$e", preview.EventId));
            revNo = Convert.ToInt32(Database.Scalar(c, tx, "SELECT IFNULL(MAX(revision_number),0)+1 FROM scoring_revision WHERE event_id=$e", ("$e", preview.EventId)), CultureInfo.InvariantCulture);
            revisionId = Guid.NewGuid();
            var userLapData = decisions.Rows.Values.Any(r => r.LedLap.HasValue || r.MostLapsLed.HasValue);
            Database.Exec(c, tx, "INSERT INTO scoring_revision(id,season_id,event_id,revision_number,imported_file_id,is_active,total_laps,laps_led_known,stages_known,fastest_lap_known,reason,created_utc) VALUES ($id,$s,$e,$n,$f,1,$tl,$ll,$st,$fl,$r,$t)",
                ("$id", revisionId), ("$s", preview.SeasonId), ("$e", preview.EventId), ("$n", revNo), ("$f", fileId), ("$tl", preview.Parsed.TotalLaps),
                ("$ll", decisions.LapsLedKnownOverride ?? preview.Parsed.HasLapsLed), ("$st", decisions.StagesKnown), ("$fl", decisions.FastestLapKnown), ("$r", decisions.Reason), ("$t", Database.Now()));

            var roster = SeasonService.GetParticipants(c, tx, preview.SeasonId);
            var used = new HashSet<Guid>();
            foreach (var r in preview.Rows)
            {
                decisions.Rows.TryGetValue(r.Row.RowNumber, out var d);
                Guid driverId;
                var carNumber = string.IsNullOrWhiteSpace(d?.PairCarNumber) ? r.Row.CarNumber : DriverNames.CarNumber(d.PairCarNumber);
                var pairKey = string.IsNullOrWhiteSpace(d?.PairDriverName) ? null : _seasons.Catalog.KeyFor(d.PairDriverName);
                if (d is not null && pairKey is not null && d.MapToDriverId is null)
                {
                    // quick assign: pair the row with the number-database driver for this number / team / season
                    var existing = roster.FirstOrDefault(p => p.DriverKey == pairKey);
                    if (existing is null)
                    {
                        existing = _seasons.InsertParticipant(c, tx, preview.SeasonId, season.Series, d.PairDriverName!, carNumber, d.PairTeam ?? r.Row.Team, decisions.NewDriverEligibility);
                        roster.Add(existing);
                        SeasonService.Audit(c, tx, preview.SeasonId, "Roster", "season_participant", existing.Id.ToString(), null, $"{existing.DisplayName} #{carNumber}",
                            $"Added by quick assign during import of race {preview.RaceIndex}: the export's '{r.Row.DriverName}' #{r.Row.CarNumber} paired with the {season.Year} number database.");
                    }
                    driverId = existing.DriverId;
                    if (DriverNames.Normalize(r.Row.DriverName) != DriverNames.Normalize(existing.DisplayName))
                        SeasonService.AddAlias(c, tx, driverId, r.Row.DriverName, "quick-assign");
                    PairParticipant(c, tx, preview, existing, carNumber, d.PairTeam, r.Row);
                }
                else if (d?.MapToDriverId is Guid mapped && roster.Any(p => p.DriverId == mapped))
                {
                    driverId = mapped;
                    SeasonService.AddAlias(c, tx, driverId, r.Row.DriverName, "import-mapping");
                }
                else if (d?.ForceNewDriver != true && r.Match.Best.DriverId is Guid matched)
                    driverId = matched;
                else if (d?.ForceNewDriver != true && d?.AcceptSuggestion == true && r.Match.Candidates.FirstOrDefault(x => x.DriverId is not null) is { } sug)
                {
                    driverId = sug.DriverId!.Value;
                    SeasonService.AddAlias(c, tx, driverId, r.Row.DriverName, "import-accepted-suggestion");
                }
                else
                {
                    var name = r.Match.Best.Kind == MatchKind.Catalog ? r.Match.Best.DisplayName : r.Row.DriverName;
                    var p = _seasons.InsertParticipant(c, tx, preview.SeasonId, season.Series, name, r.Row.CarNumber, r.Row.Team ?? r.Match.Best.Team, decisions.NewDriverEligibility);
                    roster.Add(p);
                    driverId = p.DriverId;
                    SeasonService.Audit(c, tx, preview.SeasonId, "Roster", "season_participant", p.Id.ToString(), null, $"{p.DisplayName} #{r.Row.CarNumber}", $"Added from import of race {preview.RaceIndex} ({r.Match.Best.Reason}); championship eligibility: {SeasonService.EligibilityCode(decisions.NewDriverEligibility)}.");
                }
                if (!used.Add(driverId)) throw new ImportException($"Two rows were mapped to the same driver ({r.Row.DriverName}). Nothing was imported.");
                if (pairKey is null && d?.PairCarNumber is { Length: > 0 } && roster.FirstOrDefault(p => p.DriverId == driverId) is { } paired)
                    PairParticipant(c, tx, preview, paired, carNumber, d.PairTeam, r.Row);

                var userTouched = d is not null && (d.Stage1Position.HasValue || d.Stage2Position.HasValue || d.FastestLap || d.LedLap.HasValue || d.MostLapsLed.HasValue || d.Disqualified || d.EligibleOverride.HasValue);
                Database.Exec(c, tx, @"INSERT INTO race_result(id,revision_id,season_id,event_id,driver_id,car_number,raw_driver_name,finish_position,start_position,laps_completed,laps_led,status,stage1_position,stage2_position,fastest_lap,disqualified,led_lap_override,most_led_override,eligible_override,eligibility_reason,data_origin,raw_cells_json)
                    VALUES ($id,$rv,$s,$e,$d,$c,$rn,$fp,$sp,$lc,$ll,$st,$s1,$s2,$fl,$dq,$lo,$mo,$eo,$er,$o,$raw)",
                    ("$id", Guid.NewGuid()), ("$rv", revisionId), ("$s", preview.SeasonId), ("$e", preview.EventId), ("$d", driverId), ("$c", carNumber), ("$rn", r.Row.DriverName),
                    ("$fp", r.Row.Position ?? 0), ("$sp", r.Row.StartPosition), ("$lc", r.Row.Laps), ("$ll", r.Row.LapsLed), ("$st", string.IsNullOrWhiteSpace(r.Row.Status) ? "Unknown" : r.Row.Status),
                    ("$s1", d?.Stage1Position), ("$s2", d?.Stage2Position), ("$fl", d?.FastestLap ?? false), ("$dq", d?.Disqualified ?? false),
                    ("$lo", d?.LedLap), ("$mo", d?.MostLapsLed), ("$eo", d?.EligibleOverride), ("$er", d?.EligibilityReason),
                    ("$o", userTouched || carNumber != r.Row.CarNumber || pairKey is not null ? "imported+user" : "imported"), ("$raw", JsonSerializer.Serialize(r.Row.RawCells)));
            }
            SeasonService.Audit(c, tx, preview.SeasonId, "Import", "scoring_revision", revisionId.ToString(), null, $"race {preview.RaceIndex} rev {revNo}",
                $"Imported '{Path.GetFileName(preview.FilePath)}' (SHA-256 {preview.Sha256}, {preview.Rows.Count} rows, {preview.Parsed.FormatName}, confidence {preview.Parsed.Confidence:P0}). Mode: {decisions.Mode}. {decisions.Reason}");
            tx.Commit();
        }
        _seasons.Changed(preview.SeasonId, $"Import race {preview.RaceIndex}");
        var result = _seasons.GetResult(preview.SeasonId);
        if (result.Races.FirstOrDefault(r => r.EventId == preview.EventId) is { Provisional: true } sheet)
            messages.AddRange(sheet.ProvisionalReasons);
        return new ImportCommitResult(revisionId, fileId, revNo, result, messages);
    }

    /// <summary>Quick assign: the season roster entry takes the paired number and team (audited old → new).</summary>
    private static void PairParticipant(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx, ImportPreview preview, Participant p, string carNumber, string? team, ParsedResultRow row)
    {
        var newTeam = string.IsNullOrWhiteSpace(team) ? p.Team : team;
        if (p.DefaultCarNumber == carNumber && p.Team == newTeam) return;
        Database.Exec(c, tx, "UPDATE season_participant SET default_car_number=$c, team=$t WHERE id=$id", ("$c", carNumber), ("$t", newTeam), ("$id", p.Id));
        SeasonService.Audit(c, tx, preview.SeasonId, "Roster", "season_participant.number", p.Id.ToString(), $"#{p.DefaultCarNumber} {p.Team}", $"#{carNumber} {newTeam}",
            $"Quick assign during import of race {preview.RaceIndex}: export row '{row.DriverName}' #{row.CarNumber} paired with {p.DisplayName} #{carNumber} from the number database.");
    }

    /// <summary>Applies user corrections as a NEW revision (the previous one is kept for audit), then recalculates.</summary>
    public Guid ApplyCorrection(Guid seasonId, Guid eventId, IReadOnlyList<ResultCorrection> corrections, string reason,
        bool? stagesKnown = null, bool? fastestLapKnown = null, bool? lapsLedKnown = null)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ImportException("Corrections need an explanation for the audit log.");
        Guid newRev;
        using (var c = _seasons.Db.Open())
        using (var tx = c.BeginTransaction())
        {
            var active = SeasonService.GetRevisions(c, tx, seasonId, eventId).SingleOrDefault(r => r.IsActive) ?? throw new ImportException("This race has no results to correct.");
            var rows = SeasonService.GetRevisionResults(c, tx, active.Id);
            var revNo = Convert.ToInt32(Database.Scalar(c, tx, "SELECT IFNULL(MAX(revision_number),0)+1 FROM scoring_revision WHERE event_id=$e", ("$e", eventId)), CultureInfo.InvariantCulture);
            Database.Exec(c, tx, "UPDATE scoring_revision SET is_active=0 WHERE id=$id", ("$id", active.Id));
            newRev = Guid.NewGuid();
            Database.Exec(c, tx, "INSERT INTO scoring_revision(id,season_id,event_id,revision_number,imported_file_id,is_active,total_laps,laps_led_known,stages_known,fastest_lap_known,reason,created_utc) VALUES ($id,$s,$e,$n,$f,1,$tl,$ll,$st,$fl,$r,$t)",
                ("$id", newRev), ("$s", seasonId), ("$e", eventId), ("$n", revNo), ("$f", active.ImportedFileId), ("$tl", active.TotalLaps),
                ("$ll", lapsLedKnown ?? active.LapsLedKnown), ("$st", stagesKnown ?? active.StagesKnown), ("$fl", fastestLapKnown ?? active.FastestLapKnown), ("$r", "Correction: " + reason), ("$t", Database.Now()));
            var changes = new List<string>();
            foreach (var row in rows)
            {
                var corr = corrections.FirstOrDefault(x => x.DriverId == row.DriverId);
                var r = row;
                if (corr is not null)
                {
                    r = r with
                    {
                        DriverId = corr.ReassignToDriverId ?? r.DriverId,
                        FinishPosition = corr.FinishPosition ?? r.FinishPosition,
                        CarNumber = corr.CarNumber is null ? r.CarNumber : DriverNames.CarNumber(corr.CarNumber),
                        LapsLed = corr.LapsLed ?? r.LapsLed,
                        LedLapOverride = corr.LedLap ?? r.LedLapOverride,
                        MostLapsLedOverride = corr.MostLapsLed ?? r.MostLapsLedOverride,
                        Stage1Position = corr.ClearStageData ? null : corr.Stage1Position ?? r.Stage1Position,
                        Stage2Position = corr.ClearStageData ? null : corr.Stage2Position ?? r.Stage2Position,
                        FastestLap = corr.FastestLap ?? r.FastestLap,
                        Disqualified = corr.Disqualified ?? r.Disqualified,
                        EligibleOverride = corr.EligibleOverride ?? r.EligibleOverride,
                        EligibilityReason = corr.EligibilityReason ?? r.EligibilityReason,
                        DataOrigin = r.DataOrigin.Contains("user", StringComparison.Ordinal) ? r.DataOrigin : r.DataOrigin + "+user",
                    };
                    changes.Add($"{row.RawDriverName}: {Describe(row, r)}");
                }
                Database.Exec(c, tx, @"INSERT INTO race_result(id,revision_id,season_id,event_id,driver_id,car_number,raw_driver_name,finish_position,start_position,laps_completed,laps_led,status,stage1_position,stage2_position,fastest_lap,disqualified,led_lap_override,most_led_override,eligible_override,eligibility_reason,data_origin,raw_cells_json)
                    VALUES ($id,$rv,$s,$e,$d,$c,$rn,$fp,$sp,$lc,$ll,$st,$s1,$s2,$fl,$dq,$lo,$mo,$eo,$er,$o,$raw)",
                    ("$id", Guid.NewGuid()), ("$rv", newRev), ("$s", seasonId), ("$e", eventId), ("$d", r.DriverId), ("$c", r.CarNumber), ("$rn", r.RawDriverName), ("$fp", r.FinishPosition), ("$sp", r.StartPosition),
                    ("$lc", r.LapsCompleted), ("$ll", r.LapsLed), ("$st", r.Status), ("$s1", r.Stage1Position), ("$s2", r.Stage2Position), ("$fl", r.FastestLap), ("$dq", r.Disqualified),
                    ("$lo", r.LedLapOverride), ("$mo", r.MostLapsLedOverride), ("$eo", r.EligibleOverride), ("$er", r.EligibilityReason), ("$o", r.DataOrigin), ("$raw", r.RawCellsJson));
            }
            SeasonService.Audit(c, tx, seasonId, "Correction", "scoring_revision", newRev.ToString(), $"rev {active.RevisionNumber}", $"rev {revNo}", $"{reason}. {string.Join("; ", changes)}");
            tx.Commit();
        }
        _seasons.Changed(seasonId, "Correction");
        return newRev;
    }

    private static string Describe(StoredRaceResult a, StoredRaceResult b)
    {
        var parts = new List<string>();
        if (a.FinishPosition != b.FinishPosition) parts.Add($"P{a.FinishPosition}→P{b.FinishPosition}");
        if (a.CarNumber != b.CarNumber) parts.Add($"#{a.CarNumber}→#{b.CarNumber}");
        if (a.LapsLed != b.LapsLed) parts.Add($"led {a.LapsLed}→{b.LapsLed}");
        if (a.LedLapOverride != b.LedLapOverride) parts.Add($"led-a-lap={b.LedLapOverride}");
        if (a.MostLapsLedOverride != b.MostLapsLedOverride) parts.Add($"most-led={b.MostLapsLedOverride}");
        if (a.Stage1Position != b.Stage1Position || a.Stage2Position != b.Stage2Position) parts.Add($"stages {b.Stage1Position?.ToString(CultureInfo.InvariantCulture) ?? "–"}/{b.Stage2Position?.ToString(CultureInfo.InvariantCulture) ?? "–"}");
        if (a.FastestLap != b.FastestLap) parts.Add($"fastest lap={b.FastestLap}");
        if (a.Disqualified != b.Disqualified) parts.Add(b.Disqualified ? "DISQUALIFIED" : "DQ lifted");
        if (a.EligibleOverride != b.EligibleOverride) parts.Add($"eligible={b.EligibleOverride}");
        if (a.DriverId != b.DriverId) parts.Add("reassigned driver");
        return parts.Count == 0 ? "no change" : string.Join(", ", parts);
    }

    public void RemoveResults(Guid seasonId, Guid eventId, string reason)
    {
        using (var c = _seasons.Db.Open())
        using (var tx = c.BeginTransaction())
        {
            Database.Exec(c, tx, "UPDATE scoring_revision SET is_active=0 WHERE season_id=$s AND event_id=$e", ("$s", seasonId), ("$e", eventId));
            SeasonService.Audit(c, tx, seasonId, "Import", "schedule_event", eventId.ToString(), "scored", "unscored", $"Race results removed: {reason}");
            tx.Commit();
        }
        _seasons.Changed(seasonId, "Results removed");
    }

    /// <summary>Restores an older revision (e.g. to undo a correction).</summary>
    public void ActivateRevision(Guid seasonId, Guid eventId, Guid revisionId)
    {
        using (var c = _seasons.Db.Open())
        using (var tx = c.BeginTransaction())
        {
            Database.Exec(c, tx, "UPDATE scoring_revision SET is_active=0 WHERE season_id=$s AND event_id=$e", ("$s", seasonId), ("$e", eventId));
            Database.Exec(c, tx, "UPDATE scoring_revision SET is_active=1 WHERE id=$r AND season_id=$s AND event_id=$e", ("$r", revisionId), ("$s", seasonId), ("$e", eventId));
            SeasonService.Audit(c, tx, seasonId, "Import", "scoring_revision", revisionId.ToString(), null, "active", "Earlier revision restored.");
            tx.Commit();
        }
        _seasons.Changed(seasonId, "Revision restored");
    }

    public string? GetSourceHtml(Guid seasonId, Guid eventId)
    {
        var rev = _seasons.GetRevisions(seasonId, eventId).FirstOrDefault(r => r.IsActive);
        if (rev?.ImportedFileId is not Guid fid) return null;
        var file = _seasons.GetImportedFiles(seasonId).FirstOrDefault(f => f.Id == fid);
        return file is not null && File.Exists(file.StoredPath) ? DecodeHtml(File.ReadAllBytes(file.StoredPath)) : null;
    }
}
