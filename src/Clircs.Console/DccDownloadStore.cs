using System.Text.Json;

namespace Clircs.ConsoleClient;

internal enum DccDownloadSecurityMode
{
    Plain = 1,
    Encrypted,
    Authenticated
}

internal sealed record DccDownloadIdentity(
    string Network,
    string Peer,
    long ExpectedBytes,
    DccDownloadSecurityMode SecurityMode);

internal sealed record DccDownloadMetadata(
    string OfferedFilename,
    DccDownloadIdentity Identity);

internal sealed record DccDownloadTarget(
    string OfferedFilename,
    string NormalizedFilename,
    string PartialPath,
    long InitialOffset = 0)
{
    public bool IsResume => InitialOffset > 0;
}

internal sealed class DccDownloadStore
{
    private readonly string _root;

    private readonly string _partialRoot;

    public DccDownloadStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        _partialRoot = Path.Combine(_root, ".clircs-partials");
    }

    public string Root => _root;

    public DccDownloadTarget CreatePartial(
        string offeredFilename,
        DccDownloadIdentity? identity = null)
    {
        if (!DccFilenamePolicy.TryAssess(offeredFilename, out var assessment))
        {
            throw new ArgumentException("The DCC filename is unsafe.", nameof(offeredFilename));
        }

        Directory.CreateDirectory(_partialRoot);
        var partial = Path.Combine(_partialRoot, $"{Guid.NewGuid():N}.clircs-part");
        using (File.Open(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
        }

        var target = new DccDownloadTarget(offeredFilename, assessment.LocalFilename, partial);
        if (identity is not null)
        {
            try
            {
                WriteMetadata(target, identity);
            }
            catch
            {
                Discard(target);
                throw;
            }
        }

        return target;
    }

    public DccDownloadTarget? FindResumeTarget(string offeredFilename, DccDownloadIdentity identity)
    {
        if (!DccFilenamePolicy.TryAssess(offeredFilename, out var assessment))
        {
            throw new ArgumentException(
                "The DCC filename is unsafe.",
                nameof(offeredFilename));
        }

        if (identity.ExpectedBytes <= 0)
        {
            return null;
        }

        if (!Directory.Exists(_partialRoot)) return null;

        return Directory.EnumerateFiles(
                _partialRoot,
                "*.clircs-part",
                SearchOption.TopDirectoryOnly)
            .Select(path => ResumeCandidate(path, offeredFilename, assessment.LocalFilename, identity))
            .Where(target => target is not null)
            .Cast<DccDownloadTarget>()
            .OrderByDescending(target => target.InitialOffset)
            .ThenByDescending(target => File.GetLastWriteTimeUtc(target.PartialPath))
            .FirstOrDefault();
    }

    public FileStream OpenPartial(DccDownloadTarget target, DccDownloadIdentity? identity = null)
    {
        var stream = new FileStream(
            target.PartialPath,
            target.IsResume ? FileMode.Open : FileMode.Truncate,
            FileAccess.Write,
            FileShare.Read,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        if (!target.IsResume) return stream;

        try
        {
            if (identity is null ||
                !string.Equals(Path.GetDirectoryName(target.PartialPath), _partialRoot, StringComparison.OrdinalIgnoreCase) ||
                !MatchesMetadata(target.PartialPath, target.OfferedFilename, identity) ||
                stream.Length != target.InitialOffset)
            {
                throw new IOException("The partial DCC download no longer matches this resume request.");
            }

            stream.Seek(target.InitialOffset, SeekOrigin.Begin);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public string Complete(DccDownloadTarget target)
    {
        for (var suffix = 0; suffix < 10_000; suffix++)
        {
            var candidate = CandidatePath(target.NormalizedFilename, suffix);
            if (Directory.Exists(candidate)) continue;

            try
            {
                File.Move(target.PartialPath, candidate, overwrite: false);
                DeleteMetadata(target);
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate) || Directory.Exists(candidate))
            {
            }
        }

        throw new IOException("Unable to choose an unused name for the received DCC file.");
    }

    public static void Discard(DccDownloadTarget target)
    {
        try
        {
            if (File.Exists(target.PartialPath)) File.Delete(target.PartialPath);
            DeleteMetadata(target);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static void DiscardIfEmpty(DccDownloadTarget target)
    {
        try
        {
            if (File.Exists(target.PartialPath) && new FileInfo(target.PartialPath).Length == 0)
            {
                File.Delete(target.PartialPath);
                DeleteMetadata(target);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string CandidatePath(string filename, int suffix)
    {
        if (suffix == 0) return Path.Combine(_root, filename);
        var extension = Path.GetExtension(filename);
        var name = Path.GetFileNameWithoutExtension(filename);
        return Path.Combine(_root, $"{name} ({suffix}){extension}");
    }

    private static DccDownloadTarget? ResumeCandidate(
        string path,
        string offeredFilename,
        string normalizedFilename,
        DccDownloadIdentity identity)
    {
        var length = new FileInfo(path).Length;
        if (length <= 0 || length >= identity.ExpectedBytes)
        {
            return null;
        }

        if (!MatchesMetadata(path, offeredFilename, identity))
        {
            return null;
        }

        return new DccDownloadTarget(offeredFilename, normalizedFilename, path, length);
    }

    private static bool MatchesMetadata(
        string path,
        string offeredFilename,
        DccDownloadIdentity identity) =>
        TryReadMetadata(path, out var metadata) &&
        metadata is not null &&
        metadata.Identity == identity &&
        string.Equals(metadata.OfferedFilename, offeredFilename, StringComparison.Ordinal);

    private static string MetadataPath(DccDownloadTarget target) => target.PartialPath + ".json";

    internal static void WriteMetadata(
        DccDownloadTarget target,
        DccDownloadIdentity identity)
    {
        var metadata = new DccDownloadMetadata(target.OfferedFilename, identity);

        File.WriteAllText(
            MetadataPath(target),
            JsonSerializer.Serialize(metadata));
    }

    private static bool TryReadMetadata(string partialPath, out DccDownloadMetadata? metadata)
    {
        try
        {
            var metadataPath = partialPath + ".json";

            if (!File.Exists(metadataPath))
            {
                metadata = null;
                return false;
            }

            metadata = JsonSerializer.Deserialize<DccDownloadMetadata>(
                File.ReadAllText(metadataPath));

            return metadata is not null;
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException or
            JsonException)
        {
            metadata = null;
            return false;
        }
    }

    private static void DeleteMetadata(DccDownloadTarget target)
    {
        try
        {
            var path = MetadataPath(target);
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

}
