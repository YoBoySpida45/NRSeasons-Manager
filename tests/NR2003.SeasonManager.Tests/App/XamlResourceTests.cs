using System.Text.RegularExpressions;

namespace NR2003.SeasonManager.Tests.App;

/// <summary>
/// The WPF app can only run on Windows, so these static checks catch resource-key mistakes (which crash WPF at
/// runtime) on any build machine: missing keys, the same key defined twice with different types, and
/// StaticResource references to keys defined later in the same dictionary.
/// </summary>
public sealed class XamlResourceTests
{
    private static readonly string AppDir = FindAppDir();

    private static string FindAppDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "NR2003.SeasonManager.App"))) dir = dir.Parent;
        return dir is null ? "" : Path.Combine(dir.FullName, "src", "NR2003.SeasonManager.App");
    }

    private static IEnumerable<(string File, string Text)> Xaml() =>
        Directory.EnumerateFiles(AppDir, "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Select(f => (Path.GetRelativePath(AppDir, f), File.ReadAllText(f)));

    private static readonly Regex KeyDef = new(@"<([\w:]+)[^>]*?\sx:Key=""([^""{]+)""", RegexOptions.Compiled);
    private static readonly Regex KeyUse = new(@"\{(?:StaticResource|DynamicResource) ([^}{ ]+)\}", RegexOptions.Compiled);

    [Fact]
    public void AppSourcesFound() => Assert.True(Directory.Exists(AppDir), "App project folder not found from test output");

    [Fact]
    public void EveryResourceKeyIsDefined()
    {
        var defined = Xaml().SelectMany(x => KeyDef.Matches(x.Text).Select(m => m.Groups[2].Value)).ToHashSet();
        var missing = Xaml().SelectMany(x => KeyUse.Matches(x.Text).Select(m => (x.File, Key: m.Groups[1].Value)))
            .Where(u => !defined.Contains(u.Key)).Select(u => $"{u.File}: {u.Key}").Distinct().ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void NoKeyIsDefinedTwiceWithDifferentTypes()
    {
        var clashes = Xaml().SelectMany(x => KeyDef.Matches(x.Text).Select(m => (Key: m.Groups[2].Value, Type: m.Groups[1].Value, x.File)))
            .GroupBy(d => d.Key).Where(g => g.Select(d => d.Type).Distinct().Count() > 1)
            .Select(g => $"{g.Key}: {string.Join(", ", g.Select(d => $"{d.Type} in {d.File}"))}").ToList();
        Assert.Empty(clashes);
    }

    [Fact]
    public void NoForwardStaticResourceReferencesWithinADictionary()
    {
        var problems = new List<string>();
        foreach (var (file, text) in Xaml())
        {
            var keys = KeyDef.Matches(text).GroupBy(m => m.Groups[2].Value).ToDictionary(g => g.Key, g => g.First().Index);
            foreach (Match u in Regex.Matches(text, @"\{StaticResource ([^}{ ]+)\}"))
                if (keys.TryGetValue(u.Groups[1].Value, out var at) && at > u.Index)
                    problems.Add($"{file}: {u.Groups[1].Value} used before it is defined");
        }
        Assert.Empty(problems);
    }

    [Fact]
    public void StyleAttributeIsNotSetTwice()
    {
        // <Border Style="{...}"><Border.Style>... throws "property has already been set" at XAML compile/load time.
        var problems = Xaml().SelectMany(x => Regex.Matches(x.Text, @"<(\w+)[^>]*\sStyle=""[^""]*""[^>]*>\s*<\1\.Style>").Select(m => $"{x.File}: {m.Groups[1].Value}")).ToList();
        Assert.Empty(problems);
    }

    [Fact]
    public void DisplayOnlyBindingsOnTwoWayDefaultPropertiesAreOneWay()
    {
        // ProgressBar.Value and Run.Text bind TwoWay by default; against a get-only VM property that throws at runtime.
        var problems = Xaml().SelectMany(x => Regex.Matches(x.Text, @"<(ProgressBar|Run)\b[^>]*(?:Value|Text)=""\{Binding [^}]*\}""[^>]*>")
                .Where(m => !m.Value.Contains("Mode=OneWay")).Select(m => $"{x.File}: {m.Value}")).ToList();
        Assert.Empty(problems);
    }
}
