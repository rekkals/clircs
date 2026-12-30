using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Clircs.Identity;
using Clircs.Users;

namespace Clircs.Infrastructure;

public sealed class UserDirectoryStore
{
    private const int CurrentSchemaVersion = 3;
    private readonly string _directory;
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };
    private readonly DurableFileWriter _files;

    public UserDirectoryStore(string directory, DurableFileWriter? files = null)
    {
        _directory = Path.GetFullPath(directory);
        _files = files ?? DurableFileWriter.Shared;
        Directory.CreateDirectory(_directory);
    }

    public NetworkUserDirectory Load(NetworkProfileId profileId)
    {
        var path = PathFor(profileId);
        if (!File.Exists(path))
        {
            return new NetworkUserDirectory(profileId);
        }

        try
        {
            var envelope = JsonSerializer.Deserialize<UserDirectoryEnvelope>(File.ReadAllText(path), _jsonOptions)
                ?? throw new InvalidDataException("User directory file is empty.");
            if (envelope.SchemaVersion != CurrentSchemaVersion)
            {
                throw new InvalidDataException($"Unsupported user directory schema {envelope.SchemaVersion}.");
            }

            if (envelope.NetworkProfileId != profileId.Value)
            {
                throw new InvalidDataException("User directory network profile ID does not match its filename.");
            }

            var regexEntries = (envelope.RegexIgnoreEntries ?? []).Select(entry =>
            {
                if (entry is null || string.IsNullOrEmpty(entry.Pattern))
                    throw new JsonException("A saved regex ignore must have a pattern.");

                return new IgnoreEntry(entry.Sender, entry.Pattern);
            });

            return new NetworkUserDirectory(profileId, envelope.Users.Select(user => new UserRecord(
                new UserRecordId(user.Id),
                user.Handle,
                user.Hostmasks,
                user.Roles,
                user.ChannelRoles,
                user.Comment,
                user.ChannelComments,
                user.CreatedAt,
                user.UpdatedAt,
                user.RememberedSdccCertificate)),
                envelope.PolicyBans.Select(ban => new PolicyBan(
                    ban.Id,
                    ban.Mask,
                    ban.Channels,
                    ban.Reason,
                    ban.CreatedAt)),
                envelope.IgnoreEntries.Select(sender => new IgnoreEntry(sender)).Concat(regexEntries));
        }
        catch (Exception exception) when (exception is JsonException or RegexParseException or NotSupportedException)
        {
            throw new InvalidDataException($"User directory '{path}' is invalid and was left untouched: {exception.Message}", exception);
        }
    }

    public void Save(NetworkUserDirectory directory)
    {
        ArgumentNullException.ThrowIfNull(directory);
        var path = PathFor(directory.NetworkProfileId);
        var ignoreEntries = directory.IgnoreEntries;
        var regexEntries = ignoreEntries
            .Where(entry => entry.Pattern is not null)
            .Select(entry => new StoredRegexIgnore(entry.Sender, entry.Pattern!))
            .ToArray();
        var envelope = new UserDirectoryEnvelope
        {
            SchemaVersion = CurrentSchemaVersion,
            NetworkProfileId = directory.NetworkProfileId.Value,
            Users = directory.Users.Select(user => new StoredUser
            {
                Id = user.Id.Value,
                Handle = user.Handle,
                Hostmasks = user.Hostmasks.ToArray(),
                Roles = user.Roles,
                ChannelRoles = new Dictionary<string, UserRole>(user.ChannelRoles),
                Comment = user.Comment,
                ChannelComments = new Dictionary<string, string>(user.ChannelComments),
                CreatedAt = user.CreatedAt,
                UpdatedAt = user.UpdatedAt,
                RememberedSdccCertificate = user.RememberedSdccCertificate
            }).ToArray(),
            PolicyBans = directory.PolicyBans.Select(ban => new StoredPolicyBan
            {
                Id = ban.Id,
                Mask = ban.Mask,
                Channels = ban.Channels.ToArray(),
                Reason = ban.Reason,
                CreatedAt = ban.CreatedAt
            }).ToArray(),
            IgnoreEntries = ignoreEntries
                .Where(entry => entry.Pattern is null)
                .Select(entry => entry.Sender)
                .ToArray(),
            RegexIgnoreEntries = regexEntries.Length == 0 ? null : regexEntries
        };
        _files.WriteText(path, JsonSerializer.Serialize(envelope, _jsonOptions));
    }

    public string PathFor(NetworkProfileId profileId) => Path.Combine(_directory, $"{profileId}.json");

    private sealed class UserDirectoryEnvelope
    {
        public int SchemaVersion { get; set; }

        public Guid NetworkProfileId { get; set; }

        public StoredUser[] Users { get; set; } = [];

        public StoredPolicyBan[] PolicyBans { get; set; } = [];

        public string[] IgnoreEntries { get; set; } = [];

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public StoredRegexIgnore[]? RegexIgnoreEntries { get; set; }
    }

    private sealed record StoredRegexIgnore(string Sender, string Pattern);

    private sealed class StoredUser
    {
        public Guid Id { get; set; }

        public string Handle { get; set; } = string.Empty;

        public string[] Hostmasks { get; set; } = [];

        public UserRole Roles { get; set; }

        public Dictionary<string, UserRole> ChannelRoles { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public string Comment { get; set; } = string.Empty;

        public Dictionary<string, string> ChannelComments { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public DateTimeOffset CreatedAt { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public SdccPeerCertificate? RememberedSdccCertificate { get; set; }
    }

    private sealed class StoredPolicyBan
    {
        public Guid Id { get; set; }

        public string Mask { get; set; } = string.Empty;

        public string[] Channels { get; set; } = [];

        public string Reason { get; set; } = string.Empty;

        public DateTimeOffset CreatedAt { get; set; }
    }
}
