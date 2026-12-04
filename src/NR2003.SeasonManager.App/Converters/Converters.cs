using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using NR2003.SeasonManager.App.Services;
using NR2003.SeasonManager.Core.Calculation;

namespace NR2003.SeasonManager.App.Converters;

public sealed class BoolToVisibility : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object? value, Type t, object? p, CultureInfo c)
    {
        var b = value switch { bool x => x, int i => i != 0, string s => s.Length > 0, null => false, _ => true };
        return b ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => value is Visibility v && (v == Visibility.Visible) ^ Invert;
}

public sealed class InverseBool : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value is not true;
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => value is not true;
}

public sealed class PathToImage : IValueConverter
{
    public object? Convert(object? value, Type t, object? p, CultureInfo c)
    {
        try { return value is string s && s.Length > 0 ? ImageLoader.FromFile(s) : null; }
        catch { return null; }
    }
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

public sealed class ChaseStatusBrush : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c)
    {
        var key = value switch
        {
            ChaseStatus.Champion or ChaseStatus.LockedByWin or ChaseStatus.Qualified or ChaseStatus.ProjectedIn or ChaseStatus.AdvancingOnPoints or ChaseStatus.Finalist => "Green",
            ChaseStatus.OnTheBubble or ChaseStatus.Active => "Accent",
            ChaseStatus.BelowCutline or ChaseStatus.ProjectedOut => "Amber",
            ChaseStatus.Eliminated or ChaseStatus.NotQualified or ChaseStatus.NotEligible => "Red",
            _ => "TextSecondary",
        };
        return Application.Current.TryFindResource(key) as Brush ?? Brushes.White;
    }
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>Green for positive, red for negative, secondary for zero.</summary>
public sealed class SignBrush : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c)
    {
        var n = value switch { int i => i, double d => d, _ => 0 };
        var key = n > 0 ? "Green" : n < 0 ? "Red" : "TextSecondary";
        return Application.Current.TryFindResource(key) as Brush ?? Brushes.White;
    }
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

public sealed class RankChangeText : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value is int n ? n > 0 ? $"▲{n}" : n < 0 ? $"▼{-n}" : "–" : "";
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

public sealed class GapText : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value is int n ? n == 0 ? "—" : $"-{n}" : "";
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>Series-logo file name (from manifest.json) → image, via the folder beside the exe or the embedded copy.</summary>
public sealed class LogoFileToImage : IValueConverter
{
    private static readonly Lazy<Services.SeriesLogoProvider> Provider = new(() => new Services.SeriesLogoProvider());
    public object? Convert(object? value, Type t, object? p, CultureInfo c)
    {
        try { return value is string s && s.Length > 0 ? Provider.Value.Load(s) : null; }
        catch { return null; }
    }
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}
