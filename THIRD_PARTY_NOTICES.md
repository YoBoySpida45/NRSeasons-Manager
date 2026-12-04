# Third-party notices

## Historical driver-number catalog (GPL-3.0 data)

`data/catalog/driver_number_catalog.csv.gz` (also embedded in the exe) and the pre-rendered
`Assets/NumberLogos` set are **derived from nascaR.data** by Kyle Grealis, with contributors Nick Triplett
and Gabriel Odom: https://kylegrealis.github.io/nascaR.data/ — source https://github.com/kylegrealis/nascaR.data
(package version 3.1.0, data downloaded 2026-12-04).

* nascaR.data is licensed under the **GNU General Public License v3**. The derived catalog is
  redistributed under the same licence; the full text is in `licenses/GPL-3.0.txt`.
* nascaR.data states its race data was "scraped with permission from DriverAverages.com"
  (https://www.driveraverages.com). Credit for the underlying results belongs to **DriverAverages.com**.
* What was derived: for every Cup, NXS and Truck race from 2007 to 2026, the series, season, race number,
  car number, driver name and team. No other fields are shipped. The transformation is reproducible with
  `NR2003.SeasonManager.DataTools catalog` (see `docs/CATALOG_REPORT.md`).
* The researched starter seed `data/seed/nr2003_driver_number_seed.csv` was supplied by the project owner.

## Series logos

PNG files in `SeriesLogos/` (beside the exe, and embedded in it). Each file's source page, author, licence
and conversion are recorded in `SeriesLogos/manifest.json`.

| File | Source | Licence |
|---|---|---|
| nascar_classic.png | Wikimedia Commons, File:NASCAR.svg | Public domain (Commons) |
| nascar_2017.png | Wikimedia Commons, File:NASCAR_logo_2017.svg | Public domain (Commons) |
| cup_2020-present.png | Wikimedia Commons, File:NASCAR_Cup_Series_logo.svg | Public domain (Commons) |
| nxs_xfinity_2015-2025.png | Wikimedia Commons, File:NASCAR_Xfinity_Series_logo.svg | Public domain (Commons) |
| nxs_oreilly_2026.png | Wikimedia Commons, File:NASCAR_OAP_SERIES_Logo.svg | Public domain (Commons) |
| truck_camping_world_2009-2022.png | Wikimedia Commons, File:NASCAR_Camping_World_Truck_Series_logo.png | Public domain (Commons) |
| truck_craftsman_2023-2026.png | Wikimedia Commons, File:NASCAR_Craftsman_Truck_Series_logo.svg | Public domain (Commons) |
| cup_nextel_2004-2007.png | English Wikipedia, File:NASCAR_Nextel_Cup_Series.svg | Non-free; hosted on Wikipedia under fair use |
| cup_sprint_2008-2016.png | English Wikipedia, File:Sprint_Cup_Series_logo.svg | Non-free; hosted on Wikipedia under fair use |
| cup_monster_energy_2017-2019.png | English Wikipedia, File:Monster_Energy_NASCAR_Cup_Series_logo.svg | Non-free; hosted on Wikipedia under fair use |
| nxs_busch_25th_2006.png | English Wikipedia, File:25th_Busch_logo.jpg | Non-free; hosted on Wikipedia under fair use |

"Public domain" is the status Wikimedia Commons gives these files (typically *ineligible for copyright*,
i.e. simple text and shapes). The marks are still **trademarks** of NASCAR and the series sponsors. The four
fair-use files are copyrighted; Wikipedia's fair-use rationale covers Wikipedia, not this app. They are
included at the project owner's request, only to identify the real series a season represents. Remove or
replace them if you redistribute the app (the app works without them and falls back to a text badge).

Not bundled: Nationwide Series 2008–2014 (no file found), Busch Series 2007 (the 2006 25th-anniversary logo
is used as an approximation), Craftsman Truck Series 2007–2008 (the Commons file with that name is the 2023
design).

NASCAR, the series names and logos are trademarks of their respective owners. This is an unofficial fan
tool; no affiliation or endorsement is implied.

## Software components (NuGet)

| Package | Version | Licence |
|---|---|---|
| .NET runtime and WPF (self-contained in the exe) | 10.0 | MIT |
| Microsoft.Data.Sqlite / SQLitePCLRaw / SQLite | 10.0.15 | MIT / Apache-2.0 / public domain |
| AngleSharp | 1.11.0 | MIT |
| SkiaSharp (+ native Skia) | 4.159.0 | MIT (Skia: BSD-3-Clause) |
| CommunityToolkit.Mvvm | 8.4.2 | MIT |
| Parquet.Net (DataTools only, not shipped) | 6.1.0 | MIT |
| xunit, Microsoft.NET.Test.Sdk, coverlet (tests only, not shipped) | — | Apache-2.0 / MIT |

## Fonts

The UI uses fonts installed with Windows (Segoe UI, Segoe Fluent Icons / Segoe MDL2 Assets, Bahnschrift).
No font files are redistributed. Generated number art does not use any font: the numerals are original vector stroke shapes defined in `NumberLogoRenderer.cs`.
