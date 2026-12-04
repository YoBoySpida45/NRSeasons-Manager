#pragma warning disable CS0618 // SKPath mutators are obsolete in SkiaSharp 4 but fully functional
using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace NR2003.SeasonManager.Infrastructure.Imaging;

public enum NumberStyle
{
    /// <summary>Upright block numerals, white fill, team-accent outline, dark keyline.</summary>
    Classic,
    /// <summary>Italic "speed" numerals with an accent drop and white keyline.</summary>
    Speed,
    /// <summary>Hollow accent outline numerals.</summary>
    Outline,
}

public sealed record NumberArtSpec(string CarNumber, NumberStyle Style, SKColor Accent, SKColor Fill, int Width = 256, int Height = 160);

/// <summary>
/// Deterministic generator of ORIGINAL car-number artwork. Digits are drawn from this project's own
/// centre-line glyph design (no fonts, no third-party number art), stroked into chunky racing numerals and
/// rendered anti-aliased onto a fully transparent RGBA canvas.
/// </summary>
public static class NumberLogoRenderer
{
    // Centre-line polylines for each digit in a 50 x 90 box (y down). Original design.
    private static readonly Dictionary<char, float[][]> Glyphs = new()
    {
        ['0'] = [[0, 0, 56, 0, 56, 92, 0, 92, 0, 0]],
        ['1'] = [[14, 16, 34, 0, 34, 92]],
        ['2'] = [[0, 0, 56, 0, 56, 46, 0, 46, 0, 92, 58, 92]],
        ['3'] = [[0, 0, 56, 0, 56, 92, 0, 92], [16, 46, 56, 46]],
        ['4'] = [[2, 0, 0, 56, 58, 56], [44, 24, 44, 92]],
        ['5'] = [[56, 0, 0, 0, 0, 46, 56, 46, 56, 92, 0, 92]],
        ['6'] = [[56, 0, 0, 0, 0, 92, 56, 92, 56, 46, 0, 46]],
        ['7'] = [[0, 0, 56, 0, 24, 92]],
        ['8'] = [[0, 0, 56, 0, 56, 92, 0, 92, 0, 0], [0, 46, 56, 46]],
        ['9'] = [[56, 46, 0, 46, 0, 0, 56, 0, 56, 92, 0, 92]],
    };

    private const float GlyphW = 56, GlyphH = 92, Gap = 30, StrokeWidth = 15;
    private const float Keyline = 16, AccentLine = 10;

    public static bool IsRenderable(string carNumber) =>
        !string.IsNullOrEmpty(carNumber) && carNumber.Length <= 3 && carNumber.All(char.IsDigit);

    /// <summary>Builds the filled outline of the numerals (in glyph units, origin top-left of first digit).</summary>
    public static SKPath BuildNumberPath(string carNumber, bool italic)
    {
        var path = new SKPath { FillType = SKPathFillType.Winding };
        using var stroke = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = StrokeWidth,
            StrokeJoin = SKStrokeJoin.Miter,
            StrokeMiter = 4,
            StrokeCap = SKStrokeCap.Square,
            IsAntialias = true,
        };
        var x = 0f;
        foreach (var ch in carNumber)
        {
            if (!Glyphs.TryGetValue(ch, out var lines)) { x += GlyphW + Gap; continue; }
            foreach (var line in lines)
            {
                using var center = new SKPath();
                center.MoveTo(x + line[0], line[1]);
                for (var i = 2; i < line.Length; i += 2) center.LineTo(x + line[i], line[i + 1]);
                using var filled = stroke.GetFillPath(center);
                if (filled is not null) path.AddPath(filled);
            }
            x += GlyphW + Gap;
        }
        var simplified = path.Simplify();
        var result = simplified ?? path;
        if (!ReferenceEquals(result, path)) path.Dispose();
        if (italic) result.Transform(SKMatrix.CreateSkew(-0.22f, 0));
        return result;
    }

    public static byte[] RenderPng(NumberArtSpec spec)
    {
        using var bitmap = Render(spec);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public static SKBitmap Render(NumberArtSpec spec)
    {
        var info = new SKImageInfo(spec.Width, spec.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var bitmap = new SKBitmap(info);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);

        var number = IsRenderable(spec.CarNumber) ? spec.CarNumber : "?";
        if (number == "?")
        {
            DrawFallbackGlyph(canvas, spec);
            canvas.Flush();
            return bitmap;
        }

        using var path = BuildNumberPath(number, italic: spec.Style == NumberStyle.Speed);
        var bounds = path.TightBounds;
        // Consistent visible height: numerals (with outlines) fill ~72% of the canvas; wide numbers shrink to fit.
        var pad = Keyline / 2 + 4;
        var targetH = spec.Height * 0.72f;
        var scale = targetH / (bounds.Height + pad * 2);
        var maxW = spec.Width * 0.92f;
        if ((bounds.Width + pad * 2) * scale > maxW) scale = maxW / (bounds.Width + pad * 2);
        canvas.Translate(spec.Width / 2f, spec.Height / 2f);
        canvas.Scale(scale);
        canvas.Translate(-bounds.MidX, -bounds.MidY);

        var dark = new SKColor(6, 20, 44);
        switch (spec.Style)
        {
            case NumberStyle.Classic:
                Stroke(canvas, path, dark, Keyline);
                Stroke(canvas, path, spec.Accent, AccentLine);
                Fill(canvas, path, spec.Fill);
                break;
            case NumberStyle.Speed:
                canvas.Save();
                canvas.Translate(6, 5);
                Stroke(canvas, path, dark.WithAlpha(170), Keyline * 0.8f);
                Fill(canvas, path, dark.WithAlpha(170));
                canvas.Restore();
                Stroke(canvas, path, spec.Fill, AccentLine);
                Fill(canvas, path, spec.Accent);
                break;
            case NumberStyle.Outline:
                Stroke(canvas, path, dark, Keyline);
                Stroke(canvas, path, spec.Accent, AccentLine);
                using (var hole = new SKPaint { BlendMode = SKBlendMode.Clear, IsAntialias = true, Style = SKPaintStyle.Fill })
                    canvas.DrawPath(path, hole);
                Stroke(canvas, path, spec.Fill.WithAlpha(230), 2.5f);
                break;
        }
        canvas.Flush();
        return bitmap;
    }

    private static void Stroke(SKCanvas c, SKPath p, SKColor color, float width)
    {
        using var paint = new SKPaint { Color = color, Style = SKPaintStyle.Stroke, StrokeWidth = width, StrokeJoin = SKStrokeJoin.Round, IsAntialias = true };
        c.DrawPath(p, paint);
    }

    private static void Fill(SKCanvas c, SKPath p, SKColor color)
    {
        using var paint = new SKPaint { Color = color, Style = SKPaintStyle.Fill, IsAntialias = true };
        c.DrawPath(p, paint);
    }

    private static void DrawFallbackGlyph(SKCanvas canvas, NumberArtSpec spec)
    {
        // A neutral rounded tile used when the number cannot be resolved.
        var r = new SKRoundRect(new SKRect(spec.Width * 0.2f, spec.Height * 0.15f, spec.Width * 0.8f, spec.Height * 0.85f), 18);
        using var fill = new SKPaint { Color = new SKColor(16, 41, 79, 220), IsAntialias = true };
        using var stroke = new SKPaint { Color = spec.Accent, Style = SKPaintStyle.Stroke, StrokeWidth = 5, IsAntialias = true };
        canvas.DrawRoundRect(r, fill);
        canvas.DrawRoundRect(r, stroke);
        using var q = new SKPath();
        q.MoveTo(spec.Width * 0.42f, spec.Height * 0.38f);
        q.LineTo(spec.Width * 0.58f, spec.Height * 0.38f);
        q.LineTo(spec.Width * 0.58f, spec.Height * 0.52f);
        q.LineTo(spec.Width * 0.50f, spec.Height * 0.52f);
        q.LineTo(spec.Width * 0.50f, spec.Height * 0.60f);
        Stroke(canvas, q, SKColors.White, 9);
        using var dot = new SKPaint { Color = SKColors.White, IsAntialias = true };
        canvas.DrawCircle(spec.Width * 0.50f, spec.Height * 0.71f, 5.5f, dot);
    }

    // ------------------------------------------------------------------ team-like accents (own palette)

    private static readonly SKColor[] Palette =
    [
        new(0x42, 0xC8, 0xFA), new(0xFF, 0xB7, 0x5A), new(0x26, 0xD6, 0xA0), new(0xFF, 0x5E, 0x6C),
        new(0xB4, 0x8C, 0xFF), new(0xFF, 0xD5, 0x4F), new(0x4F, 0x8B, 0xFF), new(0xFF, 0x7A, 0x3D),
        new(0x2E, 0xE6, 0xD6), new(0xE6, 0x5C, 0xC8), new(0x9C, 0xE6, 0x4F), new(0xF2, 0xF2, 0xF2),
    ];

    /// <summary>Stable accent colour derived from a team (or driver) name — an original palette, not team liveries.</summary>
    public static SKColor AccentFor(string? teamOrDriver)
    {
        if (string.IsNullOrWhiteSpace(teamOrDriver)) return Palette[0];
        var h = SHA256.HashData(Encoding.UTF8.GetBytes(teamOrDriver.Trim().ToLowerInvariant()));
        return Palette[h[0] % Palette.Length];
    }

    public static string ToHex(SKColor c) => $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}";
}
