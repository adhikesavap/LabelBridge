using SkiaSharp;

namespace LabelBridge.Core;

/// <summary>
/// Settings for the rasterizer.
/// <para>
/// Thermal heads print a dot fully black or not at all. Text is drawn at <see cref="Supersample"/> times the
/// printer resolution, then each printer dot becomes black when at least <see cref="CoverageThreshold"/> of its
/// area is inked. A low threshold keeps thin strokes (one dot wide) instead of letting a driver or browser
/// decide to drop them.
/// </para>
/// </summary>
public sealed record RasterOptions(int Supersample = 4, double CoverageThreshold = 0.25)
{
    public static RasterOptions Default => new();
}

public static class LabelRasterizer
{
    public static Raster1Bit Render(
        LabelDefinition label,
        IReadOnlyDictionary<string, string>? fields = null,
        RasterOptions? options = null)
    {
        options ??= RasterOptions.Default;
        if (options.Supersample is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(options), "Supersample must be 1-8.");
        if (options.CoverageThreshold is <= 0 or > 1) throw new ArgumentOutOfRangeException(nameof(options), "CoverageThreshold must be in (0, 1].");

        var w = label.Size.WidthDots;
        var h = label.Size.HeightDots;
        var dpi = label.Size.Dpi;
        var raster = new Raster1Bit(w, h);

        var texts = new List<(string text, float x, float y, LabelElement style, bool centerOn, float centerWidth)>();
        var bars = new List<(int x, int y, bool[] modules, int mw, int height)>();

        foreach (var e in label.Elements)
        {
            switch (e.Type.ToLowerInvariant())
            {
                case "text":
                    texts.Add((LabelDefinition.Fill(e.Text ?? "", fields), e.X, e.Y, e, false, 0));
                    break;
                case "barcode":
                    var data = LabelDefinition.Fill(e.Data ?? "", fields);
                    var modules = Code128.Encode(data);
                    if (e.ModuleWidthDots < 1) throw new ArgumentException("ModuleWidthDots must be at least 1.");
                    var width = modules.Length * e.ModuleWidthDots;
                    if (e.X + width > w)
                        throw new InvalidOperationException($"Barcode '{data}' needs {width} dots but only {w - e.X} remain on the label.");
                    bars.Add((e.X, e.Y, modules, e.ModuleWidthDots, e.HeightDots));
                    if (e.HumanReadable)
                    {
                        var caption = e with { FontSizePt = Math.Min(e.FontSizePt, 7) };
                        texts.Add((data, e.X, e.Y + e.HeightDots + 2, caption, true, width));
                    }
                    break;
                default:
                    throw new ArgumentException($"Unknown element type '{e.Type}'.");
            }
        }

        DrawTextLayer(raster, texts, dpi, options);

        // Barcodes are drawn directly in printer dots: bars are exact whole-dot rectangles, never resampled.
        foreach (var (x, y, modules, mw, height) in bars)
        {
            for (var m = 0; m < modules.Length; m++)
                if (modules[m]) raster.FillRect(x + m * mw, y, mw, height);
        }
        return raster;
    }

    private static void DrawTextLayer(
        Raster1Bit raster,
        List<(string text, float x, float y, LabelElement style, bool centerOn, float centerWidth)> texts,
        int dpi,
        RasterOptions options)
    {
        if (texts.Count == 0) return;
        var ss = options.Supersample;
        var info = new SKImageInfo(raster.Width * ss, raster.Height * ss, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(info);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            foreach (var (text, x, y, style, centerOn, centerWidth) in texts)
            {
                var typeface = SKTypeface.FromFamilyName(style.FontFamily, style.Bold ? SKFontStyle.Bold : SKFontStyle.Normal)
                               ?? SKTypeface.Default;
                using var font = new SKFont(typeface, (float)(style.FontSizePt * dpi / 72.0 * ss))
                {
                    Edging = SKFontEdging.Antialias,
                    Subpixel = false
                };
                var textWidth = font.MeasureText(text);
                var left = centerOn ? x * ss + (centerWidth * ss - textWidth) / 2f : x * ss;
                var baseline = y * ss - font.Metrics.Ascent;
                canvas.DrawText(text, left, baseline, SKTextAlign.Left, font, paint);
            }
        }

        var pixels = bitmap.Bytes; // RGBA, 4 bytes per pixel
        var rowBytes = info.Width * 4;
        var area = ss * ss;
        for (var y = 0; y < raster.Height; y++)
        {
            for (var x = 0; x < raster.Width; x++)
            {
                var ink = 0.0;
                for (var sy = 0; sy < ss; sy++)
                {
                    var rowStart = (y * ss + sy) * rowBytes + x * ss * 4;
                    for (var sx = 0; sx < ss; sx++)
                        ink += 1.0 - pixels[rowStart + sx * 4] / 255.0;
                }
                if (ink / area >= options.CoverageThreshold) raster.SetPixel(x, y, true);
            }
        }
    }
}
