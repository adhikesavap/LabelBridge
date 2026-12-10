using System.Net.Sockets;

namespace LabelBridge.Core;

public enum PrintStatus { Printed, Rejected, PrinterError }

public sealed record PrintResult(PrintStatus Status, RejectionReason Reason, string Message, string? JobId = null);

/// <summary>Validates a sealed job and, only if it passes, converts it to ZPL and sends it to the printer.</summary>
public sealed class LabelPrintService
{
    private readonly JobValidator _validator;
    private readonly Func<TransportKind, IPrintTransport> _transports;

    public LabelPrintService(JobValidator validator, Func<TransportKind, IPrintTransport>? transports = null)
    {
        _validator = validator;
        _transports = transports ?? Transports.For;
    }

    public async Task<PrintResult> PrintAsync(PrintJob? job, CancellationToken cancellationToken = default)
    {
        var check = _validator.Validate(job);
        if (!check.IsValid) return new PrintResult(PrintStatus.Rejected, check.Reason, check.Message, job?.JobId);

        try
        {
            var zpl = ZplEncoder.Encode(check.Raster!, job!.Copies);
            await _transports(check.Printer!.Transport).SendAsync(check.Printer, zpl, cancellationToken);
            return new PrintResult(PrintStatus.Printed, RejectionReason.None, "Printed.", job.JobId);
        }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException or OperationCanceledException or PlatformNotSupportedException)
        {
            // Fail closed: the claim stays used, so an ambiguous failure can never turn into a double print.
            // The issuer must create a fresh job to try again.
            return new PrintResult(PrintStatus.PrinterError, RejectionReason.None, ex.Message, job!.JobId);
        }
    }
}
