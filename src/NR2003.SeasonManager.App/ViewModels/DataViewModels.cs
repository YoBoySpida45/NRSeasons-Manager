using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NR2003.SeasonManager.App.Services;
using NR2003.SeasonManager.Core.Calculation;
using NR2003.SeasonManager.Core.Domain;
using NR2003.SeasonManager.Core.Rules;
using NR2003.SeasonManager.Infrastructure.Catalog;
using NR2003.SeasonManager.Infrastructure.Imaging;
using NR2003.SeasonManager.Infrastructure.Seasons;

namespace NR2003.SeasonManager.App.ViewModels;

// =====================================================================================  Drivers & Numbers (catalog)
public sealed record AssociationVm(NumberAssociation A, string ArtPath, bool UserArt, string ArtSource, string? FontLabel)
{
    public string Driver => A.DriverName;
    public string Number => "#" + A.CarNumber;
    public string Role => A.Role switch { "main" => "Main", "relief/part" => "Relief / part", _ => "–" };
    public string Races => A.Races > 0 ? $"{A.Races} race(s)" : A.Starts is int s ? $"{s} start(s)" : A.IsMain ? "full season" : "–";
    public string RaceSpan => A.RaceIndexes.Count == 0 ? "" : A.FirstRace == A.LastRace ? $"R{A.FirstRace}" : $"R{A.FirstRace}–R{A.LastRace}";
    public string Team => string.Join(" / ", A.Teams);
    public string Font => FontLabel ?? "–";
    public string Source => A.Source switch
    {
        var x when x.StartsWith("number_db+race_data", StringComparison.Ordinal) => "Number database + race data",
        var x when x.StartsWith("number_db", StringComparison.Ordinal) => "Number database",
        var x when x.StartsWith("race_data", StringComparison.Ordinal) => "Race data only",
        _ => "Seed only (unconfirmed)",
    };
}

public sealed record FontVm(NumberFont F, string ArtPath, string ArtSource, bool UserArt)
{
    public string Label => F.Label;
    public string Number => "#" + F.CarNumber;
    public string Seasons => F.Seasons;
    public string Team => F.TeamGroup;
    public string Drivers => F.MainDrivers;
    public string Manufacturers => string.Join(" / ", F.Manufacturers);
    public string CutoutText => F.HasCutout ? $"Cutout fits {F.CutoutYearsText}" : "";
}

/// <summary>One real image in a number font's gallery.</summary>
public sealed record ArtThumbVm(string Path, string Caption, string Tip, string Url);

/// <summary>One roster entry checked against the number database, with its quick-assign menu.</summary>
public sealed partial class RosterPairingVm : ObservableObject
{
    public required Participant P { get; init; }
    public required PairingCheck Check { get; init; }
    public string? ArtPath { get; init; }
    public IReadOnlyList<QuickAssignOption> QuickOptions { get; init; } = [QuickAssignOption.Keep];
    [ObservableProperty] private QuickAssignOption _quickChoice = QuickAssignOption.Keep;
    public string Driver => P.DisplayName;
    public string Number => P.DefaultCarNumber is { Length: > 0 } n ? "#" + n : "–";
    public string Team => P.Team ?? "";
    public bool NeedsAttention => Check.NeedsAttention;
    public bool HasQuickOptions => QuickOptions.Count > 1;
    public string State => Check.Status switch { PairingStatus.Match => "ok", PairingStatus.Mismatch or PairingStatus.DriverNotListed => "warn", _ => "info" };
    public string Text => (Check.Status == PairingStatus.Match ? "✓ " : Check.NeedsAttention ? "⚠ " : "") + Check.Message;
}

public sealed partial class DriversNumbersViewModel(MainViewModel main) : PageViewModel(main)
{
    public override string Title => "Drivers & Numbers";
    public override bool RequiresSeason => false;
    public IReadOnlyList<SeriesId> SeriesOptions { get; } = SeriesInfo.All;
    public IReadOnlyList<int> YearOptions { get; } = Enumerable.Range(2006, 21).Reverse().ToList();
    public IReadOnlyList<NumberStyle> Styles { get; } = Enum.GetValues<NumberStyle>();
    public ObservableCollection<AssociationVm> Items { get; } = [];
    public ObservableCollection<FontVm> Fonts { get; } = [];
    public ObservableCollection<RosterPairingVm> RosterChecks { get; } = [];

    /// <summary>0 = drivers by season, 1 = number fonts, 2 = season number check.</summary>
    [ObservableProperty] private int _tabIndex;
    [ObservableProperty] private SeriesId _series = SeriesId.Cup;
    [ObservableProperty] private int _year = 2016;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private AssociationVm? _selected;
    [ObservableProperty] private FontVm? _selectedFont;
    [ObservableProperty] private bool _fontsAllYears;
    [ObservableProperty] private bool _showAllRoster;
    [ObservableProperty] private NumberStyle _style = NumberStyle.Classic;
    [ObservableProperty] private string _statsText = "";
    [ObservableProperty] private string _numberHistory = "";
    [ObservableProperty] private string _artDescription = "";
    [ObservableProperty] private string? _previewResolved;
    [ObservableProperty] private string? _previewClassic;
    [ObservableProperty] private string? _previewSpeed;
    [ObservableProperty] private string? _previewOutline;
    [ObservableProperty] private string _rosterSummary = "";
    [ObservableProperty] private string _artCredit = "";
    [ObservableProperty] private string _fontArtCredit = "";
    [ObservableProperty] private string _fontDesigns = "";
    public ObservableCollection<ArtThumbVm> FontGallery { get; } = [];
    private bool _initialised;

    public bool HasSeasonForCheck => Season is not null;

    public override void Load()
    {
        if (!_initialised && Season is { } s && s.Year is >= 2006 and <= 2026) { _series = s.Series; _year = s.Year; OnPropertyChanged(nameof(Series)); OnPropertyChanged(nameof(Year)); }
        _initialised = true;
        _style = Services.NumberLogos.Style;
        OnPropertyChanged(nameof(Style));
        var st = Services.Catalog.Stats();
        var db = Services.Catalog.Numbers;
        var withArt = db.Fonts.Count(f => f.HasCutout || db.ArtForFont(f).Count > 0);
        StatsText = $"Number database: {st.NumberDbRows:N0} driver-season rows and {st.NumberFonts} number fonts, 2006–2026 · " +
                    $"real number art: {db.Artworks.Count:N0} images, {withArt} of {db.Fonts.Count} fonts have their own ({st.NumberFontCutouts} cutouts) · " +
                    $"{st.Associations:N0} driver–number–season pairs after adding race data ({st.RaceDataOnly:N0} only in race data) · {st.Drivers:N0} drivers";
        Fill();
        FillFonts();
        FillRosterChecks();
        OnPropertyChanged(nameof(HasSeasonForCheck));
    }

    partial void OnSeriesChanged(SeriesId value) { Fill(); FillFonts(); }
    partial void OnYearChanged(int value) { Fill(); FillFonts(); }
    partial void OnSearchChanged(string value) { Fill(); FillFonts(); }
    partial void OnFontsAllYearsChanged(bool value) => FillFonts();
    partial void OnShowAllRosterChanged(bool value) => FillRosterChecks();
    partial void OnStyleChanged(NumberStyle value)
    {
        Services.NumberLogos.Style = value;
        Services.Settings.Update(s => s.NumberStyle = value.ToString());
        Fill();
        FillFonts();
    }

    public static string ArtSource(NumberLogoResult r) => r.Kind switch
    {
        NumberArtKind.UserDriver => "Yours (driver)",
        NumberArtKind.UserFont => "Yours (font)",
        NumberArtKind.SeasonArt => "Real · season",
        NumberArtKind.Cutout => "Team cutout",
        NumberArtKind.TeamArt => $"Real · {r.Art?.YearsText}",
        NumberArtKind.BorrowedArt => "Real · other team",
        NumberArtKind.GeneratedFont => "Generated",
        _ => "Generated (no font)",
    };

    private static string Credit(NumberArtwork? a) => a is null ? "" : $"Image: {a.SourceLabel} — {a.Title} · {a.PageUrl}";

    partial void OnSelectedFontChanged(FontVm? value)
    {
        FontGallery.Clear();
        FontArtCredit = FontDesigns = "";
        if (value is null) return;
        var db = Services.Catalog.Numbers;
        var shown = Services.NumberLogos.GetFont(value.F, null, value.F.Covers(Year) && !FontsAllYears ? Year : null);
        FontArtCredit = shown.Art is { } a ? Credit(a) : shown.Kind == NumberArtKind.Cutout ? $"Image: {value.F.CutoutSource ?? "cutout"} · {value.F.CutoutUrl}" : "";
        foreach (var art in db.ArtForFont(value.F))
            if (Services.NumberLogos.ArtPath(art.ArtId) is { } p)
                FontGallery.Add(new ArtThumbVm(p, art.YearsText + (art.Variant.Length > 0 ? " " + art.Variant : ""), $"{art.Title} · {art.SourceLabel}", art.PageUrl));
        var designs = db.DesignsFor(value.F);
        if (designs.Count > 0)
            FontDesigns = "Number-artwork CSV: " + string.Join(" · ", designs.Select(d => $"{d.Label} ({d.AssetStatus})"));
    }

    private void Fill()
    {
        var keep = Selected?.A;
        Items.Clear();
        var q = Search.Trim().TrimStart('#');
        foreach (var a in Services.Catalog.Season(Series, Year)
                     .Where(a => q.Length == 0 || a.DriverName.Contains(q, StringComparison.OrdinalIgnoreCase) || a.CarNumber == q || a.Teams.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase)))
                     .OrderBy(a => a.CarNumber.Length).ThenBy(a => a.CarNumber, StringComparer.Ordinal).ThenByDescending(a => a.IsMain).ThenByDescending(a => a.Weight))
        {
            var r = Services.NumberLogos.Get(Req(a));
            Items.Add(new AssociationVm(a, r.Path, r.IsUserSupplied, ArtSource(r), Services.Catalog.Numbers.Font(r.FontId ?? a.FontId)?.Label));
        }
        Selected = Items.FirstOrDefault(i => keep is not null && i.A.DriverKey == keep.DriverKey && i.A.CarNumber == keep.CarNumber) ?? Items.FirstOrDefault();
    }

    private void FillFonts()
    {
        var keep = SelectedFont?.F.FontId;
        Fonts.Clear();
        var q = Search.Trim().TrimStart('#');
        foreach (var f in Services.Catalog.Numbers.Fonts
                     .Where(f => f.Series == Series && (FontsAllYears || f.Covers(Year)))
                     .Where(f => q.Length == 0 || f.CarNumber == q || f.Label.Contains(q, StringComparison.OrdinalIgnoreCase) || f.MainDrivers.Contains(q, StringComparison.OrdinalIgnoreCase))
                     .OrderBy(f => f.CarNumber.Length).ThenBy(f => f.CarNumber, StringComparer.Ordinal).ThenBy(f => f.FirstYear))
        {
            // art for the selected season when the font covers it (else the font's own art: cutout or first season with art)
            var r = Services.NumberLogos.GetFont(f, null, f.Covers(Year) && !FontsAllYears ? Year : null);
            Fonts.Add(new FontVm(f, r.Path, ArtSource(r), r.IsUserSupplied));
        }
        SelectedFont = Fonts.FirstOrDefault(x => x.F.FontId == keep) ?? Fonts.FirstOrDefault();
    }

    private void FillRosterChecks()
    {
        RosterChecks.Clear();
        if (Season is not { } season) { RosterSummary = "Open a season to check its roster against the number database."; return; }
        var roster = Main.Participants;
        var all = roster.Select(p =>
        {
            var check = Services.Catalog.Check(season.Series, season.Year, p.DisplayName, p.DefaultCarNumber, p.Team);
            // a "this number is X" suggestion only makes sense when X is not already someone else on the roster
            var options = new List<QuickAssignOption> { QuickAssignOption.Keep };
            options.AddRange(check.Suggestions.Where(x => x.Kind == PairingKind.DriversNumber || roster.All(o => o.DriverKey != x.DriverKey)).Select(QuickAssignOption.From));
            return new RosterPairingVm { P = p, Check = check, ArtPath = Main.NumberArtPath(p.DriverId), QuickOptions = options };
        }).ToList();
        var attention = all.Count(x => x.NeedsAttention);
        var matched = all.Count(x => x.Check.Status == PairingStatus.Match);
        foreach (var x in all.Where(x => ShowAllRoster || x.NeedsAttention).OrderByDescending(x => x.NeedsAttention).ThenBy(x => x.P.RegistrationOrder))
            RosterChecks.Add(x);
        RosterSummary = $"{season.Name}: {roster.Count} drivers · {matched} match the {season.Year} {SeriesInfo.ShortName(season.Series)} number database · " +
                        (attention == 0 ? "no name/number conflicts." : $"{attention} pair a name and number differently — choose a pairing and Apply.") +
                        (ShowAllRoster ? "" : " (Showing conflicts only.)");
    }

    private static NumberLogoRequest Req(NumberAssociation a) => new(a.Series, a.Year, a.DriverName, a.CarNumber, a.Teams.FirstOrDefault(), a.DriverKey);

    partial void OnSelectedChanged(AssociationVm? value)
    {
        if (value is null) { NumberHistory = ArtDescription = ArtCredit = ""; PreviewResolved = PreviewClassic = PreviewSpeed = PreviewOutline = null; return; }
        var req = Req(value.A);
        var resolved = Services.NumberLogos.Get(req);
        PreviewResolved = resolved.Path;
        ArtDescription = resolved.Description;
        ArtCredit = Credit(resolved.Art);
        PreviewClassic = Services.NumberLogos.Get(req, NumberStyle.Classic).Path;
        PreviewSpeed = Services.NumberLogos.Get(req, NumberStyle.Speed).Path;
        PreviewOutline = Services.NumberLogos.Get(req, NumberStyle.Outline).Path;
        var career = Services.Catalog.ForDriver(value.A.DriverKey).OrderBy(a => a.Year).ThenBy(a => a.Series)
            .Select(a => $"{a.Year} {SeriesInfo.ShortName(a.Series)} #{a.CarNumber}{(a.Teams.FirstOrDefault() is { } t ? $" ({t})" : "")}");
        var others = Services.Catalog.ByNumber(Series, Year, value.A.CarNumber).Where(a => a.DriverKey != value.A.DriverKey).Select(a => a.DriverName).ToList();
        NumberHistory = $"Career numbers: {string.Join(" · ", career)}" + (others.Count > 0 ? $"\nAlso drove #{value.A.CarNumber} in {Year}: {string.Join(", ", others)}" : "");
    }

    [RelayCommand]
    private void InstallArt()
    {
        if (Selected is null) return;
        var file = Main.Dialogs.OpenFile("Choose your licensed number artwork (PNG)", "Images (*.png;*.jpg)|*.png;*.jpg");
        if (file is null) return;
        if (Try(() => Services.NumberLogos.InstallUserArt(Req(Selected.A), file), "Your artwork now overrides this driver's number for this season.")) Fill();
    }

    [RelayCommand]
    private void RemoveArt()
    {
        if (Selected is null) return;
        if (Try(() => Services.NumberLogos.RemoveUserArt(Req(Selected.A)), "Removed your artwork for this driver; the number font's art is used again.")) Fill();
    }

    [RelayCommand]
    private void InstallFontArt()
    {
        var fontId = TabIndex == 1 ? SelectedFont?.F.FontId : Services.NumberLogos.FontFor(Req(Selected!.A))?.FontId;
        if (fontId is null) { Status = "This car has no number font in the database; use 'Use my artwork for this driver' instead."; return; }
        var file = Main.Dialogs.OpenFile($"Choose your number artwork for {fontId} (PNG)", "Images (*.png;*.jpg)|*.png;*.jpg");
        if (file is null) return;
        if (Try(() => Services.NumberLogos.InstallFontArt(fontId, file), $"Your artwork is now used for every driver of {fontId}.")) { Fill(); FillFonts(); }
    }

    [RelayCommand]
    private void RemoveFontArt()
    {
        var fontId = TabIndex == 1 ? SelectedFont?.F.FontId : Selected is { } s ? Services.NumberLogos.FontFor(Req(s.A))?.FontId : null;
        if (fontId is null) return;
        if (Try(() => Services.NumberLogos.RemoveFontArt(fontId), $"Removed your artwork for {fontId}.")) { Fill(); FillFonts(); }
    }

    [RelayCommand]
    private void ExportSeason()
    {
        var folder = Main.Dialogs.PickFolder("Export transparent number PNGs to…");
        if (folder is null) return;
        var reqs = Services.Catalog.Season(Series, Year).Select(Req).ToList();
        Try(() => Services.NumberLogos.ExportBatch(reqs, folder, Style), $"Exported {reqs.Count} PNGs for {SeriesInfo.ShortName(Series)} {Year} to {folder}.");
    }

    [RelayCommand]
    private void ExportFonts()
    {
        var folder = Main.Dialogs.PickFolder("Export one transparent PNG per number font to…");
        if (folder is null) return;
        var fonts = Fonts.Select(f => f.F).ToList();
        Try(() => Services.NumberLogos.ExportFonts(fonts, folder, Style), $"Exported {fonts.Count} number-font PNGs (FONT_ID.png) to {folder}.");
    }

    [RelayCommand]
    private void OpenUserArtFolder() => Try(() => Process.Start(new ProcessStartInfo(Services.Paths.UserArtDir) { UseShellExecute = true }));

    [RelayCommand]
    private void OpenFontArtFolder()
    {
        Directory.CreateDirectory(Services.NumberLogos.UserFontArtDir);
        Try(() => Process.Start(new ProcessStartInfo(Services.NumberLogos.UserFontArtDir) { UseShellExecute = true }));
    }

    // ------------------------------------------------------------------ season number check (quick assign)

    [RelayCommand]
    private void ApplyRosterPairing(RosterPairingVm? row)
    {
        if (row?.QuickChoice.Suggestion is not { } q || Season is not { } season) return;
        if (Try(() => ApplyPairing(season, row.P, q), $"{row.P.DisplayName}: {q.Label}.")) FillRosterChecks();
    }

    [RelayCommand]
    private void ApplyAllRosterPairings()
    {
        if (Season is not { } season) return;
        var rows = RosterChecks.Where(r => r.NeedsAttention).ToList();
        var n = 0;
        foreach (var r in rows)
        {
            var q = r.QuickChoice.Suggestion ?? (r.QuickOptions.Count > 1 ? r.QuickOptions[1].Suggestion : null);
            if (q is null) continue;
            if (Try(() => ApplyPairing(season, r.P, q))) n++;
        }
        Status = $"Applied {n} number-database pairing(s); standings recalculated.";
        FillRosterChecks();
    }

    private void ApplyPairing(Season season, Participant p, PairingSuggestion q)
    {
        var why = $"Quick assign from the {season.Year} {SeriesInfo.ShortName(season.Series)} number database ({q.Label})";
        if (q.Kind == PairingKind.DriversNumber)
        {
            Seasons.UpdateParticipant(p with { DefaultCarNumber = q.CarNumber, Team = q.Team ?? p.Team }, why);
            return;
        }
        // "this number is X": the roster entry becomes X; the old name stays as an alias for imports
        Seasons.UpdateParticipant(p with { DisplayName = q.DriverName, Team = q.Team ?? p.Team, DefaultCarNumber = q.CarNumber }, why);
        if (DriverNames.Normalize(p.DisplayName) != DriverNames.Normalize(q.DriverName)) Seasons.AddAlias(p.DriverId, p.DisplayName);
    }
}

// =====================================================================================  Rules Studio
public sealed record PointsRowVm(int Position, int Points);
public sealed record RoundRowVm(string Name, int Races, int Drivers, int ResetPoints);

public sealed partial class RulesStudioViewModel(MainViewModel main) : PageViewModel(main)
{
    public override string Title => "Rules Studio";
    public override bool RequiresSeason => false;
    public ObservableCollection<RulesChoice> Rulesets { get; } = [];
    public ObservableCollection<PointsRowVm> PointsTable { get; } = [];
    public ObservableCollection<RoundRowVm> RoundsTable { get; } = [];
    public ObservableCollection<string> Issues { get; } = [];
    public ObservableCollection<string> Sources { get; } = [];

    [ObservableProperty] private RulesChoice? _selected;
    [ObservableProperty] private string _explanation = "";
    [ObservableProperty] private string _bonusText = "";
    [ObservableProperty] private string _postseasonText = "";
    [ObservableProperty] private string _tieBreakText = "";
    [ObservableProperty] private bool _isEditable;
    // editable fields (custom rulesets only)
    [ObservableProperty] private string _editName = "";
    [ObservableProperty] private int _editRaces;
    [ObservableProperty] private int _editWinner;
    [ObservableProperty] private int _editSecond;
    [ObservableProperty] private int _editDecrement;
    [ObservableProperty] private int _editMinimum;
    [ObservableProperty] private int _editWinBonus;
    [ObservableProperty] private int _editLedLap;
    [ObservableProperty] private int _editMostLed;
    [ObservableProperty] private int _editFastestLap;
    [ObservableProperty] private int _editStageCount;
    [ObservableProperty] private int _editFieldSize;

    public override void Load()
    {
        var keep = Selected?.Rules.Id;
        Rulesets.Clear();
        foreach (var r in RulesPresets.All()) Rulesets.Add(new RulesChoice(r, true));
        foreach (var r in Seasons.ListCustomRulesets()) Rulesets.Add(new RulesChoice(r, false));
        var current = Season is null ? null : Seasons.GetRulesSnapshot(Season.Id).Rules.Id;
        Selected = Rulesets.FirstOrDefault(r => r.Rules.Id == keep) ?? Rulesets.FirstOrDefault(r => r.Rules.Id == current) ?? Rulesets.FirstOrDefault();
    }

    partial void OnSelectedChanged(RulesChoice? value)
    {
        PointsTable.Clear(); RoundsTable.Clear(); Issues.Clear(); Sources.Clear();
        if (value is null) return;
        var r = value.Rules;
        IsEditable = !value.IsPreset;
        Explanation = r.Explanation;
        for (var p = 1; p <= Math.Min(r.FieldCap, 43); p++) PointsTable.Add(new PointsRowVm(p, r.FinishPoints.PointsFor(p)));
        var b = r.Bonuses;
        BonusText = $"Win bonus +{b.WinBonus} · led a lap +{b.LedLapBonus} · most laps led +{b.MostLapsLedBonus}" +
                    (b.UsesStages ? $" · {b.StageCount} stages paying {string.Join("/", b.StagePoints)}" : " · no stages") +
                    (b.UsesFastestLap ? $" · fastest lap +{b.FastestLapPoints}" : "");
        if (r.Postseason is { } ps && r.HasPostseason)
        {
            PostseasonText = $"{ps.DisplayName}: {ps.FieldSize} drivers via {ps.Qualification} over the last {ps.RaceCount} races; reset {ps.Reset.Kind}; champion by {ps.ChampionMode}.";
            foreach (var rd in ps.Rounds) RoundsTable.Add(new RoundRowVm(rd.Name, rd.RaceCount, rd.Drivers, rd.ResetPoints));
        }
        else PostseasonText = "No postseason: most points after the final race wins.";
        TieBreakText = "Standings ties: " + string.Join(" → ", r.StandingsTieBreaks) + (r.RoundTieBreaks.Count > 0 ? "\nRound ties: " + string.Join(" → ", r.RoundTieBreaks) : "");
        foreach (var s in r.Sources) Sources.Add(s);
        foreach (var a in r.Assumptions) Sources.Add("Assumption: " + a);
        foreach (var i in RulesetValidator.Validate(r)) Issues.Add((i.IsError ? "Error: " : "Note: ") + i.Message);
        EditName = r.Name; EditRaces = r.StandardRaceCount;
        EditWinner = r.FinishPoints.WinnerPoints; EditSecond = r.FinishPoints.SecondPlacePoints; EditDecrement = r.FinishPoints.Decrement; EditMinimum = r.FinishPoints.MinimumPoints;
        EditWinBonus = b.WinBonus; EditLedLap = b.LedLapBonus; EditMostLed = b.MostLapsLedBonus; EditFastestLap = b.FastestLapPoints; EditStageCount = b.StageCount;
        EditFieldSize = r.Postseason?.FieldSize ?? 0;
    }

    [RelayCommand]
    private void Clone()
    {
        if (Selected is null) return;
        var copy = Selected.Rules.CloneAsCustom($"{Selected.Rules.Name} (custom)");
        if (Try(() => Seasons.SaveCustomRuleset(copy), "Custom copy created. It is clearly labelled as NOT an authentic historical format."))
        {
            Load();
            Selected = Rulesets.FirstOrDefault(r => r.Rules.Id == copy.Id);
        }
    }

    [RelayCommand]
    private void SaveCustom()
    {
        if (Selected is not { IsPreset: false } sel) return;
        var r = sel.Rules;
        var edited = r with
        {
            Name = EditName.Trim(),
            StandardRaceCount = EditRaces,
            Version = r.Version + 1,
            FinishPoints = r.FinishPoints with { WinnerPoints = EditWinner, SecondPlacePoints = EditSecond, Decrement = EditDecrement, MinimumPoints = EditMinimum },
            Bonuses = r.Bonuses with { WinBonus = EditWinBonus, LedLapBonus = EditLedLap, MostLapsLedBonus = EditMostLed, FastestLapPoints = EditFastestLap, StageCount = EditStageCount },
            Postseason = r.Postseason is null ? null : r.Postseason with { FieldSize = EditFieldSize },
        };
        var errors = RulesetValidator.Validate(edited).Where(i => i.IsError).ToList();
        if (errors.Count > 0) { Error = string.Join(Environment.NewLine, errors.Select(e => e.Message)); return; }
        if (Try(() => Seasons.SaveCustomRuleset(edited), "Custom ruleset saved."))
        {
            Load();
            Selected = Rulesets.FirstOrDefault(x => x.Rules.Id == edited.Id);
        }
    }

    [RelayCommand]
    private void DeleteCustom()
    {
        if (Selected is not { IsPreset: false } sel) return;
        if (!Main.Dialogs.Confirm("Delete custom ruleset", $"Delete '{sel.Name}'? Seasons already using it keep their own snapshot.")) return;
        if (Try(() => Seasons.DeleteCustomRuleset(sel.Rules.Id), "Custom ruleset deleted.")) Load();
    }

    [RelayCommand]
    private void ApplyToSeason()
    {
        if (Selected is null || Season is null) return;
        if (Selected.Rules.Series != Season.Series) { Error = $"This ruleset is for {SeriesInfo.ShortName(Selected.Rules.Series)}; the current season is {SeriesInfo.ShortName(Season.Series)}."; return; }
        if (!Main.Dialogs.Confirm("Change season rules", $"Apply '{Selected.Name}' to '{Season.Name}'? Every race is re-scored and the change is recorded in the audit log.")) return;
        Try(() => Seasons.ReplaceRules(Season.Id, Selected.Rules, $"Rules changed to {Selected.Name} in Rules Studio"), "Rules applied; championship recalculated.");
    }
}

// =====================================================================================  Rules audit
public sealed partial class RulesAuditViewModel(MainViewModel main) : PageViewModel(main)
{
    public override string Title => "Rules Audit";
    public ObservableCollection<KeyValueVm> Facts { get; } = [];
    public ObservableCollection<AuditEntry> CalcAudit { get; } = [];
    public ObservableCollection<AuditEventRecord> Events { get; } = [];
    public ObservableCollection<string> Lines { get; } = [];
    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private string _integrity = "";

    public override void Load()
    {
        Facts.Clear(); Lines.Clear();
        var snap = Seasons.GetRulesSnapshot(Season!.Id);
        var r = snap.Rules;
        var presetHash = RulesPresets.IsPresetId(r.Id) ? RulesPresets.Get(r.Id).ComputeHash() : null;
        Integrity = presetHash is null
            ? "Custom ruleset — not an authentic historical format. Snapshot hash verified on load."
            : presetHash == snap.Hash ? "Locked preset: the season's rules snapshot matches the built-in preset byte-for-byte (SHA-256)." : "WARNING: snapshot hash differs from the built-in preset.";
        Facts.Add(new("Ruleset", $"{r.Name} ({r.Id}, v{r.Version})"));
        Facts.Add(new("Locked", snap.IsLocked ? "Yes (historical preset)" : "No (custom)"));
        Facts.Add(new("Snapshot SHA-256", snap.Hash));
        Facts.Add(new("Snapshot created", snap.CreatedUtc.ToLocalTime().ToString("g")));
        Facts.Add(new("Calendar", Result is { } res ? $"{res.Format.TotalRaces} races ({res.Format.RegularSeasonRaces} regular + {res.Format.PostseasonRaces} postseason)" : "–"));
        Facts.Add(new("Champion", Result?.ChampionExplanation is { Length: > 0 } ce ? ce : "Not decided yet"));
        foreach (var l in r.Explanation.Split('\n', StringSplitOptions.RemoveEmptyEntries)) Lines.Add(l);
        foreach (var a in r.Assumptions) Lines.Add("Assumption: " + a);
        foreach (var s in r.Sources) Lines.Add("Source: " + s);
        Fill();
    }

    partial void OnFilterChanged(string value) => Fill();

    private void Fill()
    {
        CalcAudit.Clear(); Events.Clear();
        foreach (var a in Result?.Audit ?? [])
            if (Filter.Length == 0 || a.Text.Contains(Filter, StringComparison.OrdinalIgnoreCase) || a.Category.Contains(Filter, StringComparison.OrdinalIgnoreCase))
                CalcAudit.Add(a);
        foreach (var e in Seasons.GetAudit(Season!.Id, 1000))
            if (Filter.Length == 0 || e.Explanation.Contains(Filter, StringComparison.OrdinalIgnoreCase) || e.Category.Contains(Filter, StringComparison.OrdinalIgnoreCase))
                Events.Add(e);
    }
}

// =====================================================================================  History / statistics
public sealed record SeasonHistoryVm(string Season, string Series, string Rules, string Progress, string Champion, string MostWins);
public sealed record DriverTotalsVm(string Driver, int Seasons, int Titles, int Wins, int Top5, int Starts, int LapsLed);

public sealed partial class HistoryViewModel(MainViewModel main) : PageViewModel(main)
{
    public override string Title => "History & Stats";
    public override bool RequiresSeason => false;
    public ObservableCollection<SeasonHistoryVm> SeasonsList { get; } = [];
    public ObservableCollection<DriverTotalsVm> Drivers { get; } = [];
    public ObservableCollection<KeyValueVm> CatalogFacts { get; } = [];
    [ObservableProperty] private string _summary = "";

    public override void Load()
    {
        SeasonsList.Clear(); Drivers.Clear(); CatalogFacts.Clear();
        var totals = new Dictionary<string, (string Name, HashSet<Guid> Seasons, int Titles, int Wins, int Top5, int Starts, int Led)>();
        var count = 0;
        foreach (var sum in Seasons.ListSeasons())
        {
            count++;
            ChampionshipResult r;
            try { r = Seasons.GetResult(sum.Season.Id); } catch { continue; }
            var roster = Seasons.GetParticipants(sum.Season.Id).ToDictionary(p => p.DriverId);
            var mostWins = r.Current.Rows.OrderByDescending(x => x.Wins).FirstOrDefault(x => x.Wins > 0);
            SeasonsList.Add(new SeasonHistoryVm(sum.Season.Name, sum.Season.Badge, sum.RulesName, $"{r.CompletedRaces}/{r.Format.TotalRaces}",
                r.ChampionId is Guid c && roster.TryGetValue(c, out var cp) ? cp.DisplayName : sum.LeaderName is { } l ? $"(leader) {l}" : "–",
                mostWins is null ? "–" : $"{mostWins.DriverName} ({mostWins.Wins})"));
            foreach (var row in r.Current.Rows)
            {
                if (!roster.TryGetValue(row.DriverId, out var p)) continue;
                var key = p.DriverKey;
                (string Name, HashSet<Guid> Seasons, int Titles, int Wins, int Top5, int Starts, int Led) t = totals.TryGetValue(key, out var x) ? x : (p.DisplayName, new HashSet<Guid>(), 0, 0, 0, 0, 0);
                if (row.Starts > 0) t.Seasons.Add(sum.Season.Id);
                t.Titles += r.ChampionId == row.DriverId ? 1 : 0;
                t.Wins += row.Wins; t.Top5 += row.Top5; t.Starts += row.Starts; t.Led += row.LapsLed;
                totals[key] = t;
            }
        }
        foreach (var t in totals.Values.Where(t => t.Starts > 0).OrderByDescending(t => t.Titles).ThenByDescending(t => t.Wins).ThenByDescending(t => t.Top5).Take(200))
            Drivers.Add(new DriverTotalsVm(t.Name, t.Seasons.Count, t.Titles, t.Wins, t.Top5, t.Starts, t.Led));
        Summary = $"{count} season(s) · {Drivers.Count} drivers with starts · {Drivers.Sum(d => d.Wins)} wins recorded";
        var st = Services.Catalog.Stats();
        CatalogFacts.Add(new("Historical catalog", $"{st.FirstYear}–{st.LastYear}, {st.SeasonsCovered} series-seasons"));
        CatalogFacts.Add(new("Race entries", st.Entries.ToString("N0")));
        CatalogFacts.Add(new("Driver–number associations", st.Associations.ToString("N0")));
        foreach (var kv in st.AssociationsBySeries.OrderBy(k => k.Key)) CatalogFacts.Add(new($"  {kv.Key}", kv.Value.ToString("N0")));
        CatalogFacts.Add(new("Drivers", st.Drivers.ToString("N0")));
        CatalogFacts.Add(new("Seed rows (confirmed)", $"{st.SeedRows} ({st.SeedVerified})"));
    }
}

// =====================================================================================  Settings
public sealed partial class SettingsViewModel(MainViewModel main) : PageViewModel(main)
{
    public override string Title => "Settings";
    public override bool RequiresSeason => false;
    public IReadOnlyList<NumberStyle> Styles { get; } = Enum.GetValues<NumberStyle>();
    public ObservableCollection<SeriesLogoInfo> Logos { get; } = [];
    public ObservableCollection<string> MissingLogos { get; } = [];
    [ObservableProperty] private string _dataFolder = "";
    [ObservableProperty] private string _defaultResultsFolder = "";
    [ObservableProperty] private bool _watchFolder;
    [ObservableProperty] private bool _reduceMotion;
    [ObservableProperty] private NumberStyle _style;
    [ObservableProperty] private bool _borrowNumberArt;
    [ObservableProperty] private string _seasonResultsFolder = "";
    [ObservableProperty] private string _version = "";
    [ObservableProperty] private string _settingsProblem = "";

    public override void Load()
    {
        var s = Services.Settings.Current;
        DataFolder = Services.Paths.Root;
        DefaultResultsFolder = s.DefaultResultsFolder ?? "";
        WatchFolder = s.WatchResultsFolder;
        ReduceMotion = s.ReduceMotion;
        _style = Services.NumberLogos.Style;
        OnPropertyChanged(nameof(Style));
        _borrowNumberArt = Services.NumberLogos.BorrowArt;
        OnPropertyChanged(nameof(BorrowNumberArt));
        SeasonResultsFolder = Season?.ResultsFolder ?? "";
        Version = $"NR2003 Season Manager {typeof(App).Assembly.GetName().Version} · .NET {Environment.Version} · data schema v{Database_Version()}";
        SettingsProblem = Services.Settings.LoadProblem ?? "";
        Logos.Clear();
        foreach (var l in Main.Logos.Logos) Logos.Add(l);
        MissingLogos.Clear();
        foreach (var m in Main.Logos.MissingNotes) MissingLogos.Add(m);
    }

    private static int Database_Version() => NR2003.SeasonManager.Infrastructure.Persistence.Database.EmbeddedMigrations().Max(m => m.Version);

    partial void OnStyleChanged(NumberStyle value)
    {
        Services.NumberLogos.Style = value;
        Services.Settings.Update(s => s.NumberStyle = value.ToString());
    }

    partial void OnBorrowNumberArtChanged(bool value)
    {
        Services.NumberLogos.BorrowArt = value;
        Services.Settings.Update(s => s.BorrowNumberArt = value);
    }

    [RelayCommand]
    private void Save()
    {
        Services.Settings.Update(s =>
        {
            s.DefaultResultsFolder = string.IsNullOrWhiteSpace(DefaultResultsFolder) ? null : DefaultResultsFolder.Trim();
            s.WatchResultsFolder = WatchFolder;
            s.ReduceMotion = ReduceMotion;
        });
        if (Season is { } season && (season.ResultsFolder ?? "") != SeasonResultsFolder.Trim())
            Try(() => Seasons.RenameSeason(season.Id, season.Name, season.DisplaySeriesName, string.IsNullOrWhiteSpace(SeasonResultsFolder) ? null : SeasonResultsFolder.Trim()));
        Main.RestartWatcher();
        Status = "Settings saved.";
    }

    [RelayCommand] private void BrowseDefault() { if (Main.Dialogs.PickFolder("Default NR2003 export folder", DefaultResultsFolder) is { } f) DefaultResultsFolder = f; }
    [RelayCommand] private void BrowseSeason() { if (Main.Dialogs.PickFolder("This season's NR2003 export folder", SeasonResultsFolder) is { } f) SeasonResultsFolder = f; }
    [RelayCommand] private void OpenDataFolder() => Try(() => Process.Start(new ProcessStartInfo(Services.Paths.Root) { UseShellExecute = true }));
    [RelayCommand] private void OpenLogoFolder() => Try(() => Process.Start(new ProcessStartInfo(Main.Logos.Folder) { UseShellExecute = true }));

    [RelayCommand]
    private void ClearArtCache() => Try(() => Status = $"Removed {Services.NumberLogos.ClearGeneratedCache()} cached PNGs; they are regenerated on demand.");

    [RelayCommand]
    private void BackupDatabase()
    {
        var path = Main.Dialogs.SaveFile("Back up the season database", "SQLite database (*.db)|*.db", $"seasonmanager-backup-{DateTime.Now:yyyyMMdd-HHmm}.db");
        if (path is null) return;
        Try(() =>
        {
            using var c = Services.Database.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "VACUUM INTO $p";
            cmd.Parameters.AddWithValue("$p", path);
            cmd.ExecuteNonQuery();
        }, $"Backup written to {path}.");
    }

    [RelayCommand]
    private void SeedDemos()
    {
        if (Try(() => Services.Demo.SeedStandardDemos(), "Demo seasons created (SYNTHETIC results).")) Main.RefreshSeasonList();
    }
}
