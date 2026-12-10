using System.Text.Json;
using LabelBridge.Core;

// labelbridge: render labels, inspect the ZPL, make sealed jobs and secrets.

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    Console.WriteLine("""
        labelbridge - thermal label toolkit

        Usage:
          labelbridge new-secret <file>
              Create a random shared secret (base64). Keep it out of source control.

          labelbridge render <label.json> <out.png> [--field name=value ...]
              Render a label to a PNG preview of exactly what the printer will print.

          labelbridge zpl <label.json> [--copies N] [--field name=value ...]
              Print the ZPL program for a label to stdout.

          labelbridge issue <label.json> --printer <id> --secret-file <file> [--copies N] [--field name=value ...]
              Render a label and print a signed job (JSON) to stdout. POST it to the agent's /v1/print.
        """);
    return 0;
}

try
{
    switch (args[0])
    {
        case "new-secret":
        {
            var path = Required(args, 1, "<file>");
            if (File.Exists(path)) throw new InvalidOperationException($"'{path}' already exists; refusing to overwrite a secret.");
            File.WriteAllText(path, JobSecret.Generate().ToBase64());
            Console.WriteLine($"Secret written to {path}");
            return 0;
        }
        case "render":
        {
            var label = LabelDefinition.FromJson(File.ReadAllText(Required(args, 1, "<label.json>")));
            var raster = LabelRasterizer.Render(label, Fields(args));
            File.WriteAllBytes(Required(args, 2, "<out.png>"), raster.ToPng());
            Console.WriteLine($"{raster.Width}x{raster.Height} dots, {raster.BlackCount()} black, sha256 {raster.Sha256Hex()[..16]}...");
            return 0;
        }
        case "zpl":
        {
            var label = LabelDefinition.FromJson(File.ReadAllText(Required(args, 1, "<label.json>")));
            var raster = LabelRasterizer.Render(label, Fields(args));
            Console.Write(ZplEncoder.Encode(raster, IntOption(args, "--copies", 1)));
            return 0;
        }
        case "issue":
        {
            var label = LabelDefinition.FromJson(File.ReadAllText(Required(args, 1, "<label.json>")));
            var raster = LabelRasterizer.Render(label, Fields(args));
            var secret = JobSecret.FromFile(Option(args, "--secret-file") ?? throw new ArgumentException("--secret-file is required."));
            var printer = Option(args, "--printer") ?? throw new ArgumentException("--printer is required.");
            var job = PrintJobFactory.Create(raster, printer, secret, IntOption(args, "--copies", 1), label.Size.Dpi);
            Console.WriteLine(JsonSerializer.Serialize(job, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return 0;
        }
        default:
            Console.Error.WriteLine($"Unknown command '{args[0]}'. Run 'labelbridge help'.");
            return 2;
    }
}
catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or JsonException or FormatException)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 1;
}

static string Required(string[] a, int i, string name) =>
    i < a.Length && !a[i].StartsWith("--") ? a[i] : throw new ArgumentException($"Missing argument {name}.");

static string? Option(string[] a, string name)
{
    var i = Array.IndexOf(a, name);
    return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
}

static int IntOption(string[] a, string name, int fallback) =>
    Option(a, name) is { } v ? int.Parse(v) : fallback;

static Dictionary<string, string> Fields(string[] a)
{
    var fields = new Dictionary<string, string>();
    for (var i = 0; i < a.Length - 1; i++)
    {
        if (a[i] != "--field") continue;
        var kv = a[i + 1].Split('=', 2);
        if (kv.Length != 2) throw new ArgumentException($"--field expects name=value, got '{a[i + 1]}'.");
        fields[kv[0]] = kv[1];
    }
    return fields;
}
