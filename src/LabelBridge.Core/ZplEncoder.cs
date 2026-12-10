using System.Text;

namespace LabelBridge.Core;

public enum ZplCompression
{
    /// <summary>Plain ASCII hex.</summary>
    None,
    /// <summary>Zebra run-length compression (',' '!' ':' and G-Y / g-z repeat counts). Much smaller for sparse labels.</summary>
    Rle
}

/// <summary>Turns a 1-bit raster into a ZPL II program that prints it 1:1 using a ^GFA graphic field.</summary>
public static class ZplEncoder
{
    public static string Encode(Raster1Bit raster, int copies = 1, ZplCompression compression = ZplCompression.Rle)
    {
        if (copies < 1) throw new ArgumentOutOfRangeException(nameof(copies));
        var total = raster.Stride * raster.Height;
        var sb = new StringBuilder();
        sb.Append("^XA\n");
        sb.Append("^PW").Append(raster.Width).Append('\n');
        sb.Append("^LL").Append(raster.Height).Append('\n');
        sb.Append("^PQ").Append(copies).Append('\n');
        sb.Append("^FO0,0\n");
        sb.Append("^GFA,").Append(total).Append(',').Append(total).Append(',').Append(raster.Stride).Append(',');
        sb.Append(compression == ZplCompression.Rle ? EncodeRle(raster) : EncodeHex(raster));
        sb.Append('\n');
        sb.Append("^FS\n^XZ\n");
        return sb.ToString();
    }

    private static string RowHex(Raster1Bit r, int y) => Convert.ToHexString(r.Data, y * r.Stride, r.Stride);

    private static string EncodeHex(Raster1Bit r)
    {
        var sb = new StringBuilder(r.Stride * r.Height * 2);
        for (var y = 0; y < r.Height; y++) sb.Append(RowHex(r, y));
        return sb.ToString();
    }

    private static string EncodeRle(Raster1Bit r)
    {
        var sb = new StringBuilder();
        string? previous = null;
        for (var y = 0; y < r.Height; y++)
        {
            var row = RowHex(r, y);
            if (row == previous) { sb.Append(':'); continue; }
            previous = row;
            sb.Append(CompressRow(row));
        }
        return sb.ToString();
    }

    private static string CompressRow(string row)
    {
        if (row.All(c => c == '0')) return ",";
        if (row.All(c => c == 'F')) return "!";

        var sb = new StringBuilder();
        var i = 0;
        while (i < row.Length)
        {
            var c = row[i];
            var n = 1;
            while (i + n < row.Length && row[i + n] == c) n++;
            var end = i + n == row.Length;
            if (end && c == '0') { sb.Append(','); break; }   // rest of the row is white
            if (end && c == 'F') { sb.Append('!'); break; }   // rest of the row is black
            AppendRun(sb, c, n);
            i += n;
        }
        return sb.ToString();
    }

    private static void AppendRun(StringBuilder sb, char c, int n)
    {
        while (n > 0)
        {
            var chunk = Math.Min(n, 419);
            n -= chunk;
            var tens = chunk / 20;   // g..z = 20..400
            var ones = chunk % 20;   // G..Y = 1..19
            if (tens > 0) sb.Append((char)('g' + tens - 1));
            if (ones > 0) sb.Append((char)('G' + ones - 1));
            sb.Append(c);
        }
    }
}
