using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Clircs.Identity;
using Clircs.Protocol;

namespace Clircs.Infrastructure;

public enum FishMode
{
    Cbc,
    Ecb
}

public sealed record FishKey(FishMode Mode, byte[] Key);

public sealed class FishKeyStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly object _gate = new();
    private readonly string _path;
    private List<StoredKey> _keys = [];

    public FishKeyStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);

        try
        {
            var keys = JsonSerializer.Deserialize<List<StoredKey>>(File.ReadAllText(_path), JsonOptions);
            if (keys is null || keys.Any(key =>
                key is null || key.ProfileId == Guid.Empty || string.IsNullOrWhiteSpace(key.Target)))
            {
                throw new JsonException("The FiSH key file contains an invalid entry.");
            }

            _keys = keys;
        }
        catch (FileNotFoundException)
        {
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            LoadError = $"Could not read the FiSH key file '{_path}': {exception.Message}";
        }
    }

    public string? LoadError { get; }

    public bool HasKey(NetworkProfileId profileId, string target, IrcCaseMapping caseMapping)
    {
        lock (_gate)
        {
            EnsureReadable();
            return Find(profileId, target, caseMapping) is not null;
        }
    }

    public FishKey? Get(NetworkProfileId profileId, string target, IrcCaseMapping caseMapping)
    {
        lock (_gate)
        {
            EnsureReadable();
            var stored = Find(profileId, target, caseMapping);
            if (stored is null)
            {
                return null;
            }

            if (stored.Mode is not (FishMode.Cbc or FishMode.Ecb))
            {
                throw new InvalidDataException($"The saved FiSH key for {target} has an invalid mode.");
            }

            byte[] key;
            try
            {
                key = WindowsDataProtection.Unprotect(
                    Convert.FromBase64String(stored.ProtectedKey),
                    Entropy(profileId, stored.Target, stored.Mode));
            }
            catch (Exception exception) when (exception is FormatException or ArgumentException or InvalidOperationException)
            {
                throw new InvalidDataException($"The saved FiSH key for {target} could not be decrypted.", exception);
            }

            if (!FishCodec.IsSupportedKeyLength(key.Length))
            {
                CryptographicOperations.ZeroMemory(key);
                throw new InvalidDataException($"The saved FiSH key for {target} has an invalid length.");
            }

            return new FishKey(stored.Mode, key);
        }
    }

    public FishMode Set(
        NetworkProfileId profileId,
        string target,
        IrcCaseMapping caseMapping,
        string secret,
        FishMode? mode = null)
    {
        ArgumentNullException.ThrowIfNull(secret);
        if (profileId.Value == Guid.Empty)
        {
            throw new ArgumentException("A saved network profile is required.", nameof(profileId));
        }

        if (!FishCodec.IsSupportedKeyLength(Encoding.UTF8.GetByteCount(secret)) ||
            secret.AsSpan().IndexOfAny('\0', '\r', '\n') >= 0)
        {
            throw new ArgumentException("Enter a FiSH key of 4–56 UTF-8 bytes.", nameof(secret));
        }

        lock (_gate)
        {
            EnsureReadable();
            var previous = Find(profileId, target, caseMapping);
            var selectedMode = mode ?? previous?.Mode ?? FishMode.Cbc;
            if (selectedMode is not (FishMode.Cbc or FishMode.Ecb))
            {
                throw new InvalidDataException("Choose CBC or ECB for this FiSH key.");
            }

            var key = Encoding.UTF8.GetBytes(secret);
            try
            {
                var protectedKey = WindowsDataProtection.Protect(key, Entropy(profileId, target, selectedMode));
                var candidate = new List<StoredKey>(_keys);
                if (previous is not null)
                {
                    candidate.Remove(previous);
                }

                candidate.Add(new StoredKey
                {
                    ProfileId = profileId.Value,
                    Target = target,
                    Mode = selectedMode,
                    ProtectedKey = Convert.ToBase64String(protectedKey)
                });
                Save(candidate);
                return selectedMode;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    public bool Remove(NetworkProfileId profileId, string target, IrcCaseMapping caseMapping)
    {
        lock (_gate)
        {
            EnsureReadable();
            var stored = Find(profileId, target, caseMapping);
            if (stored is null)
            {
                return false;
            }

            var candidate = new List<StoredKey>(_keys);
            candidate.Remove(stored);
            Save(candidate);
            return true;
        }
    }

    public void RemoveProfile(NetworkProfileId profileId)
    {
        lock (_gate)
        {
            EnsureReadable();
            var candidate = new List<StoredKey>(_keys);
            if (candidate.RemoveAll(key => key.ProfileId == profileId.Value) > 0)
            {
                Save(candidate);
            }
        }
    }

    private StoredKey? Find(NetworkProfileId profileId, string target, IrcCaseMapping caseMapping)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        var comparer = new IrcNameComparer(caseMapping);
        StoredKey? match = null;
        foreach (var key in _keys)
        {
            if (key.ProfileId != profileId.Value || !comparer.Equals(key.Target, target))
            {
                continue;
            }

            if (match is not null)
            {
                throw new InvalidDataException($"More than one saved FiSH key matches {target}.");
            }

            match = key;
        }

        return match;
    }

    private void Save(List<StoredKey> candidate)
    {
        DurableFileWriter.Shared.WriteText(_path, JsonSerializer.Serialize(candidate, JsonOptions), retainBackup: false);
        _keys = candidate;
    }

    private void EnsureReadable()
    {
        if (LoadError is not null)
        {
            throw new InvalidDataException(LoadError);
        }
    }

    private static byte[] Entropy(NetworkProfileId profileId, string target, FishMode mode) =>
        Encoding.UTF8.GetBytes($"clircs-fish:{profileId}:{mode}:{target}");

    private sealed class StoredKey
    {
        public required Guid ProfileId { get; init; }
        public required string Target { get; init; }
        public required FishMode Mode { get; init; }
        public required string ProtectedKey { get; init; }
    }
}
