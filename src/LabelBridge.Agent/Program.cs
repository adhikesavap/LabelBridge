using LabelBridge.Core;

// LabelBridge agent: a small local service that accepts sealed print jobs and prints them 1:1 on a Zebra printer.
// It listens on loopback only, checks the caller's origin, verifies the job's signature and prints each job once.

var builder = WebApplication.CreateBuilder(args);
var options = builder.Configuration.GetSection("LabelBridge").Get<AgentOptions>() ?? new AgentOptions();

JobSecret secret;
try
{
    secret = AgentOptions.LoadSecret(options);
}
catch (Exception ex)
{
    // Misconfiguration must be loud: an agent with no secret must not start.
    Console.Error.WriteLine($"LabelBridge agent cannot start: {ex.Message}");
    return 1;
}

if (options.Printers.Count == 0)
{
    Console.Error.WriteLine("LabelBridge agent cannot start: no printers are configured (LabelBridge:Printers).");
    return 1;
}

builder.WebHost.ConfigureKestrel(k =>
{
    k.ListenLocalhost(options.Port);               // 127.0.0.1 / ::1 only
    k.Limits.MaxRequestBodySize = 4 * 1024 * 1024; // a label raster is tiny; refuse anything big
});

builder.Services.AddCors(c => c.AddPolicy("labelbridge", p => p
    .WithOrigins(options.AllowedOrigins.ToArray())
    .WithMethods("GET", "POST")
    .WithHeaders("Content-Type")));

var claims = new FileJobClaimStore(options.ClaimDirectory);
claims.Purge(TimeSpan.FromDays(1));
var validator = new JobValidator(secret, options.Printers, claims);
var service = new LabelPrintService(validator);

var app = builder.Build();
app.UseCors("labelbridge");

// CORS only protects browsers from READING responses; it does not stop a hostile page from POSTing.
// So the agent also refuses any request whose Origin header is present but not on the allow-list.
app.Use(async (ctx, next) =>
{
    var origin = ctx.Request.Headers.Origin.ToString();
    if (origin.Length > 0 && !options.AllowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase))
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        await ctx.Response.WriteAsJsonAsync(new { status = "Rejected", message = "Origin not allowed." });
        return;
    }
    await next();
});

app.MapGet("/health", () => Results.Ok(new
{
    status = "ok",
    version = "1",
    printers = options.Printers.Select(p => p.Id)
}));

app.MapPost("/v1/print", async (PrintJob job, CancellationToken ct) =>
{
    var result = await service.PrintAsync(job, ct);
    var code = result.Status switch
    {
        PrintStatus.Printed => StatusCodes.Status200OK,
        PrintStatus.PrinterError => StatusCodes.Status502BadGateway,
        _ => result.Reason switch
        {
            RejectionReason.BadSignature or RejectionReason.RasterTampered => StatusCodes.Status401Unauthorized,
            RejectionReason.Expired => StatusCodes.Status410Gone,
            RejectionReason.Duplicate => StatusCodes.Status409Conflict,
            RejectionReason.UnknownPrinter => StatusCodes.Status404NotFound,
            _ => StatusCodes.Status400BadRequest
        }
    };
    return Results.Json(new { status = result.Status.ToString(), reason = result.Reason.ToString(), message = result.Message, jobId = result.JobId }, statusCode: code);
});

app.Run();
return 0;

public sealed class AgentOptions
{
    public int Port { get; set; } = 9830;
    /// <summary>Base64 shared secret. Prefer <see cref="SecretFile"/> so the secret never sits in a config file in source control.</summary>
    public string? Secret { get; set; }
    public string? SecretFile { get; set; }
    public List<string> AllowedOrigins { get; set; } = new();
    public string ClaimDirectory { get; set; } = Path.Combine(Path.GetTempPath(), "LabelBridge", "claims");
    public List<PrinterProfile> Printers { get; set; } = new();

    public static JobSecret LoadSecret(AgentOptions o)
    {
        if (!string.IsNullOrWhiteSpace(o.SecretFile))
            return JobSecret.FromFile(o.SecretFile);
        if (!string.IsNullOrWhiteSpace(o.Secret))
            return JobSecret.FromBase64(o.Secret);
        var env = Environment.GetEnvironmentVariable("LABELBRIDGE_SECRET");
        if (!string.IsNullOrWhiteSpace(env))
            return JobSecret.FromBase64(env);
        throw new InvalidOperationException("No secret configured. Set LabelBridge:SecretFile (preferred), LabelBridge:Secret or LABELBRIDGE_SECRET.");
    }
}
