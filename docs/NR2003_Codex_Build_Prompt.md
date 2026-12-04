# CODEX BUILD PROMPT — NR2003 Season Manager

> **Task:** Build, test, package, and deliver a real standalone Windows desktop application, **NR2003 Season Manager**, for NASCAR Racing 2003 Season (NR2003). This is an implementation order, NOT a request for a mockup or a plan. Build the working source project and a self-contained `win-x64` Windows `.exe` release, with instructions to run it. Do not declare completion unless the application builds and its automated tests pass. If development is on Linux/macOS and WPF cannot be compiled there, still provide the full implementation, a verified Windows CI build workflow, and clearly identify whether the `.exe` has actually been produced.

## 1. The product

I want a season manager where I set the series, season name, number of races, schedule, points format, and championship rules, then import NR2003's **HTML race exports** after each event. The application parses the results, awards points according to the season's assigned rules, recalculates the championship, and instantly displays standings, points gained, positions gained/lost, race history, playoff qualification, Chase or playoff projections, and champion. A user should be able to manage multiple distinct seasons, for example a 2012-style Cup championship and a 2026 O'Reilly championship, simultaneously with ZERO rule or data crossover.

It must look and feel like a polished commercial sports-management app—not a debug utility. Use a deep navy blue visual system, transparent car-number graphics matched to the actual driver/number/series/season, sensible navigation, fast import preview, and compelling standings/playoff screens.

## 2. Technology and deliverables

- Platform: Windows 10/11 desktop, **C# on .NET 10 WPF**, MVVM via CommunityToolkit.Mvvm, SQLite with EF Core or parameterized SQLite, `AngleSharp` or `HtmlAgilityPack` for tolerant HTML parsing, and standard .NET imaging plus WPF vector drawing for number graphics. Do not use Electron, a browser-hosted website, or a command-line-only program.
- Produce a solution with separate projects: `NR2003.SeasonManager.App`, `.Core` (rules/domain), `.Infrastructure` (persistence and parsing), `.DataTools` (roster importer/PNG generator), and `.Tests` (xUnit/NUnit).
- Deliver `README.md`, `RULES_AND_SOURCES.md`, migration scripts, starter database/catalog, full source, tests and fixtures, sample HTML exports (synthetic fixtures clearly labeled), a `build-release.ps1`, and `.github/workflows/windows-release.yml` for a real Windows runner. Create final artifacts under `dist/win-x64/`.
- Publish Windows x64 as a **self-contained** app: `dotnet publish NR2003.SeasonManager.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=embedded -o dist/win-x64`. Adjust the project path to the real solution, test launch on Windows, and ensure SQLite native libraries, bundled data, theme and assets work in published form.
- Default user data storage: `%LOCALAPPDATA%/NR2003SeasonManager/`, not inside Program Files or beside the executable. Store app settings, `.db` and imported files under an organized season directory. Never delete or change the original NR2003 files.
- Offline-first: normal season creation, images, results import, recalculation, and browsing must not need internet. Downloading the *historical catalog during app development* is allowed; ship the generated database and images or arrange fully offline first-use generation from shipped data. No API keys.
- Build the app, don't only suggest how to build it. If encountering an unknown HTML export form, inspect actual samples if available, implement robust import adapters, and fail with an understandable “unsupported format” diagnostic rather than inventing results.

## 3. Season setup and navigation

Implement a guided **New Season** wizard:
1. Season name, local championship year, parent series: `cup`, `nxs` (sponsor-branded as Busch / Nationwide / Xfinity / O'Reilly according to year), or `truck`.
2. Choose a **locked historical rules preset** or a **Custom Rules clone**. Historical presets must never be mutated by editing another season. Show the rule name, year, explanation and a preview of number of drivers, rounds and points.
3. Set schedule and length; include preset standard lengths and custom 1–60 race calendars. Add/reorder/remove races; track, event name, date, race index and optional laps. Import a CSV schedule; support manual race creation.
4. Choose the last N races as Chase/playoff, applicable only to Chase-capable formats. When shortening or lengthening a season, reposition the postseason boundary to the last N races and keep the appropriate series-specific count/round configuration; if a seven-race elimination format cannot fit, display a validation error or let a **custom** format explicitly override round lengths. Never silently change historical rules and still call them authentic.
5. Configure driver roster, optional team, car number, number logo, driver championship eligibility, results-folder path and optional scoring overrides.
6. Confirmation screen summarizes exact formula, postseason boundary and championship eligibility.

Navigation: persistent left rail with **Dashboard**, **My Seasons**, **Schedule**, **Import Results**, **Standings**, **Chase / Playoffs**, **Driver Profiles**, **Race Center**, **Drivers & Numbers**, **Rules Studio**, **History / Statistics**, and **Settings**. Clicking a season must clearly scope all screens to that season. Prominent season switcher in top navigation; breadcrumb and clear badges `CUP / 2016 SPRINT`, `NXS / 2026 O'REILLY`, etc.

Dashboard cards: completed races / total, championship leader, projected Chase cutoff, next race, recent winner, import status, average field, points gap, standings movement, race winners and countdown to Chase. Include a points progression line chart and change-over-time table.

## 4. EXPLICIT historical rules — keep these as nine separate immutable presets

Use identifiers **`cup_2026_chase`**, **`nxs_2026_chase`**, **`truck_2026_chase`**; **`cup_2016_elimination`**, **`nxs_2016_elimination`**, **`truck_2016_elimination`**; **`cup_2012_chase`**, **`nxs_2012_fullseason`**, **`truck_2012_fullseason`**. These are distinct rule definitions, not one loose “year selector.” Do not reuse postseason logic of a different series. Make each preset serializable, versioned and independently tested. A season stores a deep copy/snapshot of its chosen preset with an immutable ruleset version/hash. A custom derivative gets its own ID and name.

### A. 2026 NASCAR rules: all three national series have a non-elimination Chase

- 2026 **Cup**: standard **36** total events = **26 regular-season + final 10 Chase**; **16 Chase-eligible drivers**.
- 2026 **O'Reilly Auto Parts Series** (NXS / second tier): standard **33** events = **24 regular + final 9 Chase**; **12 Chase drivers**. It is **NOT** always a 10-race Chase.
- 2026 **Craftsman Truck Series**: standard **25** events = **18 regular + final 7 Chase**; **10 Chase drivers**. It is **NOT** always a 10-race Chase.
- **NO win-and-in. NO eliminations. NO Championship Four.** Entrants qualify solely by regular-season driver points position (subject to actual eligibility/penalties); a winner outside top 16/12/10 is *not* automatically in. All Chase qualifiers remain championship-eligible for all their Chase races.
- Race-finishing points: **1st = 55; 2nd = 35; 3rd = 34; 4th = 33; ... 35th = 2; 36th or lower = 1**. Apply to all three series, using actual position and entrants (not a hard-coded “43-car” field). Plus **up to 10 points for each of the first two stage finishes** (10 for stage winner through 1 for 10th), and **one fastest-lap point** when eligible under the series rules. The maximum available with two stages and fastest lap is 76. A typical NR2003 HTML result does NOT natively supply authentic stage positions or a NASCAR-style fastest-lap award: provide optional stage results input and fastest-lap award UI, show **unknown/missing**, and never silently award invented stage points.
- At the Chase boundary reset qualifying drivers to starting points by regular-season seed: seed #1 **2100**, #2 **2075**, #3 **2065**, then #4 **2060**, #5 **2055**, decrement **5** per position to #16 **2000**; truncate for NXS at #12 **2020** and Trucks at #10 **2030**. Check the arithmetic in automated tests. A driver at seed #12 should have **2020**, not an assumed 2040.
- Accumulate points during the Chase without further resets, eliminations, win-and-advance, or carry-over playoff-point bonuses. The highest Chase championship points at completion is champion, not necessarily the final-race winner. Show “regular season standings,” “Chase starting points,” and “Chase/live championship standings” separately.
- Only score stage/fastest-lap entries the user supplies or that are reliably present in the parsed export. Show “Provisional: stage results missing” when relevant.

### B. 2016 elimination-era NASCAR rules: win-and-you're-in with SERIES-SPECIFIC fields

**Cup / Sprint Cup**: standard 36 races; races 1–26 regular season; last **10** postseason races; Chase starts with **16**, then **12** after 3 races, **8** after the next 3, **4** after the next 3, then a **single finale**: layout **3 / 3 / 3 / 1**. Label Round of 16, Round of 12, Round of 8, Championship 4.

**Xfinity**: standard 33 races; races 1–26 regular; last **7** postseason; **12 → 8 → 4**; round layout **3 / 3 / 1** (Round of 12, Round of 8, Championship 4). The 2016 **Dash 4 Cash** detail matters: **two Dash 4 Cash bonus wins counted as equivalent to one win for Chase entry**, under historical eligibility conditions; model this as a separate eligibility qualification field, NEVER as a fictitious race win in the results. Do not automatically grant any extra numeric points without confirming that precise rule.

**Camping World Truck**: standard 23 races; races 1–16 regular; last **7** postseason; **8 → 6 → 4**, round layout **3 / 3 / 1** (Round of 8, Round of 6, Championship 4).

All three:
- **Regular season “win-and-in”**: a regular-season win makes a driver eligible for a Chase berth *if* the driver is otherwise championship-eligible, is within the **top 30 in regular-season driver points** under the ORIGINAL 2016 rule, and attempted to qualify for every required race (or has an explicit NASCAR-style approved waiver). Historical NASCAR explainer pages were subsequently edited to show a newer **top 20** rule; do **not** retrofit the newer rule into the **2016** preset. Reserve Chase slots first for qualified winners; if eligible winning drivers exceed grid capacity use race-win count, then points/tie-breaks. Fill remaining slots from regular-season points among eligible drivers. For NXS include 2016 Dash 4 Cash equivalency as entry qualification.
- Exactly **one primary declared national series per driver for driver-championship points**; if a Cup driver enters an NXS or Truck race without NXS/Truck championship eligibility, their finish still exists in the race report, but **they do not receive driver championship points in that lower series** and cannot steal a Chase/Championship 4 berth. Default eligibility requires review when missing; make waiver and declaration auditable manual inputs. Optionally handle owner points in a SEPARATE future mode; never pretend they're driver points.
- **Points for race finishes, 2016**: 40-car maximum starting field for Cup and NXS; **32-car** for Trucks. 1st gets base **40** (Cup/NXS) or **32** (Truck); 2nd one less, etc to last = 1, plus **3 race-win bonus points**, **1 for leading at least one lap**, and **1 for leading the most laps**, if applicable. A winning driver who led the final lap necessarily gets the led-a-lap point. If lap-led information is missing, mark the result provisional and allow correction; do not guess “most laps led.” There are **NO NASCAR stage points in 2016**, and NO 2017+ playoff points.
- Chase starting reset: qualified drivers **2,000 + 3 for EACH regular-season win**. Other series-specific qualification bonuses cannot be silently treated as wins.
- Postseason advancement: at the end of each three-race round, **a round win by a qualified, still-active Chase driver locks that driver into the NEXT ROUND**, but does **not** skip multiple rounds or automatically clinch the final championship; fill other advancing positions by **points earned that round**, with correct NASCAR tie-breaks based on best finishes in that round. Entrants must be active in the current round to win advancement. Show “Locked by Win,” “Advancing on Points,” “On the Bubble,” and “Eliminated.”
- Advancing drivers reset at subsequent rounds: **3,000** points for second round; Cup additionally **4,000** for third round; all series **4,000** for a four-driver finale except Cup **5,000**. Specifically: Cup **2000 → 3000 → 4000 → 5000**, Xfinity and Truck **2000 → 3000 → 4000**. Drivers eliminated from title contention must not be reintroduced through later results/wins. Show their appropriate final position and historical points accounting separately; do not allow them to rank ahead of surviving contenders in title standings.
- **Championship 4 finale**: the **best-finishing of the four eligible finalists** wins the title, regardless of other drivers' results; no win bonus, stage points, or most-laps-led bonuses influence which of those four wins the title. Drivers outside the Championship 4 may still win the race. Ties/rare exceptions must be handled explicitly.
- Driver eligibility, penalties, awarded win/advancement exemptions and **2016 final-event restrictions on certain 2015 Cup Chase entrants racing in lower-series championship finales** should be represented as season/entry-specific overrides rather than guessed from driver names. If a fully realistic historical 2016 season is selected, include the cross-series championship-finale participation restriction in source notes and validation.

### C. 2012 — ONLY Cup had the Chase

- Correct branding for 2012: **Sprint Cup / Nationwide / Camping World Truck**. “Busch Series” is historically correct for the second tier **through 2007**, **not for 2012** (Nationwide in 2008–2014, Xfinity in 2015–2025, O'Reilly from 2026). Still allow user to choose a personal custom display name.
- **2012 Cup**: standard **36 races**, **26 regular + 10-race Chase**, **12 Chase drivers**, NO elimination rounds and NO Championship 4. Regular-season points top **10** automatically qualify; remaining **two wild cards** from drivers sitting **11th–20th** in regular-season points, prioritized by **regular-season wins** with regular-season points used as tiebreaker. If too few win-qualified drivers, fill available wild-card places by regular-season points among those ranks. Drivers **below 20th** cannot take wild-card berths just because they won. Chase entrants reset to **2000**; ONLY the top-10 **automatic qualifiers** get **3 bonus points per regular-season win**. Wild-card qualifiers receive **NO win-seeding bonus**, even if they won multiple races. From there it is a continuous 10-race points contest; championship goes to highest points at season's end.
- **2012 Nationwide**: **NO CHASE**; full 33-race championship. **2012 Camping World Trucks**: **NO CHASE**; full 22-race championship. Never show a fictional Chase bracket for either. The calendar length is configurable for fictional seasons.
- 2012 per-race finishing points: **43** for 1st, **42** for 2nd, decrement to **1** for 43rd in Cup and Nationwide; Trucks used **36** entries, so **36** for 1st down to 1 for 36th. Add **3 points for race win**, **1 for leading any lap**, **1 for leading the most laps**. Do not award stage points or fastest-lap points, which did not exist in that points structure. A finishing result with a smaller simulated field should use the historical fixed max base for 1st (43 or 36), not incorrectly start first place at the number of entered cars.
- Enforce 2012 declared-series driver-points eligibility in Nationwide/Trucks too, separate from race winner and optional owner points.

### D. Ties, eligibility, penalties, exception transparency

- Research the original NASCAR tie-break rules and implement season-aware tie-breaks; in the basic accumulated standings use wins, seconds, thirds etc. Where applicable, playoff cutoff/round ties use best individual race finish in the relevant round and the event when that finish was first achieved. Implement deterministic tie resolution with explicit on-screen descriptions and tests; never silently use alphabetical order as the sporting tiebreak.
- Keep statuses for attempted qualification, missing a race, granted waiver, championship declaration, Dash 4 Cash results, penalties, disqualifications, manual bonus awards and race/round forfeiture. Drivers may start a race while ineligible for **driver points** in that series.
- Penalties can remove points, remove win eligibility, change playoff status and require all later snapshots to recalculate. Add audit log with old/new value, timestamp and explanation.
- Winner/points leader/champion **must** be selected according to the specific season's stored ruleset, not global settings. At all times include a **Rules Audit** screen with a human-readable explanation of why a particular driver received their points or Chase position.

## 5. NR2003 HTML race-results import — the core feature

- Allow file selection, multiple files, drag-and-drop, and optionally **watch a user-selected `NR2003/exports_imports` folder** for newly created `.html` or `.htm` files. NR2003 exports via the Standings screen; the app must explicitly tell the user to export the **race results HTML**, not confuse qualifying, standings or entry list exports with results. Do not assume it generates a CSV or JSON.
- HTML parser must be robust to old NR2003 export styles, extra tables, spacing, HTML entities, encoded names, inconsistent columns and localized templates. Heuristically choose the **Race Results** table by headings and content; preview confidence and raw cells. Support e.g. `Pos`, `Car`, `Driver`, `Laps`, `Laps Led`, `Status`, `Time` where present. Parse car numbers as **strings**, preserving `00`, `01`, `07`, `09`, etc. Support unknown/partial/DNF drivers and one-race replacement entries.
- Import wizard steps: **(1)** pick target season and race, **(2)** choose HTML, **(3)** show parsed grid / warnings, **(4)** match driver identities and car numbers from historical library, **(5)** supply missing lap-led / stages / fastest lap or skip marking provisional, **(6)** preview per-driver points with detailed bonus breakdown, **(7)** commit transaction, **(8)** show updated race results, standings and playoff projection.
- Do not guess stages or fastest lap from position. When a 2012/2016 source lacks “led at least one lap” or “most laps led,” mark unknown, accept user input, and make the classification provisional. Any reconstructed data must be explicitly distinguished from genuine imported values.
- Keep an immutable copy of source HTML and SHA-256 file hash. Import should be **idempotent**: reimport of the same file into the same race warns and offers “view existing”, “reconcile changes” or “replace with revision”; never double-add points. Prevent same imported race being accidentally applied to different schedule events without an explicit reassignment warning.
- Recalculate standings deterministically **from ordered race event records** on every correction, replay, deletion, reschedule or rule edit. Use SQLite transactions and preserve historical snapshots for point-delta UI.
- Expose mistakes to users: unrecognized columns, missing field positions, duplicate car numbers, ambiguous driver aliases, conflict between existing roster and imported number, lap-led totals greater than total race laps, duplicate position entries, wrong series and missing events. Show validation instead of throwing unhandled exceptions.
- Include 2012, 2016 and 2026 synthetic HTML samples for Cup, NXS and Truck, plus fixtures for weird whitespace, `&amp;`, `00`, driver aliases and truncated rows. Include a “Try demo race” flow with sample seasons using synthetic data.

## 6. Driver names and **transparent number PNGs** — 2007 through 2026 inclusive

**Do not just ship a manually typed list of current drivers.** Build a historical look-up covering **20 complete seasons (2007–2026)** for each of three national series. Include real car numbers associated with race results. Car numbers are associated with **series + year + race/entry + driver**, NOT permanently with a person's name: the same driver may use different numbers, switch series, or share a number with someone in another season. For 2026 Cup, #88 is **Connor Zilisch**, #97 is **Shane van Gisbergen**; Kyle Busch drove #8 early in 2026, and RCR's second car was renumbered #33 during the season. This is exactly why a year-only mapping is sometimes insufficient.

Research and generate the full initial registry using the openly documented **nascaR.data** datasets (race-level NASCAR data, used with permission from DriverAverages.com):

- Documentation: `https://kylegrealis.github.io/nascaR.data/`
- Cup CSV: `https://nascar.kylegrealis.com/cup_series.csv`
- Second-tier/NXS CSV: `https://nascar.kylegrealis.com/nxs_series.csv`
- Truck CSV: `https://nascar.kylegrealis.com/truck_series.csv`
- Key columns documented: `Season`, `Race`, `Car`, `Driver`, `Team`, `Finish`, `Laps`, `Led`. Fetch at **development/build time** with retry/caching, validate structure/length, subset 2007–2026, and compile a local driver-number catalog/database with provenance. `Car` MUST be read as **text**; do not lose leading zeros. Do not rely on dataset racing points for calculating NR2003 custom points. Source dataset is a historical alias/number reference, not the authority for scoring rules.
- The accompanying `nr2003_driver_number_seed.csv` contains **230 researched starter associations**, split between Cup, NXS and Truck in 2007, 2012, 2016 and 2026. **Merge/validate these against race-level history, preserve legitimate multiple matches and record discrepancies for review.** It is *not* a complete historical 20-year database; do not falsely advertise it as exhaustive. Do not replace the 20-year import with this partial file.
- Build registry keys based on `series_id + year + driver_canonical_id + car_number + race_index` (or normalized race interval); include alias, source URL, last verified date, team (if known), and confidence. Prioritize actual HTML car number at a specific event, then an exact race-year association, then most frequent number for that driver/series/year, then manual user override. Never force a unique single driver→number mapping across career.
- Common name variants: `William Byron`, `Dale Earnhardt, Jr.`, `Dale Earnhardt Jr.`, `A. J. Allmendinger`/`AJ Allmendinger`, `Shane van Gisbergen`, accented `Daniel Suárez`/`Daniel Suarez`; normalize punctuation/diacritics **for matching only**, but preserve authentic display names. Display a review dialog when matching confidence is low; never silently merge two different drivers.
- For every historical `(series, season, driver, car number)` association generate/cache a transparent **RGBA PNG** with an original editable typographic number design (NOT scraped copyright-protected official number artwork). Use truly transparent background, crisp white/stroked or accent-colored numbers, optional team-like stylizations that are YOUR OWN, anti-aliased edges, consistent visible size. Example files: `Assets/NumberLogos/cup/2016/jimmie-johnson/48.png`, `Assets/NumberLogos/nxs/2016/ryan-preece/01.png`, `Assets/NumberLogos/nxs/2026/sheldon-creed/00.png`, `Assets/NumberLogos/truck/2012/ross-chastain/08.png`; avoid filename conflicts with a stable identifier/hash if needed. Include opt-in **user-supplied licensed authentic number art** and per-driver PNG replacement. Do not download/rehost NASCAR logos, photographs or proprietary number art without rights.
- All standings rows, imported results and driver profile headers should show the correct PNG; fallback to a generated number tile and label when unresolved. Provide number-image style chooser, automatic PNG regeneration, batch export, manual mapping editor and “wrong number?” correction UI.
- The packaged app must work offline. Ship the complete generated catalog and either packaged PNG assets or deterministic on-device PNG generation from the shipped catalog. Provide exact counts (drivers, rows, seasons, logos) and an audit report to verify the claimed 2007–2026 coverage.

### Researched driver–number examples to seed and verify

Use the exact, series-specific driver mappings in the **attached CSV** (and the full appendix at the end of this prompt). Never use these as a single undifferentiated mapping. Examples of important collisions:
- **Cup 2012**: Brad Keselowski `2`, Jimmie Johnson `48`, Tony Stewart `14`, Jeff Gordon `24`, Dale Earnhardt Jr. `88`, Kevin Harvick `29`.
- **Cup 2016**: Jimmie Johnson `48`, Kyle Busch `18`, Denny Hamlin `11`, Joey Logano `22`, Carl Edwards `19`, Chase Elliott `24`, Kyle Larson `42`, Martin Truex Jr. `78`.
- **Cup 2026**: Kyle Larson `5`, Denny Hamlin `11`, Joey Logano `22`, Chase Elliott `9`, William Byron `24`, Connor Zilisch `88`, Shane van Gisbergen `97`.
- **Nationwide 2012**: Ricky Stenhouse Jr. `6`, Elliott Sadler `2`, Austin Dillon `3`, Danica Patrick `7`, Cole Whitt `88`.
- **Xfinity 2016**: Elliott Sadler `1`, Justin Allgaier `7`, Daniel Suárez `19`, Erik Jones `20`, Bubba Wallace `6`, Ryan Preece `01`, Ray Black Jr. `07`.
- **O'Reilly 2026**: Jesse Love `2`, Justin Allgaier `7`, Austin Hill `21`, Sheldon Creed `00`, Ryan Ellis `02`, Josh Bilicki `07`.
- **Truck 2012**: James Buescher `31`, Timothy Peters `17`, Ty Dillon `3`, Matt Crafton `88`, Ross Chastain `08`.
- **Truck 2016**: Johnny Sauter `21`, William Byron `9`, Matt Crafton `88`, Christopher Bell `4`, Cole Custer `00`, John Wes Townley `05`.
- **Truck 2026**: Ty Majeski `88`, Ben Rhodes `99`, Layne Riggs `34`, Corey LaJoie `10`, Grant Enfinger `9`.

## 7. Premium design and usability specification

- Main background **navy `#071A36`**, rail `#06142C`, cards `#10294F`, card hover `#17365E`, separators `#27496E`, main text `#EEF5FF`, secondary text `#AFC1DC`, primary accent **electric blue/cyan `#42C8FA`**, green `#26D6A0`, caution amber `#FFB75A`. Do not use flat Windows Forms defaults. Use rounded 12–18px cards, subtle drop shadows, generous whitespace and tasteful gradients—avoid excessive glow.
- App top bar: product logo/wordmark, season selector, series label, current event, action button **Import Race**, app-wide search and settings.
- Left nav can collapse. Clear page heading, breadcrumb and contextual shortcuts. Windows 125%/150% scaling, high-DPI support; works at 1366×768 and 1920×1080 without offscreen controls. Resizable columns and persistent saved layouts; light animations that do not block responsiveness.
- **Standings**: beautiful dense but readable table with rank, transparent number PNG, driver, car number, team, points, gap, wins, top 5s, top 10s, starts, stage points, points this race, +/- ranks and Chase status. Group championship contenders vs noncontenders. Search/filter/sort, hover mini-card, and drill-down to driver. Display a crown for champion, clear Chase cutoff divider, advancement statuses with explanatory tooltips. Numeric columns right-aligned and tabular.
- **Race Center**: event header, track/date/number, results rows, race winner hero tile, points summary, manual lap/stage panel and “Apply Correction” flow; show source HTML for audit.
- **Chase / Playoffs**: for 2016 render 3/3/3/1 or 3/3/1 round columns and auto-advance indicators; for 2012 Cup and 2026 show a *continuous Chase leaderboard* with cutline (2012: two wildcards) and starting points. For 2012 NXS/Truck show a **Full-season championship** view and no Chase widget.
- **Driver Profile**: historical number logos by year and series, career results in this simulation, points graph, podiums/wins, team, races and all registered car-number aliases. Clicking a driver row opens details.
- **Rules Studio**: locked verified presets as read-only cards with sources; clone to custom, edit points for winner/positions, lap bonuses, stage/fastest-lap behavior, eligibility, series, field cap, win-and-in toggle, eligible field size, wildcard positions, Chase length, round widths, reset/seeding arithmetic and tie-break methods. Validation detects impossible round lengths/field counts; label cloned format **Custom**, not genuine 2016/2012/2026.
- Accessible keyboard navigation, controls with labels, high contrast, legible number art and tooltips. Thoughtful empty states and actual error handling. Save and restore window size/selection and last-open season.

## 8. Suggested domain design and invariants

Tables/entities: `Season`, `SeasonRulesSnapshot`, `Series`, `ScheduleEvent`, `DriverIdentity`, `DriverAlias`, `DriverEntry` (number and team per race/year), `RaceResult`, `RaceBonus`, `ImportedFile`, `ScoringRevision`, `RacePointsLedger`, `StandingsSnapshot`, `ChaseSeed`, `PlayoffRound`, `PlayoffRoundDriverStatus`, `DeclaredChampionship`, `EligibilityOverride`, `Penalty`, `NumberLogoAsset`, `SourceProvenance`, and `AuditEvent`. Use GUID IDs and foreign keys; SQLite migrations, indexes on `season_id/event_id/driver_id`. The `Series` of each race event must agree with the season. Use `decimal` or exact integer points (not float). Never make a global static current scoring rules engine.

Implement `IRulesEngine` with **three distinct mechanism families** — `NonEliminationChase2026`, `EliminationPlayoffs2016`, `ClassicChase2012`, plus `FullSeasonClassic2012` — referenced by the nine independent per-series rule presets. Isolate scoring formula, championship eligibility, cutline qualification, seeded reset, round advancement, final placement, and tie-breaker in separate pure functions. They must receive `SeasonRulesSnapshot` as input and return immutable calculation results. Recompute from first race when any upstream data changes.

Treat the driver registry as **reference metadata** and season participant as a separate entity; changing historical number images/aliases must not change scored race result IDs. If a number changes during a season, record the event-specific entry number. Support separate independent concurrently open seasons; no cross-series or cross-era leakage via caches, static settings or database joins.

## 9. Non-negotiable tests / acceptance criteria

Create automated test suites and verify:
1. **2026 Cup** 36/26+10, Chase 16; **2026 O'Reilly** 33/24+9, Chase 12; **2026 Truck** 25/18+7, Chase 10. Race win alone never qualifies. Starting seeds #1=2100, #2=2075, #3=2065, #16=2000; all qualifiers remain live during Chase.
2. **2016 Cup** 16→12→8→4 and 3/3/3/1, **2016 NXS** 12→8→4 and 3/3/1, **2016 Trucks** 8→6→4 and 3/3/1. Round winner advances ONLY one round. Use the original 2016 top-30 eligibility gate, required starts/waiver, and series declaration. A fourth-place eligible finalist can win title if other finalists finish behind them, even if a non-finalist wins the race.
3. **2012 Cup** 12 Chase drivers (10 automatic + 2 11–20 win-priority wildcards), plus 3-per-win Chase seed ONLY for top-10 automatic. No eliminations. **2012 NXS/Truck have NO Chase**.
4. Finish-points sanity: 2026 winner 55 vs second 35; 2016 Cup/NXS 40+3 win+lap bonuses, 2016 Truck 32+3+bonuses; 2012 Cup/NXS 43+3+bonuses, 2012 Truck 36+3+bonuses; stage awards only in 2026.
5. `00`, `01`, `07`, `08` remain exactly that in CSV/HTML/SQLite and are used to select matching transparent PNGs.
6. **Isolation**: import Cup 2016 result and Truck 2026 result into different seasons and verify their scores, eligibility, reset stages, winner entry and images NEVER cross-contaminate. The same car number in multiple years maps to different drivers.
7. **Import dedup**: importing identical HTML twice produces identical standings and one scored race; after correction/reimport all remaining standings are recomputed. Disqualified/ineligible winners do not incorrectly obtain Chase entries.
8. **Driver changes cars** within a season; driver identity remains same, number image changes for that event. Multiple drivers sharing a number across different events remain separate identities.
9. Changing rules for custom Season A does not change historical Season B. A 2016 NXS season has no 2016 Cup third elimination round. A 2026 Truck season never takes a Cup 10-race Chase.
10. Screenshots/golden layout tests at 1366×768 and 1920×1080; verify all primary workflows with synthetic HTML. Test release exe on Windows using CI and record executable size, checksum, and launch success. Provide instructions to run `dotnet test` and publish.

## 10. Execution plan — implement in phases, do not stop at a proposal

1. Create solution, buildable shell, theme and navigation with real SQLite persistence.
2. Implement versioned ruleset configs and pure rules engines; write unit tests first for all nine presets.
3. Write historical 2007–2026 ingestion code and generate driver/number/series/year catalog and RGBA PNGs; merge supplied seed file, preserve collision/conflict information, output verification counts and a provenance report.
4. Build HTML import parser + reconciliation UX; test multiple HTML variants and proper number normalization.
5. Implement race scoring ledger, live standings, Chase/round engine and audit UI.
6. Complete premium screens, charts, driver profiles, filtering, custom rules editor, season setup wizard and settings.
7. Ship demo seasons with labeled *synthetic* data; run tests, fix problems, package Windows `.exe`, and write real quick-start instructions and known limitations. Provide a short evidence-based release report including test results and whether Windows binary was actually compiled/boot-tested.

**Do not skip development because authentic official number graphics are unavailable:** generate clean original transparent number graphics, and support user-supplied artwork. **Do not invent missing historical results or unsupported postseason rules.** Seek authentic test exports; if unavailable be explicit about parser limits and use synthetic samples only for parser tests. Prioritize a working, accurate championship simulator over ornamental features.

## 11. Research and historical references to include in `RULES_AND_SOURCES.md`

NASCAR official rules/source reading (the app should retain original source links, dates and any assumptions):

- NASCAR 2026 Chase announcement: https://www.nascar.com/news-media/2026/01/12/nascar-returns-to-chase-championship-format-for-2026/
- NASCAR 2026 Chase 101: https://www.nascar.com/news-media/2026/08/31/the-chase-101-how-nascars-new-championship-format-works/
- NASCAR 2025 fastest-lap point (relevant to 2026): https://www.nascar.com/news-media/2025/02/04/nascar-unveils-xfinity-fastest-lap-for-2025-national-series-campaigns/amp/
- NASCAR 2016 Xfinity and Truck Chase announcement (original top-30 rule): https://www.nascar.com/news-media/2016/01/19/chase-format-extended-to-xfinity-camping-world-truck-series/
- NASCAR 2016 Dash 4 Cash and Chase: https://www.nascar.com/news-media/2016/01/19/nascar-announces-innovations-for-xfinity-camping-world-truck-series/amp/
- NASCAR 2014 Cup elimination format which was in use in 2016: https://www.nascar.com/news-media/2014/01/30/nascar-announces-chase-for-the-sprint-cup-format-change/
- NASCAR 2016 reduced starting field changes: https://www.nascar.com/news-media/2016/02/11/nascar-announces-2016-competition-changes/amp/
- NASCAR original 2016 qualification notes: https://www.nascar.com/news-media/2016/01/19/xfinity-series-title-format-dash-4-cash-get-revamped/
- NASCAR/series historical 2012 season standings and source charts, plus independent archived Chase 2012 wildcard description; document all details checked and sources.
- Historical data documentation: https://kylegrealis.github.io/nascaR.data/ and https://kylegrealis.github.io/nascaR.data/articles/ingesting-nascar-data.html ; confirm terms, **verify redistribution rights before bundling any third-party source rows**, and preserve credit for DriverAverages.com data. If redistribution is not permitted, ship the independently authored starter catalog and a local import/bootstrap tool that users can run with authorized source data instead of silently violating source terms.
- Historical roster cross-checks: https://www.jayski.com/cup-teams/2026-nascar-cup-series-team-driver-chart/ and NASCAR 2026 driver roster/entry lists. For 2026 source #88 Connor Zilisch/#97 Shane van Gisbergen from 2026 official NASCAR entry lists. RCR car-number change: https://www.nascar.com/news-media/2026/05/22/cup-series-richard-childress-racing-no-33-entry-replaces-no-8/ .

# APPENDIX — RESEARCHED STARTER DRIVER + NUMBER MAP (NOT FULL 2007–2026 CATALOG)

The mappings below are also provided in a UTF-8 CSV with provenance links. They are historical *reference entries*, not immutable “every race” entries; historical race-level ingestion must review multi-number drivers and ensure event specificity. `nxs` is a stable series ID covering Busch/Nationwide/Xfinity/O'Reilly names depending on season.

## 2007

**Cup (cup, 2007) — 13 associations:**

Carl Edwards **#99**; Clint Bowyer **#07**; Dale Earnhardt Jr. **#8**; Denny Hamlin **#11**; Jamie McMurray **#26**; Jeff Burton **#31**; Jeff Gordon **#24**; Jimmie Johnson **#48**; Kevin Harvick **#29**; Kurt Busch **#2**; Kyle Busch **#5**; Matt Kenseth **#17**; Tony Stewart **#20**.

**Second tier (Busch/Nationwide/Xfinity/O’Reilly) (nxs, 2007) — 4 associations:**

Brad Keselowski **#88**; Carl Edwards **#60**; David Reutimann **#99**; Jason Leffler **#38**.

**Truck (truck, 2007) — 6 associations:**

Jack Sprague **#60**; Johnny Benson **#23**; Matt Crafton **#88**; Mike Skinner **#5**; Ron Hornaday Jr. **#33**; Todd Bodine **#30**.

## 2012

**Cup (cup, 2012) — 23 associations:**

AJ Allmendinger **#22**; Aric Almirola **#43**; Brad Keselowski **#2**; Carl Edwards **#99**; Clint Bowyer **#15**; Dale Earnhardt Jr. **#88**; Denny Hamlin **#11**; Greg Biffle **#16**; Jamie McMurray **#1**; Jeff Burton **#31**; Jeff Gordon **#24**; Jimmie Johnson **#48**; Joey Logano **#20**; Juan Pablo Montoya **#42**; Kasey Kahne **#5**; Kevin Harvick **#29**; Kyle Busch **#18**; Marcos Ambrose **#9**; Martin Truex Jr. **#56**; Matt Kenseth **#17**; Paul Menard **#27**; Ryan Newman **#39**; Tony Stewart **#14**.

**Second tier (Busch/Nationwide/Xfinity/O’Reilly) (nxs, 2012) — 11 associations:**

Austin Dillon **#3**; Brad Keselowski **#22**; Brian Scott **#11**; Cole Whitt **#88**; Danica Patrick **#7**; Elliott Sadler **#2**; James Buescher **#30**; Justin Allgaier **#31**; Mike Wallace **#01**; Ricky Stenhouse Jr. **#6**; Sam Hornish Jr. **#12**.

**Truck (truck, 2012) — 17 associations:**

Brendan Gaughan **#2**; Cale Gale **#33**; James Buescher **#31**; Jason Leffler **#18**; Jennifer Jo Cobb **#10**; Joey Coulter **#22**; John Wes Townley **#09**; Johnny Sauter **#13**; Justin Lofton **#6**; Matt Crafton **#88**; Miguel Paludo **#32**; Nelson Piquet Jr. **#30**; Ron Hornaday Jr. **#9**; Ross Chastain **#08**; Timothy Peters **#17**; Todd Bodine **#11**; Ty Dillon **#3**.

## 2016

**Cup (cup, 2016) — 29 associations:**

AJ Allmendinger **#47**; Aric Almirola **#43**; Austin Dillon **#3**; Brad Keselowski **#2**; Carl Edwards **#19**; Casey Mears **#13**; Chase Elliott **#24**; Chris Buescher **#34**; Clint Bowyer **#15**; Dale Earnhardt Jr. **#88**; Danica Patrick **#10**; David Ragan **#23**; Denny Hamlin **#11**; Greg Biffle **#16**; Jamie McMurray **#1**; Jimmie Johnson **#48**; Joey Logano **#22**; Kasey Kahne **#5**; Kevin Harvick **#4**; Kurt Busch **#41**; Kyle Busch **#18**; Kyle Larson **#42**; Martin Truex Jr. **#78**; Matt Kenseth **#20**; Paul Menard **#27**; Ricky Stenhouse Jr. **#17**; Ryan Blaney **#21**; Ryan Newman **#31**; Trevor Bayne **#6**.

**Second tier (Busch/Nationwide/Xfinity/O’Reilly) (nxs, 2016) — 21 associations:**

Blake Koch **#11**; Brandon Jones **#33**; Brendan Gaughan **#62**; Brennan Poole **#48**; Bubba Wallace **#6**; Chase Elliott **#88**; Dakoda Armstrong **#28**; Daniel Suárez **#19**; David Starr **#44**; Elliott Sadler **#1**; Erik Jones **#20**; Garrett Smithley **#0**; Jeremy Clements **#51**; Joey Gase **#52**; Justin Allgaier **#7**; Ray Black Jr. **#07**; Ross Chastain **#4**; Ryan Preece **#01**; Ryan Reed **#16**; Ryan Sieg **#39**; Ty Dillon **#3**.

**Truck (truck, 2016) — 17 associations:**

Austin Wayne Self **#22**; Ben Rhodes **#41**; Cameron Hayley **#13**; Christopher Bell **#4**; Cole Custer **#00**; Daniel Hemric **#19**; Grant Enfinger **#33**; John Hunter Nemechek **#8**; John Wes Townley **#05**; Johnny Sauter **#21**; Jordan Anderson **#66**; Matt Crafton **#88**; Rico Abreu **#98**; Spencer Gallagher **#23**; Timothy Peters **#17**; Tyler Reddick **#29**; William Byron **#9**.

## 2026

**Cup (cup, 2026) — 37 associations:**

AJ Allmendinger **#16**; Alex Bowman **#48**; Austin Cindric **#2**; Austin Dillon **#3**; Austin Hill **#33**; Brad Keselowski **#6**; Bubba Wallace **#23**; Carson Hocevar **#77**; Chase Briscoe **#19**; Chase Elliott **#9**; Chris Buescher **#17**; Christopher Bell **#20**; Cody Ware **#51**; Cole Custer **#41**; Connor Zilisch **#88**; Daniel Suárez **#7**; Denny Hamlin **#11**; Erik Jones **#43**; Joey Logano **#22**; John Hunter Nemechek **#42**; Josh Berry **#21**; Kyle Busch **#8**; Kyle Larson **#5**; Michael McDowell **#71**; Noah Gragson **#4**; Ricky Stenhouse Jr. **#47**; Riley Herbst **#35**; Ross Chastain **#1**; Ryan Blaney **#12**; Ryan Preece **#60**; Shane van Gisbergen **#97**; Todd Gilliland **#34**; Ty Dillon **#10**; Ty Gibbs **#54**; Tyler Reddick **#45**; William Byron **#24**; Zane Smith **#38**.

**Second tier (Busch/Nationwide/Xfinity/O’Reilly) (nxs, 2026) — 28 associations:**

Anthony Alfredo **#96**; Austin Green **#87**; Austin Hill **#21**; Blaine Perkins **#31**; Brandon Jones **#20**; Brennan Poole **#44**; Brent Crews **#19**; Carson Kvapil **#1**; Corey Day **#17**; Dean Thompson **#26**; Harrison Burton **#24**; Jeb Burton **#27**; Jeremy Clements **#51**; Jesse Love **#2**; Josh Bilicki **#07**; Justin Allgaier **#7**; Kyle Sieg **#28**; Lavar Scott **#45**; Parker Retzlaff **#99**; Patrick Staropoli **#48**; Rajah Caruth **#88**; Ryan Ellis **#02**; Ryan Sieg **#39**; Sam Mayer **#41**; Sammy Smith **#8**; Sheldon Creed **#00**; Taylor Gray **#54**; William Sawalich **#18**.

**Truck (truck, 2026) — 24 associations:**

Andrés Pérez **#44**; Ben Rhodes **#99**; Brenden Queen **#12**; Chandler Smith **#38**; Christian Eckes **#91**; Cole Butcher **#13**; Corey LaJoie **#10**; Daniel Hemric **#19**; Dawson Sutton **#26**; Frankie Muniz **#33**; Gio Ruggiero **#17**; Grant Enfinger **#9**; Jake Garcia **#98**; Josh Reaume **#22**; Justin Haley **#16**; Kaden Honeycutt **#11**; Kris Wright **#81**; Layne Riggs **#34**; Spencer Boyd **#76**; Stewart Friesen **#52**; Tanner Gray **#15**; Timothy Tyrrell **#14**; Ty Majeski **#88**; Tyler Ankrum **#18**.

**Reminder:** Download and ingest all three historical series datasets for every year **2007–2026** and populate remaining associations; the above is a curated starter, not a claim of exhaustive coverage.
