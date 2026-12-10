using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace LabelBridge.Core;

/// <summary>Physical label size and printer resolution. Pixel sizes are derived, never guessed.</summary>
public sealed record LabelSize(double WidthInches, double HeightInches, int Dpi = 203)
{
    // Round half up (not banker's rounding) so 1.5in @ 203dpi is always 305 dots.
    public int WidthDots => (int)Math.Round(WidthInches * Dpi, MidpointRounding.AwayFromZero);
    public int HeightDots => (int)Math.Round(HeightInches * Dpi, MidpointRounding.AwayFromZero);

    public static LabelSize ThreeByOne => new(3.0, 1.0);
    public static LabelSize TwoAndHalfByOneAndHalf => new(2.5, 1.5);
    public static LabelSize TwoQuarterByOneQuarter => new(2.25, 1.25);
}

/// <summary>One drawable item on a label. <c>Type</c> is "text" or "barcode".</summary>
public sealed record LabelElement
{
    public string Type { get; init; } = "text";
    public int X { get; init; }
    public int Y { get; init; }

    // text
    public string? Text { get; init; }
    public string FontFamily { get; init; } = "Courier New";
    public double FontSizePt { get; init; } = 8;
    public bool Bold { get; init; }

    // barcode (Code 128)
    public string? Data { get; init; }
    public int HeightDots { get; init; } = 60;
    public int ModuleWidthDots { get; init; } = 2;
    public bool HumanReadable { get; init; } = true;
}

/// <summary>A label layout. Text and barcode data may contain {placeholders} filled in at render time.</summary>
public sealed record LabelDefinition
{
    public string Name { get; init; } = "label";
    public LabelSize Size { get; init; } = LabelSize.ThreeByOne;
    public List<LabelElement> Elements { get; init; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static LabelDefinition FromJson(string json) =>
        JsonSerializer.Deserialize<LabelDefinition>(json, JsonOptions)
        ?? throw new JsonException("Label definition was empty.");

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    private static readonly Regex Placeholder = new(@"\{(\w+)\}", RegexOptions.Compiled);

    /// <summary>
    /// Replaces {name} with values. A missing field is an error on purpose: a silently blank label is worse
    /// than a failed print.
    /// </summary>
    public static string Fill(string template, IReadOnlyDictionary<string, string>? fields) =>
        Placeholder.Replace(template, m =>
        {
            if (fields is not null && fields.TryGetValue(m.Groups[1].Value, out var v)) return v;
            throw new ArgumentException($"Label field '{m.Groups[1].Value}' was not supplied.");
        });
}
