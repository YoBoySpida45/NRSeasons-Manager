using System.Globalization;
using System.Text;

namespace NR2003.SeasonManager.Core.Domain;

/// <summary>
/// Name normalization used ONLY for matching. Display names are always kept exactly as authored
/// (accents, punctuation, "Jr."), so "Daniel Suárez" is still shown with its accent.
/// </summary>
public static class DriverNames
{
    private static readonly string[] DecorationSuffixes = ["(r)", "(i)", "(rookie)", "*", "#"];

    public static string Normalize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var s = name.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(ch);
        }
        s = sb.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant().Replace(' ', ' ');
        foreach (var d in DecorationSuffixes) s = s.Replace(d, " ", StringComparison.Ordinal);
        // punctuation -> space (keeps hyphenated surnames as separate tokens consistently)
        sb.Clear();
        foreach (var ch in s) sb.Append(char.IsLetterOrDigit(ch) ? ch : (ch == '\'' || ch == '’' ? '\0' : ' '));
        var tokens = sb.ToString().Replace("\0", "", StringComparison.Ordinal).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();

        // "A. J." / "A J" -> "aj"
        var merged = new List<string>();
        var lastWasInitial = false;
        foreach (var t in tokens)
        {
            var isInitial = t.Length == 1 && char.IsLetter(t[0]);
            if (isInitial && lastWasInitial) merged[^1] += t;
            else merged.Add(t);
            lastWasInitial = isInitial;
        }
        // "Last, First" style export: "earnhardt jr dale" is not reordered (ambiguous); suffix handled below.
        return string.Join(' ', merged);
    }

    /// <summary>Filesystem-safe slug, e.g. "Dale Earnhardt Jr." -> "dale-earnhardt-jr".</summary>
    public static string Slug(string? name)
    {
        var n = Normalize(name);
        return n.Length == 0 ? "unknown" : n.Replace(' ', '-');
    }

    /// <summary>Normalizes a car number for comparison while keeping leading zeros significant.</summary>
    public static string CarNumber(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = raw.Trim().TrimStart('#').Trim();
        var digits = new string(s.Where(char.IsDigit).ToArray());
        // keep pure digit strings exactly ("00", "07"); otherwise keep alphanumerics (e.g. "1x" in custom leagues)
        return digits.Length == s.Length ? digits : new string(s.Where(char.IsLetterOrDigit).ToArray());
    }

    public static int Distance(string a, string b)
    {
        if (a == b) return 0;
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    /// <summary>Similarity 0..1 on normalized names.</summary>
    public static double Similarity(string a, string b)
    {
        a = Normalize(a); b = Normalize(b);
        if (a.Length == 0 || b.Length == 0) return 0;
        return 1.0 - (double)Distance(a, b) / Math.Max(a.Length, b.Length);
    }
}
