using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LabelBridge.Core;

/// <summary>
/// A sealed print job: the final raster plus a tamper-proof seal. The issuer (your server) creates it, the local
/// agent verifies it and prints it exactly as received.
/// </summary>
public sealed record PrintJob
{
    public string Version { get; init; } = "1";
    public string JobId { get; init; } = "";
    public DateTimeOffset IssuedAtUtc { get; init; }
    public DateTimeOffset ExpiresAtUtc { get; init; }
    public string PrinterId { get; init; } = "";
    public int Copies { get; init; } = 1;
    public int Width { get; init; }
    public int Height { get; init; }
    public int Dpi { get; init; } = 203;
    /// <summary>The packed 1-bit raster, base64.</summary>
    public string RasterBase64 { get; init; } = "";
    /// <summary>Lower-case hex SHA-256 of the raster bytes.</summary>
    public string RasterSha256 { get; init; } = "";
    /// <summary>Lower-case hex HMAC-SHA256 over <see cref="PrintJobSigner.Canonical"/>.</summary>
    public string Signature { get; init; } = "";
}

/// <summary>The shared secret used to sign and verify jobs. Never commit one.</summary>
public sealed class JobSecret
{
    public const int MinimumBytes = 16;
    private readonly byte[] _key;

    public JobSecret(byte[] key)
    {
        if (key is null || key.Length < MinimumBytes)
            throw new ArgumentException($"Secret must be at least {MinimumBytes} bytes.", nameof(key));
        _key = (byte[])key.Clone();
    }

    public static JobSecret Generate() => new(RandomNumberGenerator.GetBytes(32));

    public static JobSecret FromBase64(string base64) => new(Convert.FromBase64String(base64.Trim()));

    public static JobSecret FromFile(string path) => FromBase64(File.ReadAllText(path));

    public string ToBase64() => Convert.ToBase64String(_key);

    internal byte[] Mac(string text) => HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(text));
}

public static class PrintJobSigner
{
    private static readonly Regex SafeId = new(@"^[A-Za-z0-9._-]{1,64}$", RegexOptions.Compiled);

    public static bool IsSafePrinterId(string id) => SafeId.IsMatch(id);

    /// <summary>Fixed field order so issuer and agent always sign and verify the same text.</summary>
    public static string Canonical(PrintJob j) => string.Join('|',
        j.Version,
        j.JobId,
        j.IssuedAtUtc.UtcDateTime.ToString("O"),
        j.ExpiresAtUtc.UtcDateTime.ToString("O"),
        j.PrinterId,
        j.Copies,
        j.Width,
        j.Height,
        j.Dpi,
        j.RasterSha256);

    public static string Sign(PrintJob j, JobSecret secret) =>
        Convert.ToHexString(secret.Mac(Canonical(j))).ToLowerInvariant();

    public static bool Verify(PrintJob j, JobSecret secret)
    {
        byte[] given;
        try { given = Convert.FromHexString(j.Signature); }
        catch (FormatException) { return false; }
        return CryptographicOperations.FixedTimeEquals(secret.Mac(Canonical(j)), given);
    }
}

public static class PrintJobFactory
{
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(2);

    public static PrintJob Create(
        Raster1Bit raster,
        string printerId,
        JobSecret secret,
        int copies = 1,
        int dpi = 203,
        TimeSpan? lifetime = null,
        DateTimeOffset? now = null)
    {
        if (!PrintJobSigner.IsSafePrinterId(printerId))
            throw new ArgumentException("Printer id may only contain letters, digits, '.', '_' and '-'.", nameof(printerId));
        if (copies < 1) throw new ArgumentOutOfRangeException(nameof(copies));

        var issued = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var job = new PrintJob
        {
            JobId = Guid.NewGuid().ToString("D"),
            IssuedAtUtc = issued,
            ExpiresAtUtc = issued + (lifetime ?? DefaultLifetime),
            PrinterId = printerId,
            Copies = copies,
            Width = raster.Width,
            Height = raster.Height,
            Dpi = dpi,
            RasterBase64 = Convert.ToBase64String(raster.Data),
            RasterSha256 = raster.Sha256Hex()
        };
        return job with { Signature = PrintJobSigner.Sign(job, secret) };
    }
}
