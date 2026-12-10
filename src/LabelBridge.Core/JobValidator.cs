using System.Security.Cryptography;

namespace LabelBridge.Core;

public enum RejectionReason
{
    None,
    InvalidFormat,
    BadSignature,
    RasterTampered,
    Expired,
    UnknownPrinter,
    GeometryMismatch,
    InvalidCopies,
    Duplicate
}

public enum TransportKind { File, Tcp, Spooler }

/// <summary>What the agent knows about one logical printer. Jobs name a printer id, never a network address.</summary>
public sealed record PrinterProfile
{
    public string Id { get; init; } = "";
    public TransportKind Transport { get; init; } = TransportKind.File;
    /// <summary>File: output folder. Tcp: "host:port" (port defaults to 9100). Spooler: the Windows printer name.</summary>
    public string Address { get; init; } = "";
    public int Dpi { get; init; } = 203;
    public int MaxWidthDots { get; init; } = 832;
    public int MaxHeightDots { get; init; } = 1218;
    public int MaxCopies { get; init; } = 10;
}

public sealed record ValidationResult(RejectionReason Reason, string Message, PrinterProfile? Printer = null, Raster1Bit? Raster = null)
{
    public bool IsValid => Reason == RejectionReason.None;
}

/// <summary>
/// The single gate before anything prints. Checks run cheapest and most fundamental first, and the duplicate
/// claim runs LAST so a job that fails any other check never uses up its one allowed print.
/// </summary>
public sealed class JobValidator
{
    private const int MaxRasterBytes = 3 * 1024 * 1024;
    private static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(10);

    private readonly JobSecret _secret;
    private readonly IReadOnlyDictionary<string, PrinterProfile> _printers;
    private readonly IJobClaimStore _claims;
    private readonly TimeProvider _clock;

    public JobValidator(
        JobSecret secret,
        IEnumerable<PrinterProfile> printers,
        IJobClaimStore claims,
        TimeProvider? clock = null)
    {
        _secret = secret;
        _printers = printers.ToDictionary(p => p.Id, StringComparer.Ordinal);
        _claims = claims;
        _clock = clock ?? TimeProvider.System;
    }

    public ValidationResult Validate(PrintJob? job)
    {
        if (job is null) return Fail(RejectionReason.InvalidFormat, "No job supplied.");
        if (job.Version != "1") return Fail(RejectionReason.InvalidFormat, $"Unsupported job version '{job.Version}'.");
        if (!Guid.TryParse(job.JobId, out _)) return Fail(RejectionReason.InvalidFormat, "Job id is not a GUID.");
        if (!PrintJobSigner.IsSafePrinterId(job.PrinterId)) return Fail(RejectionReason.InvalidFormat, "Printer id is not valid.");
        if (job.Width <= 0 || job.Height <= 0) return Fail(RejectionReason.InvalidFormat, "Raster size is not valid.");
        if (job.RasterBase64.Length > MaxRasterBytes * 4 / 3 + 8) return Fail(RejectionReason.InvalidFormat, "Raster is too large.");

        // 1. signature
        if (!PrintJobSigner.Verify(job, _secret)) return Fail(RejectionReason.BadSignature, "Signature does not match.");

        // 2. raster integrity (the signature covers the hash, not the bytes themselves)
        byte[] bytes;
        try { bytes = Convert.FromBase64String(job.RasterBase64); }
        catch (FormatException) { return Fail(RejectionReason.InvalidFormat, "Raster is not valid base64."); }
        var expectedLength = ((job.Width + 7) / 8) * job.Height;
        if (bytes.Length != expectedLength) return Fail(RejectionReason.RasterTampered, "Raster size does not match its declared geometry.");
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (!string.Equals(hash, job.RasterSha256, StringComparison.Ordinal)) return Fail(RejectionReason.RasterTampered, "Raster does not match its hash.");

        // 3. expiry
        var now = _clock.GetUtcNow();
        if (job.ExpiresAtUtc - job.IssuedAtUtc > MaxLifetime) return Fail(RejectionReason.InvalidFormat, "Job lifetime is too long.");
        if (now > job.ExpiresAtUtc) return Fail(RejectionReason.Expired, "Job has expired.");
        if (job.IssuedAtUtc - now > TimeSpan.FromMinutes(5)) return Fail(RejectionReason.InvalidFormat, "Job is dated in the future.");

        // 4. printer and geometry
        if (!_printers.TryGetValue(job.PrinterId, out var printer)) return Fail(RejectionReason.UnknownPrinter, $"Printer '{job.PrinterId}' is not configured.");
        if (job.Dpi != printer.Dpi || job.Width > printer.MaxWidthDots || job.Height > printer.MaxHeightDots)
            return Fail(RejectionReason.GeometryMismatch, $"{job.Width}x{job.Height}@{job.Dpi}dpi does not fit printer '{printer.Id}'.");

        // 5. copies
        if (job.Copies < 1 || job.Copies > printer.MaxCopies)
            return Fail(RejectionReason.InvalidCopies, $"Copies must be 1-{printer.MaxCopies}.");

        // 6. duplicate prevention, last
        if (!_claims.TryClaim(job.JobId, job.ExpiresAtUtc)) return Fail(RejectionReason.Duplicate, "This job was already printed.");

        return new ValidationResult(RejectionReason.None, "OK", printer, new Raster1Bit(job.Width, job.Height, bytes));
    }

    private static ValidationResult Fail(RejectionReason reason, string message) => new(reason, message);
}
