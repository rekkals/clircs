using Clircs.ConsoleClient;
using Clircs.Identity;
using Clircs.Infrastructure;
using Clircs.Protocol;
using Clircs.Users;

namespace Clircs.Core.Tests;

internal static class UserDirectoryTests
{
    public static void Register(TestSuite suite)
    {
        suite.Add("network user directories persist roles masks comments and channel policy", PersistenceRoundTrip);
        suite.Add("hostmask matching uses IRC case folding and deterministic specificity", MatchingIsDeterministic);
        suite.Add("ignore entries match nicknames and wildcard addresses exactly", IgnoreEntriesMatchAndRemoveExactly);
        suite.Add("role changes accept descriptive and ircN-style shorthand", RoleChangesParse);
        suite.Add("user roles use ircN-style flag output", UserRoleOutputUsesFlags);
        suite.Add("user list rows show matching masks first", UserRowsShowMatchingMasksFirst);
        suite.Add("damaged user directories are preserved", DamagedFileIsPreserved);
    }

    private static void PersistenceRoundTrip()
    {
        using var temporary = new TemporaryDirectory();
        var profileId = NetworkProfileId.New();
        var store = new UserDirectoryStore(temporary.Path);
        var directory = new NetworkUserDirectory(profileId);
        var alice = directory.Add("Alice", "*!user@example.test", UserRole.OperatorEligible | UserRole.Sdcc);
        var certificate = new SdccPeerCertificate(
            "CN=Alice",
            new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new string('A', 64));
        alice.SetRememberedSdccCertificate(certificate);
        alice.ChangeRoles(UserRole.AutoOp | UserRole.Protected, UserRole.None, "#[ops]");
        alice.SetComment("trusted operator");
        alice.SetComment("channel owner", "#[ops]");
        var policyBan = directory.AddPolicyBan("*!*@blocked.example", ["#[ops]"], "repeat abuse");
        directory.AddIgnore("Trouble", IrcCaseMapping.Rfc1459);
        directory.AddIgnore("*!*user@*.example.test", IrcCaseMapping.Rfc1459);
        directory.AddIgnore("RelayBot", IrcCaseMapping.Rfc1459, @"^<[^>]+>\s");
        store.Save(directory);

        var loaded = store.Load(profileId);
        var reloaded = loaded.Find("alice");
        Assert.True(reloaded is not null);
        Assert.Equal(alice.Id, reloaded!.Id);
        Assert.Equal("*!user@example.test", reloaded.Hostmasks[0]);
        Assert.True(reloaded.Roles.HasFlag(UserRole.Sdcc));
        Assert.Equal(certificate, reloaded.RememberedSdccCertificate!);
        Assert.True(reloaded.EffectiveRoles("#{OPS}").HasFlag(UserRole.OperatorEligible));
        Assert.True(reloaded.EffectiveRoles("#{OPS}").HasFlag(UserRole.AutoOp));
        Assert.Equal("trusted operator", reloaded.Comment);
        Assert.Equal("channel owner", reloaded.GetChannelComment("#{OPS}")!);
        reloaded.SetComment(string.Empty, "#{OPS}");
        Assert.True(reloaded.GetChannelComment("#[ops]") is null);
        Assert.Equal(1, loaded.PolicyBans.Count);
        Assert.Equal(policyBan.Id, loaded.PolicyBans[0].Id);
        Assert.Equal(3, loaded.IgnoreEntries.Count);
        Assert.Equal("Trouble", loaded.IgnoreEntries[0].Sender);
        Assert.Equal("*!*user@*.example.test", loaded.IgnoreEntries[1].Sender);
        Assert.True(loaded.IsIgnored("RelayBot", null, null, IrcCaseMapping.Rfc1459, "<alice> hey"));
        Assert.False(loaded.IsIgnored("RelayBot", null, null, IrcCaseMapping.Rfc1459, "Connected"));
        Assert.Equal("repeat abuse", loaded.PolicyBans[0].Reason);
        reloaded.SetRememberedSdccCertificate(null);
        store.Save(loaded);

        var afterForget = store.Load(profileId).Find("alice")!;
        Assert.True(afterForget.Roles.HasFlag(UserRole.Sdcc));
        Assert.True(afterForget.RememberedSdccCertificate is null);
    }

    private static void MatchingIsDeterministic()
    {
        var directory = new NetworkUserDirectory(NetworkProfileId.New());
        var broad = directory.Add("Broad", "*!*@*.example.test");
        var exact = directory.Add("Exact", "Nick!*@staff.example.test");

        var match = directory.Match("nICK!user@staff.example.test", IrcCaseMapping.Rfc1459);
        Assert.Equal(exact, match.User!);
        Assert.Equal("Nick!*@staff.example.test", match.Hostmask!);
        Assert.False(match.Conflict);
        Assert.False(directory.Match("nobody!u@elsewhere", IrcCaseMapping.Rfc1459).User is not null);
        Assert.True(NetworkUserDirectory.WildcardMatches("#[OPS]!*@*", "#{ops}!u@h", IrcCaseMapping.Rfc1459));
        Assert.True(broad != exact);
    }

    private static void IgnoreEntriesMatchAndRemoveExactly()
    {
        var directory = new NetworkUserDirectory(NetworkProfileId.New());

        directory.AddIgnore("Trouble", IrcCaseMapping.Rfc1459);
        directory.AddIgnore("*!*user@*.example.test", IrcCaseMapping.Rfc1459);

        Assert.True(directory.IsIgnored(
            "trouble",
            username: null,
            host: null,
            IrcCaseMapping.Rfc1459));

        Assert.True(directory.IsIgnored(
            "Someone",
            "~user",
            "chat.example.test",
            IrcCaseMapping.Rfc1459));

        Assert.False(directory.IsIgnored(
            "Someone",
            "different",
            "elsewhere.test",
            IrcCaseMapping.Rfc1459));

        Assert.Throws<InvalidOperationException>(() =>
            directory.AddIgnore("trouble", IrcCaseMapping.Rfc1459));

        Assert.False(directory.RemoveIgnore(
            "Someone!~user@chat.example.test",
            IrcCaseMapping.Rfc1459));

        Assert.True(directory.IsIgnored(
            "Someone",
            "~user",
            "chat.example.test",
            IrcCaseMapping.Rfc1459));

        Assert.True(directory.RemoveIgnore(
            "*!*user@*.example.test",
            IrcCaseMapping.Rfc1459));

        Assert.False(directory.IsIgnored(
            "Someone",
            "~user",
            "chat.example.test",
            IrcCaseMapping.Rfc1459));

        const string pattern = @"^<[^>]+>\s";
        var mapping = IrcCaseMapping.Rfc1459;
        directory.AddIgnore("RelayBot", mapping, pattern);

        Assert.True(directory.IsIgnored("relaybot", null, null, mapping, "<alice> hey"));
        Assert.False(directory.IsIgnored("RelayBot", null, null, mapping, "Connected"));
        Assert.False(directory.IsIgnored("Someone", null, null, mapping, "<alice> hey"));
        Assert.False(directory.IsIgnored("RelayBot", null, null, mapping));
        Assert.False(directory.RemoveIgnore("RelayBot", mapping));
        Assert.False(directory.RemoveIgnore("RelayBot", mapping, @"^<[^>]+>\S"));
        Assert.True(directory.RemoveIgnore("relaybot", mapping, pattern));
        Assert.False(directory.IsIgnored("RelayBot", null, null, mapping, "<alice> hey"));
    }

    private static void RoleChangesParse()
    {
        var compact = UserRoleParser.ParseChanges("+oavf-k");
        Assert.True(compact.Add.HasFlag(UserRole.OperatorEligible));
        Assert.True(compact.Add.HasFlag(UserRole.AutoOp));
        Assert.True(compact.Add.HasFlag(UserRole.VoiceEligible));
        Assert.True(compact.Add.HasFlag(UserRole.AutoVoice));
        Assert.True(compact.Add.HasFlag(UserRole.Protected));
        Assert.True(compact.Remove.HasFlag(UserRole.KickOnJoin));

        var descriptive = UserRoleParser.ParseChanges("+operator+autoop-friend");
        Assert.True(descriptive.Add.HasFlag(UserRole.OperatorEligible));
        Assert.True(descriptive.Add.HasFlag(UserRole.AutoOp));
        Assert.True(descriptive.Remove.HasFlag(UserRole.Protected));
        Assert.Throws<ArgumentException>(() =>
            UserRoleParser.ParseChanges("+protected"));

        var missingSign = Assert.Throws<ArgumentException>(() =>
            UserRoleParser.ParseChanges("friend"));
        Assert.Equal("User flag changes must begin with + or -.", missingSign.Message);

        var unknownFlag = Assert.Throws<ArgumentException>(() =>
            UserRoleParser.ParseChanges("+p"));
        Assert.Equal("Unknown user flag 'p'.", unknownFlag.Message);
    }

    private static void UserRoleOutputUsesFlags()
    {
        var roles =
            UserRole.Bot |
            UserRole.OperatorEligible |
            UserRole.AutoOp |
            UserRole.VoiceEligible |
            UserRole.AutoVoice |
            UserRole.Protected |
            UserRole.Deop |
            UserRole.KickOnJoin;

        Assert.Equal("+boavfdk", UserRoleParser.FormatFlags(roles));
        Assert.Equal("none", UserRoleParser.FormatFlags(UserRole.None));
    }

    private static void UserRowsShowMatchingMasksFirst()
    {
        var user = new UserRecord(
            UserRecordId.New(),
            "rekkals",
            ["*!~rekkals@old.example", "*!~slakker@current.example"],
            UserRole.Protected);
        var rows = ClientApplication.UserRows(
            user,
            ["rekkals!~slakker@current.example"],
            IrcCaseMapping.Rfc1459);

        Assert.Equal(2, rows.Count);
        Assert.Equal("rekkals", rows[0][0]);
        Assert.Equal("*!~slakker@current.example", rows[0][1]);
        Assert.Equal("+f", rows[0][2]);
        Assert.Equal(string.Empty, rows[1][0]);
        Assert.Equal("*!~rekkals@old.example", rows[1][1]);
    }

    private static void DamagedFileIsPreserved()
    {
        using var temporary = new TemporaryDirectory();
        var profileId = NetworkProfileId.New();
        var store = new UserDirectoryStore(temporary.Path);
        var path = store.PathFor(profileId);
        File.WriteAllText(path, "{broken");

        Assert.Throws<InvalidDataException>(() => store.Load(profileId));
        Assert.Equal("{broken", File.ReadAllText(path));
    }

    internal sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"clirc-user-tests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
