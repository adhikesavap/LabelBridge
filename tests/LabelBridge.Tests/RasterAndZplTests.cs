using System.Text;
using LabelBridge.Core;

namespace LabelBridge.Tests;

public class RasterAndZplTests
{
    private static LabelDefinition Sample(string text = "{title}") => new()
    {
        Size = LabelSize.ThreeByOne,
        Elements =
        {
            new LabelElement { Type = "text", X = 10, Y = 8, Text = text, FontSizePt = 9 },
            new LabelElement { Type = "barcode", X = 10, Y = 70, Data = "{id}", HeightDots = 80, ModuleWidthDots = 2 }
        }
    };

    private static readonly Dictionary<string, string> Fields = new() { ["title"] = "WIDGET A", ["id"] = "LB10042" };

    [Theory]
    [InlineData(3.0, 1.0, 609, 203)]
    [InlineData(2.5, 1.5, 508, 305)]
    [InlineData(2.25, 1.25, 457, 254)]
    public void Label_sizes_convert_to_exact_dots(double w, double h, int dotsW, int dotsH)
    {
        var size = new LabelSize(w, h);
        Assert.Equal(dotsW, size.WidthDots);
        Assert.Equal(dotsH, size.HeightDots);
    }

    [Fact]
    public void Render_produces_the_exact_printer_geometry()
    {
        var r = LabelRasterizer.Render(Sample(), Fields);
        Assert.Equal(609, r.Width);
        Assert.Equal(203, r.Height);
        Assert.True(r.BlackCount() > 0);
    }

    [Fact]
    public void Render_is_deterministic()
    {
        var a = LabelRasterizer.Render(Sample(), Fields);
        var b = LabelRasterizer.Render(Sample(), Fields);
        Assert.Equal(a.Sha256Hex(), b.Sha256Hex());
    }

    [Fact]
    public void Different_data_gives_a_different_raster()
    {
        var a = LabelRasterizer.Render(Sample(), Fields);
        var b = LabelRasterizer.Render(Sample(), new Dictionary<string, string> { ["title"] = "WIDGET B", ["id"] = "LB10043" });
        Assert.NotEqual(a.Sha256Hex(), b.Sha256Hex());
    }

    [Fact]
    public void A_missing_field_fails_instead_of_printing_a_blank()
    {
        var ex = Assert.Throws<ArgumentException>(() => LabelRasterizer.Render(Sample(), new Dictionary<string, string> { ["title"] = "x" }));
        Assert.Contains("id", ex.Message);
    }

    [Fact]
    public void A_low_coverage_threshold_keeps_thin_strokes_a_high_one_loses()
    {
        var thin = new LabelDefinition
        {
            Size = LabelSize.ThreeByOne,
            Elements = { new LabelElement { Type = "text", X = 10, Y = 10, Text = "Illinois 117803 lilt", FontSizePt = 6 } }
        };
        var keep = LabelRasterizer.Render(thin, null, new RasterOptions(4, 0.25)).BlackCount();
        var lose = LabelRasterizer.Render(thin, null, new RasterOptions(4, 0.75)).BlackCount();
        Assert.True(keep > lose, $"threshold 0.25 kept {keep} dots, threshold 0.75 kept {lose}");
    }

    [Fact]
    public void Barcode_bars_are_exact_whole_dot_rectangles()
    {
        var label = new LabelDefinition
        {
            Size = LabelSize.ThreeByOne,
            Elements = { new LabelElement { Type = "barcode", X = 20, Y = 30, Data = "AB", HeightDots = 50, ModuleWidthDots = 3, HumanReadable = false } }
        };
        var r = LabelRasterizer.Render(label);
        var modules = Code128.Encode("AB");
        for (var m = 0; m < modules.Length; m++)
            for (var dx = 0; dx < 3; dx++)
            {
                Assert.Equal(modules[m], r.GetPixel(20 + m * 3 + dx, 30));
                Assert.Equal(modules[m], r.GetPixel(20 + m * 3 + dx, 79));
            }
        Assert.False(r.GetPixel(20, 80)); // just below the bars
    }

    [Fact]
    public void A_barcode_that_does_not_fit_is_an_error()
    {
        var label = new LabelDefinition
        {
            Size = LabelSize.ThreeByOne,
            Elements = { new LabelElement { Type = "barcode", X = 500, Y = 10, Data = "TOO-LONG-FOR-THIS-SPACE", ModuleWidthDots = 2 } }
        };
        Assert.Throws<InvalidOperationException>(() => LabelRasterizer.Render(label));
    }

    [Fact]
    public void Label_definitions_round_trip_through_json()
    {
        var json = Sample().ToJson();
        var back = LabelDefinition.FromJson(json);
        Assert.Equal(Sample().Elements.Count, back.Elements.Count);
        Assert.Equal(609, back.Size.WidthDots);
    }

    [Fact]
    public void Png_preview_is_a_valid_png()
    {
        var png = LabelRasterizer.Render(Sample(), Fields).ToPng();
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
    }

    [Theory]
    [InlineData(ZplCompression.None)]
    [InlineData(ZplCompression.Rle)]
    public void Zpl_graphic_decodes_back_to_the_same_raster(ZplCompression mode)
    {
        var raster = LabelRasterizer.Render(Sample(), Fields);
        var zpl = ZplEncoder.Encode(raster, 2, mode);

        Assert.StartsWith("^XA", zpl);
        Assert.Contains("^PW609", zpl);
        Assert.Contains("^LL203", zpl);
        Assert.Contains("^PQ2", zpl);
        Assert.Contains($"^GFA,{raster.Stride * raster.Height},{raster.Stride * raster.Height},{raster.Stride},", zpl);

        var decoded = DecodeGfa(zpl, raster.Stride, raster.Height);
        Assert.Equal(raster.Data, decoded);
    }

    [Fact]
    public void Rle_is_smaller_than_plain_hex_for_a_typical_label()
    {
        var raster = LabelRasterizer.Render(Sample(), Fields);
        Assert.True(ZplEncoder.Encode(raster, 1, ZplCompression.Rle).Length < ZplEncoder.Encode(raster, 1, ZplCompression.None).Length);
    }

    [Fact]
    public void Blank_and_solid_rows_compress_to_single_symbols()
    {
        var r = new Raster1Bit(64, 3);
        r.FillRect(0, 1, 64, 1);
        var field = ZplEncoder.Encode(r, 1, ZplCompression.Rle).Split("^GFA,")[1].Split('\n')[0];
        Assert.Equal(",!,", field.Split(',', 4)[3]); // blank row, solid row, blank row
        Assert.Equal(r.Data, DecodeGfa(ZplEncoder.Encode(r), r.Stride, r.Height));
    }

    /// <summary>Reference decoder for ^GFA data, written from the ZPL compression rules.</summary>
    private static byte[] DecodeGfa(string zpl, int stride, int height)
    {
        var field = zpl.Split("^GFA,")[1].Split('\n')[0];
        var data = field.Split(',', 4)[3]; // total,total,stride,<data>
        var rowChars = stride * 2;
        var rows = new List<string>();
        var current = new StringBuilder();
        var count = 0;
        foreach (var c in data)
        {
            if (c == ':') { rows.Add(rows[^1]); continue; }
            if (c is ',' or '!')
            {
                current.Append(c == ',' ? '0' : 'F', rowChars - current.Length);
                rows.Add(current.ToString()); current.Clear(); count = 0; continue;
            }
            if (c is >= 'G' and <= 'Y') { count += c - 'G' + 1; continue; }
            if (c is >= 'g' and <= 'z') { count += (c - 'g' + 1) * 20; continue; }
            current.Append(c, Math.Max(count, 1)); count = 0;
            if (current.Length == rowChars) { rows.Add(current.ToString()); current.Clear(); }
        }
        Assert.Equal(height, rows.Count);
        return Convert.FromHexString(string.Concat(rows));
    }
}
