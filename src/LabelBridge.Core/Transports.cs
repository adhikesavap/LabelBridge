using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace LabelBridge.Core;

/// <summary>Delivers a finished ZPL program to a printer.</summary>
public interface IPrintTransport
{
    Task SendAsync(PrinterProfile printer, string zpl, CancellationToken cancellationToken = default);
}

/// <summary>Writes each job to a .zpl file. Useful for dry runs, tests and inspecting exactly what would print.</summary>
public sealed class FileTransport : IPrintTransport
{
    public async Task SendAsync(PrinterProfile printer, string zpl, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(printer.Address);
        var name = $"{DateTimeOffset.UtcNow:yyyyMMddTHHmmssfff}-{printer.Id}-{Guid.NewGuid():N}.zpl";
        await File.WriteAllTextAsync(Path.Combine(printer.Address, name), zpl, Encoding.ASCII, cancellationToken);
    }
}

/// <summary>Raw TCP to a networked Zebra printer (default port 9100).</summary>
public sealed class TcpTransport : IPrintTransport
{
    public async Task SendAsync(PrinterProfile printer, string zpl, CancellationToken cancellationToken = default)
    {
        var parts = printer.Address.Split(':', 2);
        var host = parts[0];
        var port = parts.Length == 2 ? int.Parse(parts[1]) : 9100;

        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await client.ConnectAsync(host, port, timeout.Token);
        await using var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(zpl), timeout.Token);
        await stream.FlushAsync(timeout.Token);
    }
}

/// <summary>Sends raw ZPL through the Windows print spooler (the printer's driver is bypassed, not used to redraw).</summary>
public sealed class WindowsSpoolerTransport : IPrintTransport
{
    public Task SendAsync(PrinterProfile printer, string zpl, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The spooler transport needs Windows.");
        var data = Encoding.ASCII.GetBytes(zpl);
        WriteRaw(printer.Address, data);
        return Task.CompletedTask;
    }

    private static void WriteRaw(string printerName, byte[] data)
    {
        if (!OpenPrinter(printerName, out var handle, IntPtr.Zero))
            throw new IOException($"Cannot open printer '{printerName}' (error {Marshal.GetLastWin32Error()}).");
        try
        {
            var doc = new DocInfo { Name = "LabelBridge job", DataType = "RAW" };
            if (!StartDocPrinter(handle, 1, doc)) throw new IOException($"StartDocPrinter failed ({Marshal.GetLastWin32Error()}).");
            try
            {
                if (!StartPagePrinter(handle)) throw new IOException($"StartPagePrinter failed ({Marshal.GetLastWin32Error()}).");
                var buffer = Marshal.AllocCoTaskMem(data.Length);
                try
                {
                    Marshal.Copy(data, 0, buffer, data.Length);
                    if (!WritePrinter(handle, buffer, data.Length, out var written) || written != data.Length)
                        throw new IOException("The spooler did not accept the whole job.");
                }
                finally { Marshal.FreeCoTaskMem(buffer); }
                EndPagePrinter(handle);
            }
            finally { EndDocPrinter(handle); }
        }
        finally { ClosePrinter(handle); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private sealed class DocInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string Name = "";
        [MarshalAs(UnmanagedType.LPWStr)] public string? OutputFile;
        [MarshalAs(UnmanagedType.LPWStr)] public string DataType = "RAW";
    }

    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool OpenPrinter(string name, out IntPtr handle, IntPtr defaults);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr handle);

    [DllImport("winspool.drv", EntryPoint = "StartDocPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool StartDocPrinter(IntPtr handle, int level, [In] DocInfo info);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndDocPrinter(IntPtr handle);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool StartPagePrinter(IntPtr handle);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndPagePrinter(IntPtr handle);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool WritePrinter(IntPtr handle, IntPtr bytes, int count, out int written);
}

public static class Transports
{
    public static IPrintTransport For(TransportKind kind) => kind switch
    {
        TransportKind.File => new FileTransport(),
        TransportKind.Tcp => new TcpTransport(),
        TransportKind.Spooler => new WindowsSpoolerTransport(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
