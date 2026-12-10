using LabelBridge.Core;
using ZXing;
using ZXing.Common;

namespace LabelBridge.Tests;

public class Code128Tests
{
    [Fact]
    public void Every_symbol_pattern_is_11_modules_wide_and_stop_is_13()
    {
        for (var v = 0; v <= 105; v++)
            Assert.Equal(11, Code128.PatternFor(v).Sum(c => c - '0'));
        Assert.Equal(13, Code128.PatternFor(106).Sum(c => c - '0'));
    }

    [Fact]
    public void Every_pattern_is_unique()
    {
        var all = Enumerable.Range(0, 107).Select(Code128.PatternFor).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
    }

    [Fact]
    public void Checksum_matches_the_worked_example()
    {
        // "PJJ123C": Start B(104) + P(48)*1 + J(42)*2 + J(42)*3 + 1(17)*4 + 2(18)*5 + 3(19)*6 + C(35)*7 = 104+48+84+126+68+90+114+245 = 879; 879 % 103 = 55
        var values = Code128.EncodeValues("PJJ123C");
        Assert.Equal(104, values[0]);
        Assert.Equal(55, values[^2]);
        Assert.Equal(106, values[^1]);
    }

    [Fact]
    public void Long_digit_runs_use_code_set_C()
    {
        var values = Code128.EncodeValues("1234567890");
        Assert.Equal(105, values[0]);              // Start C
        Assert.Equal(new[] { 12, 34, 56, 78, 90 }, values[1..6]);
    }

    [Fact]
    public void Odd_digit_runs_start_in_B_then_switch_to_C()
    {
        var values = Code128.EncodeValues("12345");
        Assert.Equal(new[] { 104, 17, 99, 23, 45 }, values[..5]);
    }

    [Fact]
    public void Non_printable_characters_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => Code128.Encode("badé"));
        Assert.Throws<ArgumentException>(() => Code128.Encode(""));
    }

    // Independent check: decode what we draw with a third-party reader.
    [Theory]
    [InlineData("LB-2026-0001")]
    [InlineData("ABC123xyz")]
    [InlineData("1234567890")]
    [InlineData("A12345678B")]
    [InlineData("Hello, World!")]
    public void A_third_party_reader_decodes_what_we_render(string data)
    {
        var label = new LabelDefinition
        {
            Size = LabelSize.ThreeByOne,
            Elements = { new LabelElement { Type = "barcode", X = 40, Y = 40, Data = "{v}", HeightDots = 90, ModuleWidthDots = 2, HumanReadable = false } }
        };
        var raster = LabelRasterizer.Render(label, new Dictionary<string, string> { ["v"] = data });

        var gray = new byte[raster.Width * raster.Height];
        for (var y = 0; y < raster.Height; y++)
            for (var x = 0; x < raster.Width; x++)
                gray[y * raster.Width + x] = raster.GetPixel(x, y) ? (byte)0 : (byte)255;

        var reader = new BarcodeReaderGeneric
        {
            AutoRotate = false,
            Options = new DecodingOptions { PossibleFormats = new[] { BarcodeFormat.CODE_128 }, TryHarder = true }
        };
        var source = new RGBLuminanceSource(gray, raster.Width, raster.Height, RGBLuminanceSource.BitmapFormat.Gray8);
        var result = reader.Decode(source);

        Assert.NotNull(result);
        Assert.Equal(data, result.Text);
    }
}
