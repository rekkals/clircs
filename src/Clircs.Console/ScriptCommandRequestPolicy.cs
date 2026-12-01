using Clircs.Commands;

namespace Clircs.ConsoleClient;

internal static class ScriptCommandRequestPolicy
{
    private static readonly HashSet<string> AllowedCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "nick",
        "away",
        "back",

        "msg",
        "notice",
        "say",
        "me",
        "describe",
        "ame",
        "amsg",
        "ctcp",
        "sv",
        "time",

        "join",
        "part",
        "cycle",
        "invite",
        "topic",
        "rt",
        "mode",
        "op",
        "deop",
        "voice",
        "devoice",
        "kick",
        "ban",
        "kickban",
        "tban",
        "mop",
        "mdop",
        "mv",
        "mdv",
        "mmode",
        "banlist",
        "exceptlist",
        "invitelist",
        "quietlist",
        "unban",
        "clearbans",
        "appendtopic",
        "cleartopic",

        "accept",
        "umop",
        "umdop",
        "umv",
        "umdv",
        "filterkick",
        "filterkickban",
        "findnickkick",
        "kicknonops",
        "cop",
        "cban",
        "ckick",
        "ckb",
        "massinvite",
        "inviteall",
        "wall",
        "wallmsg",
        "voicenotice",
        "voicemsg",
        "nonopnotice",
        "nonopmsg",
        "userwall",

        "names",
        "who",
        "ircops",
        "whois",
        "iwhois",
        "whowas",
        "motd",
        "links",
        "list",

        "nickserv",
        "chanserv",
        "memoserv",
        "operserv",
        "hostserv",
        "botserv",
        "limitserv"
    };

    public static bool IsAllowed(
        CommandRegistry commands,
        CommandInput command,
        bool allowRaw = false,
        bool allowRead = false)
    {
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(command);

        if (!commands.TryResolve(command.Name, out var definition))
        {
            return false;
        }

        return definition.Name switch
        {
            "raw" => allowRaw,
            "read" => allowRead,
            _ => AllowedCommands.Contains(definition.Name)
        };
    }
}
