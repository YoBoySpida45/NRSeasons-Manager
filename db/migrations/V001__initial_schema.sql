-- NR2003 Season Manager — schema v1
-- All ids are GUID text. Points are exact integers. Every scoring table is keyed by season_id so
-- seasons never share calculation data.

CREATE TABLE IF NOT EXISTS series (
    id              TEXT PRIMARY KEY CHECK (id IN ('cup','nxs','truck')),
    name            TEXT NOT NULL
);
INSERT OR IGNORE INTO series (id, name) VALUES ('cup','Cup Series'),('nxs','Second tier (Busch/Nationwide/Xfinity/O''Reilly)'),('truck','Truck Series');

CREATE TABLE IF NOT EXISTS custom_ruleset (
    id              TEXT PRIMARY KEY,
    name            TEXT NOT NULL,
    derived_from_id TEXT,
    series_id       TEXT NOT NULL REFERENCES series(id),
    version         INTEGER NOT NULL,
    hash            TEXT NOT NULL,
    json            TEXT NOT NULL,
    created_utc     TEXT NOT NULL,
    updated_utc     TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS season (
    id                  TEXT PRIMARY KEY,
    name                TEXT NOT NULL,
    year                INTEGER NOT NULL,
    series_id           TEXT NOT NULL REFERENCES series(id),
    display_series_name TEXT,
    results_folder      TEXT,
    is_demo             INTEGER NOT NULL DEFAULT 0,
    notes               TEXT,
    created_utc         TEXT NOT NULL,
    updated_utc         TEXT NOT NULL
);

-- Deep copy of the ruleset chosen for a season. Exactly one active snapshot per season.
CREATE TABLE IF NOT EXISTS season_rules_snapshot (
    id              TEXT PRIMARY KEY,
    season_id       TEXT NOT NULL REFERENCES season(id) ON DELETE CASCADE,
    ruleset_id      TEXT NOT NULL,
    ruleset_version INTEGER NOT NULL,
    hash            TEXT NOT NULL,
    is_locked       INTEGER NOT NULL,
    json            TEXT NOT NULL,
    is_active       INTEGER NOT NULL DEFAULT 1,
    created_utc     TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_rules_snapshot_season ON season_rules_snapshot(season_id, is_active);

CREATE TABLE IF NOT EXISTS schedule_event (
    id              TEXT PRIMARY KEY,
    season_id       TEXT NOT NULL REFERENCES season(id) ON DELETE CASCADE,
    series_id       TEXT NOT NULL REFERENCES series(id),
    race_index      INTEGER NOT NULL,
    track           TEXT NOT NULL,
    event_name      TEXT NOT NULL,
    event_date      TEXT,
    laps            INTEGER,
    UNIQUE (season_id, race_index)
);
CREATE INDEX IF NOT EXISTS ix_schedule_event_season ON schedule_event(season_id);

-- The series of every event must agree with its season.
CREATE TRIGGER IF NOT EXISTS trg_schedule_event_series_insert BEFORE INSERT ON schedule_event
WHEN NEW.series_id <> (SELECT series_id FROM season WHERE id = NEW.season_id)
BEGIN SELECT RAISE(ABORT, 'schedule_event.series_id must match season.series_id'); END;
CREATE TRIGGER IF NOT EXISTS trg_schedule_event_series_update BEFORE UPDATE OF series_id ON schedule_event
WHEN NEW.series_id <> (SELECT series_id FROM season WHERE id = NEW.season_id)
BEGIN SELECT RAISE(ABORT, 'schedule_event.series_id must match season.series_id'); END;

-- Reference identity of a real person/driver (metadata only; never holds scoring data).
CREATE TABLE IF NOT EXISTS driver_identity (
    id              TEXT PRIMARY KEY,
    canonical_key   TEXT NOT NULL UNIQUE,
    display_name    TEXT NOT NULL,
    created_utc     TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS driver_alias (
    id              TEXT PRIMARY KEY,
    driver_id       TEXT NOT NULL REFERENCES driver_identity(id) ON DELETE CASCADE,
    alias           TEXT NOT NULL,
    normalized      TEXT NOT NULL,
    source          TEXT NOT NULL,
    UNIQUE (driver_id, normalized)
);
CREATE INDEX IF NOT EXISTS ix_driver_alias_normalized ON driver_alias(normalized);

-- A driver taking part in one season (separate from the reference identity).
CREATE TABLE IF NOT EXISTS season_participant (
    id                  TEXT PRIMARY KEY,
    season_id           TEXT NOT NULL REFERENCES season(id) ON DELETE CASCADE,
    driver_id           TEXT NOT NULL REFERENCES driver_identity(id),
    display_name        TEXT NOT NULL,
    team                TEXT,
    default_car_number  TEXT,
    eligibility         TEXT NOT NULL CHECK (eligibility IN ('eligible','ineligible','needs_review')),
    registration_order  INTEGER NOT NULL,
    attempt_waiver      INTEGER NOT NULL DEFAULT 0,
    dash4cash_wins      INTEGER NOT NULL DEFAULT 0,
    chase_ineligible    INTEGER NOT NULL DEFAULT 0,
    number_logo_path    TEXT,
    UNIQUE (season_id, driver_id)
);
CREATE INDEX IF NOT EXISTS ix_participant_season ON season_participant(season_id);
CREATE INDEX IF NOT EXISTS ix_participant_driver ON season_participant(driver_id);

CREATE TABLE IF NOT EXISTS declared_championship (
    id              TEXT PRIMARY KEY,
    season_id       TEXT NOT NULL REFERENCES season(id) ON DELETE CASCADE,
    driver_id       TEXT NOT NULL REFERENCES driver_identity(id),
    series_id       TEXT NOT NULL REFERENCES series(id),
    declared        INTEGER NOT NULL,
    source          TEXT NOT NULL,
    updated_utc     TEXT NOT NULL,
    UNIQUE (season_id, driver_id)
);

CREATE TABLE IF NOT EXISTS imported_file (
    id              TEXT PRIMARY KEY,
    season_id       TEXT NOT NULL REFERENCES season(id) ON DELETE CASCADE,
    event_id        TEXT NOT NULL REFERENCES schedule_event(id) ON DELETE CASCADE,
    sha256          TEXT NOT NULL,
    original_path   TEXT NOT NULL,
    stored_path     TEXT NOT NULL,
    size_bytes      INTEGER NOT NULL,
    parser_format   TEXT NOT NULL,
    confidence      REAL NOT NULL,
    imported_utc    TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_imported_file_season ON imported_file(season_id, sha256);
CREATE INDEX IF NOT EXISTS ix_imported_file_event ON imported_file(event_id);

-- One scored version of a race. Corrections create a new revision; only one is active per event.
CREATE TABLE IF NOT EXISTS scoring_revision (
    id                  TEXT PRIMARY KEY,
    season_id           TEXT NOT NULL REFERENCES season(id) ON DELETE CASCADE,
    event_id            TEXT NOT NULL REFERENCES schedule_event(id) ON DELETE CASCADE,
    revision_number     INTEGER NOT NULL,
    imported_file_id    TEXT REFERENCES imported_file(id),
    is_active           INTEGER NOT NULL,
    total_laps          INTEGER,
    laps_led_known      INTEGER NOT NULL,
    stages_known        INTEGER NOT NULL,
    fastest_lap_known   INTEGER NOT NULL,
    reason              TEXT NOT NULL,
    created_utc         TEXT NOT NULL,
    UNIQUE (event_id, revision_number)
);
CREATE INDEX IF NOT EXISTS ix_revision_season_event ON scoring_revision(season_id, event_id, is_active);

CREATE TABLE IF NOT EXISTS race_result (
    id                  TEXT PRIMARY KEY,
    revision_id         TEXT NOT NULL REFERENCES scoring_revision(id) ON DELETE CASCADE,
    season_id           TEXT NOT NULL REFERENCES season(id) ON DELETE CASCADE,
    event_id            TEXT NOT NULL REFERENCES schedule_event(id) ON DELETE CASCADE,
    driver_id           TEXT NOT NULL REFERENCES driver_identity(id),
    car_number          TEXT NOT NULL,
    raw_driver_name     TEXT NOT NULL,
    finish_position     INTEGER NOT NULL,
    start_position      INTEGER,
    laps_completed      INTEGER,
    laps_led            INTEGER,
    status              TEXT NOT NULL,
    stage1_position     INTEGER,
    stage2_position     INTEGER,
    fastest_lap         INTEGER NOT NULL DEFAULT 0,
    disqualified        INTEGER NOT NULL DEFAULT 0,
    led_lap_override    INTEGER,
    most_led_override   INTEGER,
    eligible_override   INTEGER,
    eligibility_reason  TEXT,
    data_origin         TEXT NOT NULL,
    raw_cells_json      TEXT
);
CREATE INDEX IF NOT EXISTS ix_race_result_revision ON race_result(revision_id);
CREATE INDEX IF NOT EXISTS ix_race_result_season_event ON race_result(season_id, event_id);
CREATE INDEX IF NOT EXISTS ix_race_result_driver ON race_result(driver_id);

-- Event-specific car number/team for a driver (a number can change during a season).
CREATE VIEW IF NOT EXISTS driver_entry AS
SELECT r.season_id, r.event_id, r.driver_id, r.car_number, p.team
FROM race_result r
JOIN scoring_revision v ON v.id = r.revision_id AND v.is_active = 1
LEFT JOIN season_participant p ON p.season_id = r.season_id AND p.driver_id = r.driver_id;

CREATE TABLE IF NOT EXISTS race_bonus (
    id              TEXT PRIMARY KEY,
    season_id       TEXT NOT NULL REFERENCES season(id) ON DELETE CASCADE,
    driver_id       TEXT NOT NULL REFERENCES driver_identity(id),
    race_index      INTEGER NOT NULL,
    points          INTEGER NOT NULL,
    reason          TEXT NOT NULL,
    created_utc     TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_race_bonus_season ON race_bonus(season_id);

CREATE TABLE IF NOT EXISTS penalty (
    id                      TEXT PRIMARY KEY,
    season_id               TEXT NOT NULL REFERENCES season(id) ON DELETE CASCADE,
    driver_id               TEXT NOT NULL REFERENCES driver_identity(id),
    race_index              INTEGER NOT NULL,
    points_deducted         INTEGER NOT NULL,
    remove_win_eligibility  INTEGER NOT NULL,
    chase_ineligible        INTEGER NOT NULL,
    reason                  TEXT NOT NULL,
    created_utc             TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_penalty_season ON penalty(season_id);

CREATE TABLE IF NOT EXISTS eligibility_override (
    id              TEXT PRIMARY KEY,
    season_id       TEXT NOT NULL REFERENCES season(id) ON DELETE CASCADE,
    driver_id       TEXT NOT NULL REFERENCES driver_identity(id),
    event_id        TEXT REFERENCES schedule_event(id) ON DELETE CASCADE,
    eligible        INTEGER NOT NULL,
    reason          TEXT NOT NULL,
    created_utc     TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_eligibility_override_season ON eligibility_override(season_id, event_id);

-- Derived data (rebuilt by every recalculation)
CREATE TABLE IF NOT EXISTS calculation_run (
    id              TEXT PRIMARY KEY,
    season_id       TEXT NOT NULL REFERENCES season(id) ON DELETE CASCADE,
    rules_hash      TEXT NOT NULL,
    completed_races INTEGER NOT NULL,
    champion_id     TEXT,
    reason          TEXT NOT NULL,
    created_utc     TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_calculation_run_season ON calculation_run(season_id);

CREATE TABLE IF NOT EXISTS race_points_ledger (
    season_id       TEXT NOT NULL REFERENCES season(id) ON DELETE CASCADE,
    event_id        TEXT NOT NULL REFERENCES schedule_event(id) ON DELETE CASCADE,
    race_index      INTEGER NOT NULL,
    driver_id       TEXT NOT NULL,
    car_number      TEXT,
    official_pos    INTEGER,
    base_points     INTEGER NOT NULL,
    win_bonus       INTEGER NOT NULL,
    led_lap_bonus   INTEGER NOT NULL,
    most_led_bonus  INTEGER NOT NULL,
    stage1_points   INTEGER NOT NULL,
    stage2_points   INTEGER NOT NULL,
    fastest_lap     INTEGER NOT NULL,
    manual_adj      INTEGER NOT NULL,
    penalty_adj     INTEGER NOT NULL,
    total           INTEGER NOT NULL,
    provisional     INTEGER NOT NULL,
    notes           TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_ledger_season_event ON race_points_ledger(season_id, event_id);
CREATE INDEX IF NOT EXISTS ix_ledger_driver ON race_points_ledger(season_id, driver_id);

CREATE TABLE IF NOT EXISTS standings_snapshot (
    season_id       TEXT NOT NULL REFERENCES season(id) ON DELETE CASCADE,
    after_race      INTEGER NOT NULL,
    phase           TEXT NOT NULL,
    driver_id       TEXT NOT NULL,
    rank            INTEGER NOT NULL,
    points          INTEGER NOT NULL,
    season_points   INTEGER NOT NULL,
    wins            INTEGER NOT NULL,
    top5            INTEGER NOT NULL,
    top10           INTEGER NOT NULL,
    starts          INTEGER NOT NULL,
    points_race     INTEGER NOT NULL,
    chase_status    TEXT NOT NULL,
    status_text     TEXT NOT NULL,
    PRIMARY KEY (season_id, after_race, driver_id)
);

CREATE TABLE IF NOT EXISTS chase_seed (
    season_id       TEXT NOT NULL REFERENCES season(id) ON DELETE CASCADE,
    driver_id       TEXT NOT NULL,
    seed            INTEGER NOT NULL,
    start_points    INTEGER NOT NULL,
    qualified_by    TEXT NOT NULL,
    explanation     TEXT NOT NULL,
    PRIMARY KEY (season_id, driver_id)
);

CREATE TABLE IF NOT EXISTS playoff_round (
    season_id       TEXT NOT NULL REFERENCES season(id) ON DELETE CASCADE,
    round_index     INTEGER NOT NULL,
    name            TEXT NOT NULL,
    state           TEXT NOT NULL,
    first_race      INTEGER NOT NULL,
    last_race       INTEGER NOT NULL,
    PRIMARY KEY (season_id, round_index)
);

CREATE TABLE IF NOT EXISTS playoff_round_driver_status (
    season_id       TEXT NOT NULL REFERENCES season(id) ON DELETE CASCADE,
    round_index     INTEGER NOT NULL,
    driver_id       TEXT NOT NULL,
    points          INTEGER NOT NULL,
    status          TEXT NOT NULL,
    explanation     TEXT NOT NULL,
    PRIMARY KEY (season_id, round_index, driver_id)
);

-- Number art and catalog corrections
CREATE TABLE IF NOT EXISTS number_logo_asset (
    id              TEXT PRIMARY KEY,
    series_id       TEXT NOT NULL REFERENCES series(id),
    year            INTEGER NOT NULL,
    driver_key      TEXT NOT NULL,
    car_number      TEXT NOT NULL,
    style           TEXT NOT NULL,
    path            TEXT NOT NULL,
    is_user_supplied INTEGER NOT NULL,
    sha256          TEXT,
    created_utc     TEXT NOT NULL,
    UNIQUE (series_id, year, driver_key, car_number, style)
);

CREATE TABLE IF NOT EXISTS catalog_override (
    id              TEXT PRIMARY KEY,
    series_id       TEXT NOT NULL REFERENCES series(id),
    year            INTEGER NOT NULL,
    driver_name     TEXT NOT NULL,
    driver_key      TEXT NOT NULL,
    car_number      TEXT NOT NULL,
    action          TEXT NOT NULL CHECK (action IN ('add','remove')),
    reason          TEXT NOT NULL,
    created_utc     TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_catalog_override ON catalog_override(series_id, year);

CREATE TABLE IF NOT EXISTS source_provenance (
    id              TEXT PRIMARY KEY,
    entity          TEXT NOT NULL,
    entity_id       TEXT NOT NULL,
    source_url      TEXT NOT NULL,
    retrieved_utc   TEXT,
    notes           TEXT
);

CREATE TABLE IF NOT EXISTS audit_event (
    id              TEXT PRIMARY KEY,
    season_id       TEXT REFERENCES season(id) ON DELETE CASCADE,
    utc             TEXT NOT NULL,
    category        TEXT NOT NULL,
    entity          TEXT NOT NULL,
    entity_id       TEXT,
    old_value       TEXT,
    new_value       TEXT,
    explanation     TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_audit_season ON audit_event(season_id, utc);

CREATE TABLE IF NOT EXISTS app_setting (
    key             TEXT PRIMARY KEY,
    value           TEXT NOT NULL
);
