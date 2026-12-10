using System.Collections.Concurrent;

namespace LabelBridge.Core;

/// <summary>Remembers which job ids have already been accepted so one job can never print twice.</summary>
public interface IJobClaimStore
{
    /// <summary>Returns true exactly once per job id. Must be atomic.</summary>
    bool TryClaim(string jobId, DateTimeOffset expiresAtUtc);
}

public sealed class InMemoryJobClaimStore : IJobClaimStore
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _claims = new(StringComparer.Ordinal);

    public bool TryClaim(string jobId, DateTimeOffset expiresAtUtc) => _claims.TryAdd(jobId, expiresAtUtc);
}

/// <summary>
/// Durable claim store: one marker file per job, created with FileMode.CreateNew so creation is atomic and the
/// claim survives an agent restart.
/// </summary>
public sealed class FileJobClaimStore : IJobClaimStore
{
    private readonly string _directory;

    public FileJobClaimStore(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(directory);
    }

    public bool TryClaim(string jobId, DateTimeOffset expiresAtUtc)
    {
        if (!Guid.TryParse(jobId, out var id)) throw new ArgumentException("Job id must be a GUID.", nameof(jobId));
        var path = Path.Combine(_directory, id.ToString("N") + ".claim");
        try
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = new StreamWriter(stream);
            writer.Write(expiresAtUtc.UtcDateTime.ToString("O"));
            return true;
        }
        catch (IOException) when (File.Exists(path))
        {
            return false;
        }
    }

    /// <summary>Deletes claim files that are older than <paramref name="age"/>. Safe: expired jobs are rejected anyway.</summary>
    public int Purge(TimeSpan age, DateTimeOffset? now = null)
    {
        var cutoff = (now ?? DateTimeOffset.UtcNow) - age;
        var removed = 0;
        foreach (var file in Directory.EnumerateFiles(_directory, "*.claim"))
        {
            if (File.GetLastWriteTimeUtc(file) < cutoff.UtcDateTime)
            {
                File.Delete(file);
                removed++;
            }
        }
        return removed;
    }
}
