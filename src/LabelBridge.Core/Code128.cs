namespace LabelBridge.Core;

/// <summary>Code 128 encoder (code sets B and C, automatic switching for digit runs).</summary>
public static class Code128
{
    // Bar/space widths for symbol values 0..106. Values 0-102 are data, 103-105 are start A/B/C, 106 is stop.
    private static readonly string[] Patterns =
    {
        "212222","222122","222221","121223","121322","131222","122213","122312","132212","221213",
        "221312","231212","112232","122132","122231","113222","123122","123221","223211","221132",
        "221231","213212","223112","312131","311222","321122","321221","312212","322112","322211",
        "212123","212321","232121","111323","131123","131321","112313","132113","132311","211313",
        "231113","231311","112133","112331","132131","113123","113321","133121","313121","211331",
        "231131","213113","213311","213131","311123","311321","331121","312113","312311","332111",
        "314111","221411","431111","111224","111422","121124","121421","141122","141221","112214",
        "112412","122114","122411","142112","142211","241211","221114","413111","241112","134111",
        "111242","121142","121241","114212","124112","124211","411212","421112","421211","212141",
        "214121","412121","111143","111341","131141","114113","114311","411113","411311","113141",
        "114131","311141","411131","211412","211214","211232","2331112"
    };

    private const int StartB = 104, StartC = 105, CodeB = 100, CodeC = 99, Stop = 106;

    public static string PatternFor(int value) => Patterns[value];

    /// <summary>Returns the symbol values for <paramref name="data"/>: start, data..., checksum, stop.</summary>
    public static int[] EncodeValues(string data)
    {
        ArgumentException.ThrowIfNullOrEmpty(data);
        foreach (var ch in data)
            if (ch < 32 || ch > 126)
                throw new ArgumentException($"Character U+{(int)ch:X4} cannot be encoded in Code 128 (printable ASCII only).", nameof(data));

        var values = new List<int>();
        var mode = 0; // 0 = not started, 1 = set B, 2 = set C
        var i = 0;
        while (i < data.Length)
        {
            var run = DigitRun(data, i);
            if (mode == 2)
            {
                if (run >= 2)
                {
                    values.Add(int.Parse(data.AsSpan(i, 2)));
                    i += 2;
                    continue;
                }
                values.Add(CodeB);
                mode = 1;
            }
            else
            {
                var threshold = mode == 0 ? 4 : 6;
                if (run >= threshold)
                {
                    if (run % 2 == 1)
                    {
                        if (mode == 0) { values.Add(StartB); mode = 1; }
                        values.Add(data[i] - 32);
                        i++;
                    }
                    values.Add(mode == 0 ? StartC : CodeC);
                    mode = 2;
                    continue;
                }
                if (mode == 0) { values.Add(StartB); mode = 1; }
            }
            values.Add(data[i] - 32);
            i++;
        }

        var sum = values[0];
        for (var p = 1; p < values.Count; p++) sum += values[p] * p;
        values.Add(sum % 103);
        values.Add(Stop);
        return values.ToArray();
    }

    /// <summary>Expands symbol values into modules (true = bar). No quiet zone is included.</summary>
    public static bool[] ToModules(IEnumerable<int> values)
    {
        var modules = new List<bool>();
        foreach (var v in values)
        {
            var bar = true;
            foreach (var w in Patterns[v])
            {
                for (var k = 0; k < w - '0'; k++) modules.Add(bar);
                bar = !bar;
            }
        }
        return modules.ToArray();
    }

    public static bool[] Encode(string data) => ToModules(EncodeValues(data));

    private static int DigitRun(string s, int start)
    {
        var n = 0;
        while (start + n < s.Length && char.IsAsciiDigit(s[start + n])) n++;
        return n;
    }
}
