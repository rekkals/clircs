using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Clircs.Infrastructure;
using Clircs.Networking;

namespace Clircs.ConsoleClient;

internal sealed record AppearanceSettings(
    string Theme,
    bool ShowHosts,
    IReadOnlyDictionary<string, string> OutputRoutes,
    bool AutoRejoinOnKick = false,
    string? DefaultKickMessage = null,
    string? DefaultQuitMessage = null,
    bool HighlightNickname = true,
    string DefaultBanmask = "host",
    string? Nickname = null,
    string? AlternateNickname = null,
    string? Username = null,
    string? RealName = null,
    bool CloneDetection = true,
    bool NetworkReconnect = true,
    bool KillReconnect = false,
    bool AwayLogging = false,
    string DccAddress = "auto",
    string DccPorts = "random",
    string? DccDownloads = null,
    string AwayMessage = "away",
    string UserModes = "+i",
    bool LagMeter = true,
    bool DateChange = true,
    bool StatusTls = true,
    bool StatusChannelModes = true,
    bool StatusUserModes = true,
    bool StatusBouncer = true,
    bool StatusTotals = true,
    bool XdccAuto = false,
    bool Startup = true,
    int ReconnectLimit = 100,
    bool OnJoinUsers = true,
    bool OnJoinTopic = true,
    bool OnJoinCreated = true,
    bool OnJoinSync = true,
    bool OnJoinModes = false,
    bool FloodControl = true,
    bool AuthSchat = false,
    bool AuthSsend = false,
    bool StripCodes = false,
    Regex? HighlightRegex = null)
{
    internal static Regex CreateHighlightRegex(string expression) =>
        new(expression, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, Regex.InfiniteMatchTimeout);
}

internal sealed class AppearanceSettingsStore
{
    private readonly string _path;
    private readonly JsonSerializerOptions _options = new() { WriteIndented = true };
    private readonly DurableFileWriter _files;

    public AppearanceSettingsStore(string path, DurableFileWriter? files = null)
    {
        _path = Path.GetFullPath(path);
        _files = files ?? DurableFileWriter.Shared;
    }

    public string? LoadError { get; private set; }

    public AppearanceSettings Load()
    {
        if (!File.Exists(_path))
        {
            return Defaults();
        }
        try
        {
            var stored = JsonSerializer.Deserialize<StoredAppearance>(File.ReadAllText(_path), _options)
                ?? throw new InvalidDataException("Appearance settings are empty.");
            if (stored.SchemaVersion != 1)
            {
                throw new InvalidDataException($"Unsupported appearance schema {stored.SchemaVersion}.");
            }
            if (stored.ReconnectLimit < 0)
            {
                throw new InvalidDataException(
                    "reconnect.limit must be a nonnegative whole number.");
            }
            var showHosts = stored.ShowHosts ??
                !(IsLegacyHostmaskOff(stored.JoinHostmasks) ||
                  IsLegacyHostmaskOff(stored.PartHostmasks) ||
                  IsLegacyHostmaskOff(stored.QuitHostmasks));
            var banmask = string.IsNullOrWhiteSpace(stored.DefaultBanmask)
                ? "host"
                : stored.DefaultBanmask;
            banmask = banmask.ToLowerInvariant() switch
            {
                "nick-userhost" => "full",
                "wildcard-host" or "domain" => "wildcard",
                _ => banmask
            };
            return new AppearanceSettings(
                stored.Theme,
                showHosts,
                stored.OutputRoutes,
                stored.AutoRejoinOnKick,
                EmptyToNull(stored.DefaultKickMessage),
                EmptyToNull(stored.DefaultQuitMessage),
                stored.HighlightNickname,
                banmask,
                EmptyToNull(stored.Nickname),
                EmptyToNull(stored.AlternateNickname),
                EmptyToNull(stored.Username),
                EmptyToNull(stored.RealName),
                stored.CloneDetection,
                stored.NetworkReconnect,
                stored.KillReconnect,
                stored.AwayLogging,
                string.IsNullOrWhiteSpace(stored.DccAddress) ? "auto" : stored.DccAddress,
                string.IsNullOrWhiteSpace(stored.DccPorts) ? "random" : stored.DccPorts,
                EmptyToNull(stored.DccDownloads),
                string.IsNullOrWhiteSpace(stored.AwayMessage) ? "away" : stored.AwayMessage,
                stored.UserModes is null
                    ? "+i"
                    : NetworkProfile.NormalizeUserModes(stored.UserModes),
                stored.LagMeter,
                stored.DateChange,
                stored.StatusTls,
                stored.StatusChannelModes,
                stored.StatusUserModes,
                stored.StatusBouncer,
                stored.StatusTotals,
                stored.XdccAuto,
                stored.Startup,
                stored.ReconnectLimit,
                stored.OnJoinUsers,
                stored.OnJoinTopic,
                stored.OnJoinCreated,
                stored.OnJoinSync,
                stored.OnJoinModes,
                stored.FloodControl,
                AuthSchat: stored.AuthSchat,
                AuthSsend: stored.AuthSsend,
                StripCodes: stored.StripCodes,
                HighlightRegex: stored.HighlightExpression is { Length: > 0 } expression
                    ? AppearanceSettings.CreateHighlightRegex(expression)
                    : null);
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException or IOException
            or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            LoadError = $"Appearance settings '{_path}' are invalid and were left untouched: {exception.Message}";
            return Defaults();
        }
    }

    public void Save(AppearanceSettings settings)
    {
        if (LoadError is not null)
        {
            throw new InvalidOperationException(LoadError);
        }
        var stored = new StoredAppearance
        {
            SchemaVersion = 1,
            Theme = settings.Theme,
            ShowHosts = settings.ShowHosts,
            StripCodes = settings.StripCodes,
            AutoRejoinOnKick = settings.AutoRejoinOnKick,
            DefaultKickMessage = settings.DefaultKickMessage,
            DefaultQuitMessage = settings.DefaultQuitMessage,
            OnJoinUsers = settings.OnJoinUsers,
            OnJoinTopic = settings.OnJoinTopic,
            OnJoinCreated = settings.OnJoinCreated,
            OnJoinSync = settings.OnJoinSync,
            OnJoinModes = settings.OnJoinModes,
            FloodControl = settings.FloodControl,
            HighlightNickname = settings.HighlightNickname,
            HighlightExpression = settings.HighlightRegex?.ToString(),
            LagMeter = settings.LagMeter,
            StatusTls = settings.StatusTls,
            StatusChannelModes = settings.StatusChannelModes,
            StatusUserModes = settings.StatusUserModes,
            StatusBouncer = settings.StatusBouncer,
            StatusTotals = settings.StatusTotals,
            DateChange = settings.DateChange,
            Startup = settings.Startup,
            DefaultBanmask = settings.DefaultBanmask,
            Nickname = settings.Nickname,
            AlternateNickname = settings.AlternateNickname,
            Username = settings.Username,
            RealName = settings.RealName,
            UserModes = settings.UserModes,
            CloneDetection = settings.CloneDetection,
            NetworkReconnect = settings.NetworkReconnect,
            KillReconnect = settings.KillReconnect,
            ReconnectLimit = settings.ReconnectLimit,
            AwayLogging = settings.AwayLogging,
            DccAddress = settings.DccAddress,
            DccPorts = settings.DccPorts,
            DccDownloads = settings.DccDownloads,
            XdccAuto = settings.XdccAuto,
            AuthSchat = settings.AuthSchat,
            AuthSsend = settings.AuthSsend,
            AwayMessage = settings.AwayMessage,
            OutputRoutes = new Dictionary<string, string>(settings.OutputRoutes, StringComparer.OrdinalIgnoreCase)
        };
        _files.WriteText(_path, JsonSerializer.Serialize(stored, _options));
    }

    private static AppearanceSettings Defaults() => new(
        "clircs", true,
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["who"] = "active",
            ["whois"] = "active",
            ["whowas"] = "active",
            ["names"] = "active",
            ["ctcp"] = "active",
            ["notice"] = "active",
            ["snotice"] = "status",
            ["notify"] = "status",
            ["invite"] = "active",
            ["links"] = "status",
            ["list"] = "window",
            ["dcc"] = "window",
            ["callerid"] = "active"
        },
        DefaultKickMessage: "default",
        DefaultQuitMessage: "default",
        AwayMessage: "default");

    private static bool IsLegacyHostmaskOff(string? value) =>
        string.Equals(value, "off", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(value, "nick", StringComparison.OrdinalIgnoreCase);

    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private sealed class StoredAppearance
    {
        public int SchemaVersion { get; set; }
        public string Theme { get; set; } = "clircs";
        public bool? ShowHosts { get; set; }
        public bool StripCodes { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? JoinHostmasks { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? PartHostmasks { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? QuitHostmasks { get; set; }
        public bool AutoRejoinOnKick { get; set; }
        public string? DefaultKickMessage { get; set; }
        public string? DefaultQuitMessage { get; set; }
        public bool OnJoinUsers { get; set; } = true;
        public bool OnJoinTopic { get; set; } = true;
        public bool OnJoinCreated { get; set; } = true;
        public bool OnJoinSync { get; set; } = true;
        public bool OnJoinModes { get; set; }
        public bool FloodControl { get; set; } = true;
        public bool HighlightNickname { get; set; } = true;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? HighlightExpression { get; set; }
        public bool LagMeter { get; set; } = true;
        public bool StatusTls { get; set; } = true;
        public bool StatusChannelModes { get; set; } = true;
        public bool StatusUserModes { get; set; } = true;
        public bool StatusBouncer { get; set; } = true;
        public bool StatusTotals { get; set; } = true;
        public bool DateChange { get; set; } = true;
        public bool Startup { get; set; } = true;
        public string DefaultBanmask { get; set; } = "host";
        public string? Nickname { get; set; }
        public string? AlternateNickname { get; set; }
        public string? Username { get; set; }
        public string? RealName { get; set; }
        public string? UserModes { get; set; } = "+i";
        public bool CloneDetection { get; set; } = true;
        public bool NetworkReconnect { get; set; } = true;
        public bool KillReconnect { get; set; }
        public int ReconnectLimit { get; set; } = 100;
        public bool AwayLogging { get; set; }
        public string DccAddress { get; set; } = "auto";
        public string DccPorts { get; set; } = "random";
        public string? DccDownloads { get; set; }
        public bool XdccAuto { get; set; }
        public bool AuthSchat { get; set; }
        public bool AuthSsend { get; set; }
        public string AwayMessage { get; set; } = "away";
        public Dictionary<string, string> OutputRoutes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
