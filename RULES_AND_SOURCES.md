# Rules and sources

This document explains how NR2003 Season Manager scores races and decides championships, which official
sources each format is based on, where the historical driver/number data comes from, and every place the app
had to adapt a real-world rule to what an NR2003 results export contains.

The second half of this file (*Locked historical presets*) is **generated from the code**
(`dotnet run --project src/NR2003.SeasonManager.DataTools -- rulesdoc --out docs/PRESETS.md`), so the
numbers there are exactly what the app uses.

## 1. Principles

* **Historical presets are locked.** The nine presets cannot be edited. Creating a season stores a snapshot of
  its rules together with a SHA-256 hash; *Rules Audit* re-checks the snapshot against the built-in preset.
  Editing rules is only possible on a *custom* copy, which is always labelled "Custom ruleset — not an
  authentic historical format".
* **Nothing is invented.** If a result needs data the NR2003 export does not contain (stage finishing order,
  fastest lap, sometimes laps led), the import wizard asks for it. If you skip it, the race is scored without
  those points and marked **PROVISIONAL** everywhere it appears, until you enter the data as a correction.
* **Every point is explained.** Each driver's race score is stored with a breakdown (finish, win, led-a-lap,
  most-led, stages, fastest lap, penalties, manual adjustments). The championship engine writes an audit
  trail of qualification, seeding, resets, eliminations, tie-breaks and the champion decision.
* **Corrections are revisions.** A DQ, penalty, bonus or eligibility change creates a new scoring revision
  with your reason; the previous revision stays and can be re-activated. Original HTML files are never
  modified; a byte-identical copy is stored with its SHA-256.
* **Deterministic recalculation.** Standings are recomputed from scratch from the active revisions every
  time anything changes (import, correction, roster or rules change), so the result never depends on order of
  editing.

## 2. Formats at a glance

| Preset | Points | Postseason | Champion |
|---|---|---|---|
| 2012 Cup — Chase (Wild Card) | 43 for P1 down to 1 for P43; +3 win, +1 led a lap, +1 most laps led | 12 drivers after race 26: top 10 in points + 2 wild cards (most wins, ranked 11th–20th). Reset to 2000, +3 per regular-season win for the top 10 only | Most points after race 36 |
| 2012 Nationwide / 2012 Truck — full season | as 2012 Cup | none | Most points after the final race |
| 2016 Cup — Elimination Chase | as 2012 Cup | 16 drivers: win-and-in (top 30 in points, attempted all races), rest on points. Rounds of 16/12/8 (3 races each) reset to 2000/3000/4000 (+3 per win at the start), Championship 4 reset to 5000 | Best finish among the final four at the last race |
| 2016 Xfinity / 2016 Truck — Elimination Chase | as 2012 Cup | Xfinity: 12 → 8 → 4 (rounds of 3/3/1 races, resets 2000/3000/4000). Truck: 8 → 6 → 4 (same race counts and resets) | Best finish among the final four |
| 2026 Cup / O'Reilly / Truck — Chase | 55 for the win, 35 for P2 down to 1; stages 10…1 (2 stages); +1 fastest lap | Top 16 / 12 / 10 in regular-season points over the last 10 / 9 / 7 races; seed reset 2100, 2075, 2065, 2060, then −5 | Most points after the final race |

Full points tables, reset tables, rounds and tie-breakers per preset are in section 6.

## 3. NR2003 adaptations (apply to every preset)

| Topic | What NR2003 gives | What the app does |
|---|---|---|
| Finishing order, start, car number, driver, laps, laps led, status | In the HTML export | Parsed; a parse-confidence score and any skipped rows are shown before committing. NR2003's own "EXPORTED STANDINGS" page has one table per session under "Session: ..." headings (each titled "OFFICIAL STANDINGS"); the table under "Session: Race" is used, and practice, qualifying and happy hour are recognised and skipped. Short headers F/S mean finish/start; a "*" after laps led (e.g. `7*`) marks the most laps led. The export's own POINTS column is NR2003's scoring and is not used. |
| Laps led | Usually in the export (some layouts omit it) | Used for led-a-lap / most-led bonuses. If missing, those bonuses are not awarded except that the race winner necessarily led the final lap; the race is marked provisional. |
| Stage results (2026 presets) | Not in the export | Entered in the import wizard (or later as a correction). If not entered, no stage points are given and the race is provisional. |
| Fastest lap (2026 presets) | Not reliably attributable | You designate the driver; never inferred. |
| Points eligibility (drivers declared for another series) | Not in the export | Set per driver in the roster (Eligible / Not eligible / Needs review). Ineligible drivers still occupy finishing positions but score no driver points and cannot qualify for the postseason. |
| Disqualification | Not in the export | Race Center → *Toggle DQ*: the driver is moved to the rear with no points and no win credit; everyone behind moves up and the win passes to the next finisher. |
| Field size | Whatever you race | Points use the preset's table; positions beyond the table get its minimum. |
| Season length | Any 1–60 races | The postseason always occupies the **last N** races of your calendar. If a locked format cannot fit (e.g. a 7-race elimination in a 5-race season) the wizard shows a validation error; only a custom ruleset can change round lengths. |
| Attempted-all-races requirement (2016) | — | Counted from your schedule; per-driver waivers are available in Driver Profiles. |
| Dash 4 Cash (2016 Xfinity) | — | Enter Dash 4 Cash wins per driver; they count toward Chase entry as configured in the preset. |

## 4. Official and historical sources

The app keeps these links in each preset (shown in Rules Studio and Rules Audit).

* NASCAR, *NASCAR returns to Chase championship format for 2026* (2026-01-12):
  https://www.nascar.com/news-media/2026/01/12/nascar-returns-to-chase-championship-format-for-2026/
* NASCAR, *The Chase 101: how NASCAR's new championship format works* (2026-08-31):
  https://www.nascar.com/news-media/2026/08/31/the-chase-101-how-nascars-new-championship-format-works/
* NASCAR, fastest-lap point introduced for the national series (2025-02-04):
  https://www.nascar.com/news-media/2025/02/04/nascar-unveils-xfinity-fastest-lap-for-2025-national-series-campaigns/amp/
* NASCAR, Chase format extended to Xfinity and Camping World Truck Series — original top-30 rule (2016-01-19):
  https://www.nascar.com/news-media/2016/01/19/chase-format-extended-to-xfinity-camping-world-truck-series/
* NASCAR, innovations for Xfinity and Truck series incl. Dash 4 Cash (2016-01-19):
  https://www.nascar.com/news-media/2016/01/19/nascar-announces-innovations-for-xfinity-camping-world-truck-series/amp/
* NASCAR, Xfinity title format and Dash 4 Cash revamped — original 2016 qualification notes (2016-01-19):
  https://www.nascar.com/news-media/2016/01/19/xfinity-series-title-format-dash-4-cash-get-revamped/
* NASCAR, Chase for the Sprint Cup format change — the elimination format used in 2016 (2014-01-30):
  https://www.nascar.com/news-media/2014/01/30/nascar-announces-chase-for-the-sprint-cup-format-change/
* NASCAR, 2016 competition changes incl. reduced starting fields (2016-02-11):
  https://www.nascar.com/news-media/2016/02/11/nascar-announces-2016-competition-changes/amp/
* 2012 seasons and the 2012 wild-card Chase: https://en.wikipedia.org/wiki/2012_NASCAR_Sprint_Cup_Series ,
  https://en.wikipedia.org/wiki/Chase_for_the_Sprint_Cup ,
  https://en.wikipedia.org/wiki/2012_NASCAR_Nationwide_Series ,
  https://en.wikipedia.org/wiki/2012_NASCAR_Camping_World_Truck_Series
* 2026 roster cross-checks named in the brief: https://www.jayski.com/cup-teams/2026-nascar-cup-series-team-driver-chart/
  and https://www.nascar.com/news-media/2026/05/22/cup-series-richard-childress-racing-no-33-entry-replaces-no-8/
  (the race-by-race catalog reflects both: e.g. Connor Zilisch #88, Shane van Gisbergen #97, and RCR's #33
  replacing #8 from the race it changed).

Assumptions that go beyond what the sources say are listed per preset in section 6 under *Assumptions / NR2003
adaptations*.

## 5. Historical driver-number data

* **Primary source — number database:** `data/numbers/nascar_number_driver_seasons_2006-2026.csv` (5,667 rows:
  series, year, number, font id, driver, main or relief/part-time role, starts in the car, team, team group,
  manufacturer) and `data/numbers/nascar_number_fonts_2006-2026.csv` (719 *number fonts*: one team's number look
  for a span of seasons, with its main and relief drivers), supplied by the project owner. These decide which
  driver ran which number for which team in a season, and which number art that car uses. The CSV's
  "O'Reilly" series label is used for every Busch / Nationwide / Xfinity / O'Reilly season.
* **Number-artwork CSV:** `data/numbers/nascar_number_artwork_partial_2007-2026.csv` (244 designs, supplied by the
  project owner, marked PARTIAL). Designs whose car (series, number, team, year) the fonts CSV lacks become new
  fonts (`ART-…`, 26); their candidate drivers are added only for seasons in which the driver-seasons CSV has no
  driver for that number (26 rows, shown as *artwork-CSV candidate, unverified*). Candidates for seasons the
  driver-seasons CSV covers are ignored, so the researched seasons CSV always wins.
* **Number art:** every driver of a car shares its art. Real images (1,496, `data/numbers/number_art_manifest.csv`,
  embedded in the exe) come from The Asphalt Archives Cup season pages (614, https://www.asphaltarchives.com/<year>cup,
  one image per car per season), Big Evil Racing NR2003 number sets (873, https://bigevilracing.com, Cup / O'Reilly /
  Truck; the number layers of each set's PSD, without background and watermark) and the artwork CSV's direct links
  (9); all downloaded 2026-12-05, trimmed and scaled to 320×200 at most. Order for a car in a season: the archive's
  image for that season; the fonts CSV cutout (11, whatthelogo.com) in the seasons it fits; the same team's design
  nearest the season; another team's image of the same number (Settings can turn this off); ORIGINAL generated
  numerals. Your own PNG (per font or per driver) always wins. Coverage per season: `docs/NUMBER_DATABASE_REPORT.md`.
* **Quick assign:** when a driver name and car number disagree with the number database for that series and
  season (an import row, or a roster entry), the app offers the pairings the data supports: the number the
  driver ran that year, or the driver who ran that number. The team decides between them (a team that matches
  the number's car points to that car's driver; otherwise the driver's own number is preferred). Nothing is
  changed until you choose; every change is audited.
* **Race-by-race source (supplementary):** nascaR.data (Kyle Grealis et al.), https://kylegrealis.github.io/nascaR.data/ and
  https://kylegrealis.github.io/nascaR.data/articles/ingesting-nascar-data.html — Cup, NXS and Truck result
  files, downloaded 2026-12-04. The package is GPL-3.0 and its data is "scraped with permission from
  DriverAverages.com". The app redistributes only a derived subset (series, season, race, car number, driver,
  team for 2007–2026) under GPL-3.0 with credit to nascaR.data and DriverAverages.com; see
  `THIRD_PARTY_NOTICES.md`.
* **Researched seed:** `data/seed/nr2003_driver_number_seed.csv` (230 rows supplied with the brief) was merged,
  not overwritten. Every seed row was checked against race data: 212 matched exactly, 18 matched and the
  driver also ran other numbers that season (kept as additional associations). Discrepancies are preserved in
  `data/catalog/seed_discrepancies.csv`; the full reconciliation is in `docs/CATALOG_REPORT.md`.
* **Aliases:** `data/catalog/aliases.csv` maps name variants across sources (e.g. "Darrell Wallace Jr." →
  Bubba Wallace, "Gio Ruggiero" → Giovanni Ruggiero).
* **Coverage:** the number database covers 2006–2026 for all three series. Race data adds every Cup, NXS and
  Truck race 2007–2026 (72,139 result rows): it supplies the races each pairing covers and 3,082 further
  pairings the number database does not list (shown as "Race data only"). 12 drivers that the two sources
  spell differently are merged under the number-database spelling (`data/numbers/name_aliases.csv`). Details:
  `docs/NUMBER_DATABASE_REPORT.md`.

## 6. Locked historical presets
Every value below is read from `RulesPresets` at generation time. The SHA-256 is the hash stored in each season's rules snapshot; Rules Audit compares the two.

### 2026 NASCAR Cup Series — Chase

* Id: `cup_2026_chase` · series `cup` · year 2026 · mechanism NonEliminationChase2026 · 36 races
* Snapshot SHA-256: `53f0629bed685d5def5eab886a013dc5bd03b039ea1a73916162ebbf3402627a`
* Finishing points (P1–P43): 55, 35, 34, 33, 32, 31, 30, 29, 28, 27, 26, 25, 24, 23, 22, 21, 20, 19, 18, 17, 16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 1, 1, 1, 1, 1, 1, 1
* Bonuses: 2 stages paying 10/9/8/7/6/5/4/3/2/1 (P1 down) · fastest lap +1
* Postseason: Chase · 16 drivers · 10 races · qualification PointsOnly · reset SeedTable · champion HighestPoints
* Seed reset table: 2100, 2075, 2065, 2060, 2055, 2050, 2045, 2040, 2035, 2030, 2025, 2020, 2015, 2010, 2005, 2000
* Standings tie-breaks: MostWins → FinishCountback → BestFinishInMostRecentRace → RegistrationOrder
* Round tie-breaks: MostWins → FinishCountback → BestFinishInMostRecentRace → RegistrationOrder

> 36 races: 26 regular-season races, then a 10-race Chase for the top 16 in regular-season driver points. No win-and-in, no eliminations, no Championship 4. Qualifiers reset by seed (#1 2100, #2 2075, #3 2065, #4 2060, then −5 per seed to #16 2000) and accumulate points through the final race. Highest points at season end is champion.
> Race points: 1st 55, 2nd 35, 3rd 34 … 35th 2, 36th+ 1; stage 1 and stage 2 top-10 earn 10…1; fastest lap earns 1. Maximum 76 per race. Stage and fastest-lap results are never invented: they must be entered or parsed.

Assumptions / NR2003 adaptations:
* Fastest-lap point is awarded only to a driver-points-eligible driver the user designates; it is never inferred from an NR2003 export.
* Tied most-laps-led is not used in 2026 scoring.
* Ties in the Chase standings use season wins, then finish count-back, then best finish in the most recent race.

Sources:
* https://www.nascar.com/news-media/2026/01/12/nascar-returns-to-chase-championship-format-for-2026/
* https://www.nascar.com/news-media/2026/08/31/the-chase-101-how-nascars-new-championship-format-works/
* https://www.nascar.com/news-media/2025/02/04/nascar-unveils-xfinity-fastest-lap-for-2025-national-series-campaigns/amp/

### 2026 NASCAR O'Reilly Auto Parts Series — Chase

* Id: `nxs_2026_chase` · series `nxs` · year 2026 · mechanism NonEliminationChase2026 · 33 races
* Snapshot SHA-256: `f39b52ebe6238a33aa9891983368d536c2e0dc089eadbe26534e27b4f832da56`
* Finishing points (P1–P43): 55, 35, 34, 33, 32, 31, 30, 29, 28, 27, 26, 25, 24, 23, 22, 21, 20, 19, 18, 17, 16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 1, 1, 1, 1, 1, 1, 1
* Bonuses: 2 stages paying 10/9/8/7/6/5/4/3/2/1 (P1 down) · fastest lap +1
* Postseason: Chase · 12 drivers · 9 races · qualification PointsOnly · reset SeedTable · champion HighestPoints
* Seed reset table: 2100, 2075, 2065, 2060, 2055, 2050, 2045, 2040, 2035, 2030, 2025, 2020
* Standings tie-breaks: MostWins → FinishCountback → BestFinishInMostRecentRace → RegistrationOrder
* Round tie-breaks: MostWins → FinishCountback → BestFinishInMostRecentRace → RegistrationOrder

> 33 races: 24 regular-season races, then a 9-race Chase for the top 12 in regular-season driver points. No win-and-in, no eliminations, no Championship 4. Qualifiers reset by seed (#1 2100, #2 2075, #3 2065, #4 2060, then −5 per seed to #12 2020) and accumulate points through the final race. Highest points at season end is champion.
> Race points: 1st 55, 2nd 35, 3rd 34 … 35th 2, 36th+ 1; stage 1 and stage 2 top-10 earn 10…1; fastest lap earns 1. Maximum 76 per race. Stage and fastest-lap results are never invented: they must be entered or parsed.

Assumptions / NR2003 adaptations:
* Fastest-lap point is awarded only to a driver-points-eligible driver the user designates; it is never inferred from an NR2003 export.
* Tied most-laps-led is not used in 2026 scoring.
* Ties in the Chase standings use season wins, then finish count-back, then best finish in the most recent race.

Sources:
* https://www.nascar.com/news-media/2026/01/12/nascar-returns-to-chase-championship-format-for-2026/
* https://www.nascar.com/news-media/2026/08/31/the-chase-101-how-nascars-new-championship-format-works/
* https://www.nascar.com/news-media/2025/02/04/nascar-unveils-xfinity-fastest-lap-for-2025-national-series-campaigns/amp/

### 2026 NASCAR Craftsman Truck Series — Chase

* Id: `truck_2026_chase` · series `truck` · year 2026 · mechanism NonEliminationChase2026 · 25 races
* Snapshot SHA-256: `b4a4ad94acfd7d76f1065b6b35fbf14e7aa5028bfdbdbf5bc31233f07b898d1f`
* Finishing points (P1–P43): 55, 35, 34, 33, 32, 31, 30, 29, 28, 27, 26, 25, 24, 23, 22, 21, 20, 19, 18, 17, 16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 1, 1, 1, 1, 1, 1, 1
* Bonuses: 2 stages paying 10/9/8/7/6/5/4/3/2/1 (P1 down) · fastest lap +1
* Postseason: Chase · 10 drivers · 7 races · qualification PointsOnly · reset SeedTable · champion HighestPoints
* Seed reset table: 2100, 2075, 2065, 2060, 2055, 2050, 2045, 2040, 2035, 2030
* Standings tie-breaks: MostWins → FinishCountback → BestFinishInMostRecentRace → RegistrationOrder
* Round tie-breaks: MostWins → FinishCountback → BestFinishInMostRecentRace → RegistrationOrder

> 25 races: 18 regular-season races, then a 7-race Chase for the top 10 in regular-season driver points. No win-and-in, no eliminations, no Championship 4. Qualifiers reset by seed (#1 2100, #2 2075, #3 2065, #4 2060, then −5 per seed to #10 2030) and accumulate points through the final race. Highest points at season end is champion.
> Race points: 1st 55, 2nd 35, 3rd 34 … 35th 2, 36th+ 1; stage 1 and stage 2 top-10 earn 10…1; fastest lap earns 1. Maximum 76 per race. Stage and fastest-lap results are never invented: they must be entered or parsed.

Assumptions / NR2003 adaptations:
* Fastest-lap point is awarded only to a driver-points-eligible driver the user designates; it is never inferred from an NR2003 export.
* Tied most-laps-led is not used in 2026 scoring.
* Ties in the Chase standings use season wins, then finish count-back, then best finish in the most recent race.

Sources:
* https://www.nascar.com/news-media/2026/01/12/nascar-returns-to-chase-championship-format-for-2026/
* https://www.nascar.com/news-media/2026/08/31/the-chase-101-how-nascars-new-championship-format-works/
* https://www.nascar.com/news-media/2025/02/04/nascar-unveils-xfinity-fastest-lap-for-2025-national-series-campaigns/amp/

### 2016 NASCAR Sprint Cup Series — Elimination Chase

* Id: `cup_2016_elimination` · series `cup` · year 2016 · mechanism EliminationPlayoffs2016 · 36 races
* Snapshot SHA-256: `71472e34bff707cfad38e92c1b044de070dc66306557efbc616987db3f13c040`
* Finishing points (P1–P43): 40, 39, 38, 37, 36, 35, 34, 33, 32, 31, 30, 29, 28, 27, 26, 25, 24, 23, 22, 21, 20, 19, 18, 17, 16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 1, 1, 1
* Bonuses: win +3 · led a lap +1 · most laps led +1
* Postseason: Chase for the Sprint Cup · 16 drivers · 10 races · qualification WinAndIn · reset BasePlusWins · champion BestFinishAmongFinalists
* Reset base 2000 + 3 per regular-season win
  * Round of 16: 3 race(s), 16 drivers, reset to 2000
  * Round of 12: 3 race(s), 12 drivers, reset to 3000
  * Round of 8: 3 race(s), 8 drivers, reset to 4000
  * Championship 4: 1 race(s), 4 drivers, reset to 5000
* Standings tie-breaks: MostWins → FinishCountback → BestFinishInMostRecentRace → RegistrationOrder
* Round tie-breaks: BestFinishInRound → EarliestBestFinishInRound → HigherChaseSeed → RegistrationOrder

> 36 races: 26 regular season, then a 10-race elimination Chase (16 → 12 → 8 → 4, rounds 3 / 3 / 3 / 1). A regular-season win puts an otherwise eligible driver in the Chase if they are in the top 30 in driver points and attempted every race (or hold a waiver). Chase drivers reset to 2,000 + 3 per regular-season win. Round resets: 2000 → 3000 → 4000 → 5000. Winning a race in a round locks a still-active driver into the next round only; other spots go on round points. The best finisher among the Championship 4 in the finale is champion.
> Race points: 1st 40, then −1 per position to 1; +3 win, +1 led a lap, +1 most laps led. No stage points.

Assumptions / NR2003 adaptations:
* Original 2016 top-30 points gate is used; the later top-20 rule is intentionally not applied.
* If more eligible winners than Chase spots: rank by win count, then regular-season points, then standings tie-breaks.
* Round ties: best finish in the round, then the earlier race in which it was achieved, then higher Chase seed.
* Tied most-laps-led: every tied driver receives the bonus.
* A race winner necessarily led the final lap and receives the led-a-lap bonus even if lap-leader data is missing.
* Eliminated drivers keep accumulating points without further resets and are ranked below all surviving contenders.
* 2016 final-event participation restrictions for certain 2015 Cup Chase drivers are modelled as entry-specific overrides, never inferred from names.

Sources:
* https://www.nascar.com/news-media/2014/01/30/nascar-announces-chase-for-the-sprint-cup-format-change/
* https://www.nascar.com/news-media/2016/02/11/nascar-announces-2016-competition-changes/amp/

### 2016 NASCAR Xfinity Series — Elimination Chase

* Id: `nxs_2016_elimination` · series `nxs` · year 2016 · mechanism EliminationPlayoffs2016 · 33 races
* Snapshot SHA-256: `2f0492cde62698117c5ac0e56ec5026a5829615eaaec3208c042701c5545c6f1`
* Finishing points (P1–P43): 40, 39, 38, 37, 36, 35, 34, 33, 32, 31, 30, 29, 28, 27, 26, 25, 24, 23, 22, 21, 20, 19, 18, 17, 16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 1, 1, 1
* Bonuses: win +3 · led a lap +1 · most laps led +1
* Postseason: Chase · 12 drivers · 7 races · qualification WinAndIn · reset BasePlusWins · champion BestFinishAmongFinalists
* Reset base 2000 + 3 per regular-season win
  * Round of 12: 3 race(s), 12 drivers, reset to 2000
  * Round of 8: 3 race(s), 8 drivers, reset to 3000
  * Championship 4: 1 race(s), 4 drivers, reset to 4000
* Standings tie-breaks: MostWins → FinishCountback → BestFinishInMostRecentRace → RegistrationOrder
* Round tie-breaks: BestFinishInRound → EarliestBestFinishInRound → HigherChaseSeed → RegistrationOrder

> 33 races: 26 regular season, then a 7-race elimination Chase (12 → 8 → 4, rounds 3 / 3 / 1). A regular-season win puts an otherwise eligible driver in the Chase if they are in the top 30 in driver points and attempted every race (or hold a waiver). Two Dash 4 Cash wins count as one win for Chase entry only (never as a race win or for seeding). Chase drivers reset to 2,000 + 3 per regular-season win. Round resets: 2000 → 3000 → 4000. Winning a race in a round locks a still-active driver into the next round only; other spots go on round points. The best finisher among the Championship 4 in the finale is champion.
> Race points: 1st 40, then −1 per position to 1; +3 win, +1 led a lap, +1 most laps led. No stage points.

Assumptions / NR2003 adaptations:
* Original 2016 top-30 points gate is used; the later top-20 rule is intentionally not applied.
* If more eligible winners than Chase spots: rank by win count, then regular-season points, then standings tie-breaks.
* Round ties: best finish in the round, then the earlier race in which it was achieved, then higher Chase seed.
* Tied most-laps-led: every tied driver receives the bonus.
* A race winner necessarily led the final lap and receives the led-a-lap bonus even if lap-leader data is missing.
* Eliminated drivers keep accumulating points without further resets and are ranked below all surviving contenders.
* 2016 final-event participation restrictions for certain 2015 Cup Chase drivers are modelled as entry-specific overrides, never inferred from names.

Sources:
* https://www.nascar.com/news-media/2016/01/19/chase-format-extended-to-xfinity-camping-world-truck-series/
* https://www.nascar.com/news-media/2016/01/19/nascar-announces-innovations-for-xfinity-camping-world-truck-series/amp/
* https://www.nascar.com/news-media/2016/01/19/xfinity-series-title-format-dash-4-cash-get-revamped/
* https://www.nascar.com/news-media/2016/02/11/nascar-announces-2016-competition-changes/amp/

### 2016 NASCAR Camping World Truck Series — Elimination Chase

* Id: `truck_2016_elimination` · series `truck` · year 2016 · mechanism EliminationPlayoffs2016 · 23 races
* Snapshot SHA-256: `2b7f7527da9129e1b862a7f33973c95041ad678ea567dddc9e08a70864f63c81`
* Finishing points (P1–P43): 32, 31, 30, 29, 28, 27, 26, 25, 24, 23, 22, 21, 20, 19, 18, 17, 16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1
* Bonuses: win +3 · led a lap +1 · most laps led +1
* Postseason: Chase · 8 drivers · 7 races · qualification WinAndIn · reset BasePlusWins · champion BestFinishAmongFinalists
* Reset base 2000 + 3 per regular-season win
  * Round of 8: 3 race(s), 8 drivers, reset to 2000
  * Round of 6: 3 race(s), 6 drivers, reset to 3000
  * Championship 4: 1 race(s), 4 drivers, reset to 4000
* Standings tie-breaks: MostWins → FinishCountback → BestFinishInMostRecentRace → RegistrationOrder
* Round tie-breaks: BestFinishInRound → EarliestBestFinishInRound → HigherChaseSeed → RegistrationOrder

> 23 races: 16 regular season, then a 7-race elimination Chase (8 → 6 → 4, rounds 3 / 3 / 1). A regular-season win puts an otherwise eligible driver in the Chase if they are in the top 30 in driver points and attempted every race (or hold a waiver). Chase drivers reset to 2,000 + 3 per regular-season win. Round resets: 2000 → 3000 → 4000. Winning a race in a round locks a still-active driver into the next round only; other spots go on round points. The best finisher among the Championship 4 in the finale is champion.
> Race points: 1st 32, then −1 per position to 1; +3 win, +1 led a lap, +1 most laps led. No stage points.

Assumptions / NR2003 adaptations:
* Original 2016 top-30 points gate is used; the later top-20 rule is intentionally not applied.
* If more eligible winners than Chase spots: rank by win count, then regular-season points, then standings tie-breaks.
* Round ties: best finish in the round, then the earlier race in which it was achieved, then higher Chase seed.
* Tied most-laps-led: every tied driver receives the bonus.
* A race winner necessarily led the final lap and receives the led-a-lap bonus even if lap-leader data is missing.
* Eliminated drivers keep accumulating points without further resets and are ranked below all surviving contenders.
* 2016 final-event participation restrictions for certain 2015 Cup Chase drivers are modelled as entry-specific overrides, never inferred from names.

Sources:
* https://www.nascar.com/news-media/2016/01/19/chase-format-extended-to-xfinity-camping-world-truck-series/
* https://www.nascar.com/news-media/2016/01/19/nascar-announces-innovations-for-xfinity-camping-world-truck-series/amp/
* https://www.nascar.com/news-media/2016/01/19/xfinity-series-title-format-dash-4-cash-get-revamped/
* https://www.nascar.com/news-media/2016/02/11/nascar-announces-2016-competition-changes/amp/

### 2012 NASCAR Sprint Cup Series — Chase (Wild Card)

* Id: `cup_2012_chase` · series `cup` · year 2012 · mechanism ClassicChase2012 · 36 races
* Snapshot SHA-256: `3a8cc517d19e58dfefb85ff76bb36d704ef5c35b01d33cddcbc573e22e1642eb`
* Finishing points (P1–P43): 43, 42, 41, 40, 39, 38, 37, 36, 35, 34, 33, 32, 31, 30, 29, 28, 27, 26, 25, 24, 23, 22, 21, 20, 19, 18, 17, 16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1
* Bonuses: win +3 · led a lap +1 · most laps led +1
* Postseason: Chase for the Sprint Cup · 12 drivers · 10 races · qualification TopPlusWildcards · reset BasePlusWins · champion HighestPoints
* Reset base 2000 + 3 per regular-season win
* Standings tie-breaks: MostWins → FinishCountback → BestFinishInMostRecentRace → RegistrationOrder
* Round tie-breaks: MostWins → FinishCountback → BestFinishInMostRecentRace → RegistrationOrder

> 36 races: 26 regular season, then a continuous 10-race Chase for 12 drivers. The top 10 in points qualify automatically; two wild cards go to drivers ranked 11th–20th with the most regular-season wins (points break ties; if too few winners, by points). Drivers below 20th cannot take a wild card. All 12 reset to 2,000; only the top-10 automatic qualifiers add 3 per regular-season win. No eliminations; most points after race 36 is champion.
> Race points: 1st 43, 2nd 42 … 43rd 1; +3 win, +1 led a lap, +1 most laps led. No stages, no fastest lap.

Assumptions / NR2003 adaptations:
* Wild-card rank is the regular-season points rank among driver-points-eligible drivers.
* Tied most-laps-led: every tied driver receives the bonus.
* A race winner necessarily led the final lap and receives the led-a-lap bonus even if lap-leader data is missing.

Sources:
* https://en.wikipedia.org/wiki/2012_NASCAR_Sprint_Cup_Series
* https://en.wikipedia.org/wiki/Chase_for_the_Sprint_Cup

### 2012 NASCAR Nationwide Series — Full-Season Championship

* Id: `nxs_2012_fullseason` · series `nxs` · year 2012 · mechanism FullSeasonClassic2012 · 33 races
* Snapshot SHA-256: `4fd1192c4560b4283ea0d2ab4a2798fea37add767f839729649ddaabb4b943e1`
* Finishing points (P1–P43): 43, 42, 41, 40, 39, 38, 37, 36, 35, 34, 33, 32, 31, 30, 29, 28, 27, 26, 25, 24, 23, 22, 21, 20, 19, 18, 17, 16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1
* Bonuses: win +3 · led a lap +1 · most laps led +1
* Postseason: none (full-season points champion)
* Standings tie-breaks: MostWins → FinishCountback → BestFinishInMostRecentRace → RegistrationOrder
* Round tie-breaks: MostWins → FinishCountback → BestFinishInMostRecentRace → RegistrationOrder

> 33-race full-season championship. NO Chase in 2012 for this series. Most driver points after the final race is champion. Race points: 1st 43, 2nd 42 … to 1; +3 win, +1 led a lap, +1 most laps led. First place always earns the fixed historical base, even in a smaller simulated field. Only drivers who declared this series for driver points score.

Assumptions / NR2003 adaptations:
* Tied most-laps-led: every tied driver receives the bonus.
* A race winner necessarily led the final lap and receives the led-a-lap bonus even if lap-leader data is missing.

Sources:
* https://en.wikipedia.org/wiki/2012_NASCAR_Nationwide_Series

### 2012 NASCAR Camping World Truck Series — Full-Season Championship

* Id: `truck_2012_fullseason` · series `truck` · year 2012 · mechanism FullSeasonClassic2012 · 22 races
* Snapshot SHA-256: `973179cc8e3e5185aa69271d29e1992ce27a92c218ba2e8be1a02fcbc6b02ddf`
* Finishing points (P1–P43): 36, 35, 34, 33, 32, 31, 30, 29, 28, 27, 26, 25, 24, 23, 22, 21, 20, 19, 18, 17, 16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 1, 1, 1, 1, 1, 1, 1
* Bonuses: win +3 · led a lap +1 · most laps led +1
* Postseason: none (full-season points champion)
* Standings tie-breaks: MostWins → FinishCountback → BestFinishInMostRecentRace → RegistrationOrder
* Round tie-breaks: MostWins → FinishCountback → BestFinishInMostRecentRace → RegistrationOrder

> 22-race full-season championship. NO Chase in 2012 for this series. Most driver points after the final race is champion. Race points: 1st 36, 2nd 35 … to 1; +3 win, +1 led a lap, +1 most laps led. First place always earns the fixed historical base, even in a smaller simulated field. Only drivers who declared this series for driver points score.

Assumptions / NR2003 adaptations:
* Tied most-laps-led: every tied driver receives the bonus.
* A race winner necessarily led the final lap and receives the led-a-lap bonus even if lap-leader data is missing.

Sources:
* https://en.wikipedia.org/wiki/2012_NASCAR_Camping_World_Truck_Series
