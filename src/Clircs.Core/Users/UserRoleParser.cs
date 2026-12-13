namespace Clircs.Users;

public static class UserRoleParser
{
    private static readonly Dictionary<string, UserRole> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bot"] = UserRole.Bot,
        ["operator"] = UserRole.OperatorEligible,
        ["operatoreligible"] = UserRole.OperatorEligible,
        ["voice"] = UserRole.VoiceEligible,
        ["voiceeligible"] = UserRole.VoiceEligible,
        ["autoop"] = UserRole.AutoOp,
        ["autovoice"] = UserRole.AutoVoice,
        ["friend"] = UserRole.Protected,
        ["deop"] = UserRole.Deop,
        ["kickonjoin"] = UserRole.KickOnJoin,
        ["sdcc"] = UserRole.Sdcc,
    };

    public static (UserRole Add, UserRole Remove) ParseChanges(string changes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(changes);
        changes = changes.Trim();
        if (changes[0] is not ('+' or '-'))
        {
            throw new ArgumentException("User flag changes must begin with + or -.");
        }

        var add = UserRole.None;
        var remove = UserRole.None;
        var offset = 0;
        while (offset < changes.Length)
        {
            var sign = changes[offset];
            var flagsStart = offset + 1;
            var nextSign = changes.AsSpan(flagsStart).IndexOfAny('+', '-');
            var flagsEnd = nextSign < 0 ? changes.Length : flagsStart + nextSign;
            if (flagsEnd == flagsStart)
            {
                throw new ArgumentException("Each + or - must be followed by user flags.");
            }

            var roles = ParseToken(changes[flagsStart..flagsEnd]);
            if (sign == '+')
            {
                add |= roles;
                remove &= ~roles;
            }
            else
            {
                remove |= roles;
                add &= ~roles;
            }

            offset = flagsEnd;
        }

        return (add, remove);
    }

    public static string FormatFlags(UserRole roles)
    {
        var flags = new List<char>();

        if (roles.HasFlag(UserRole.Bot)) flags.Add('b');
        if (roles.HasFlag(UserRole.OperatorEligible)) flags.Add('o');
        if (roles.HasFlag(UserRole.AutoOp)) flags.Add('a');
        if (roles.HasFlag(UserRole.VoiceEligible) || roles.HasFlag(UserRole.AutoVoice)) flags.Add('v');
        if (roles.HasFlag(UserRole.Protected)) flags.Add('f');
        if (roles.HasFlag(UserRole.Deop)) flags.Add('d');
        if (roles.HasFlag(UserRole.KickOnJoin)) flags.Add('k');
        if (roles.HasFlag(UserRole.Sdcc)) flags.Add('s');

        return flags.Count == 0 ? "none" : $"+{new string([.. flags])}";
    }

    private static UserRole ParseToken(string value)
    {
        if (Names.TryGetValue(value, out var named))
        {
            return named;
        }

        var roles = UserRole.None;
        foreach (var letter in value)
        {
            roles |= letter switch
            {
                'b' => UserRole.Bot,
                'o' => UserRole.OperatorEligible,
                'v' => UserRole.VoiceEligible | UserRole.AutoVoice,
                'a' => UserRole.AutoOp,
                'f' => UserRole.Protected,
                'd' => UserRole.Deop,
                'k' => UserRole.KickOnJoin,
                's' => UserRole.Sdcc,
                _ => throw new ArgumentException($"Unknown user flag '{letter}'.")
            };
        }

        return roles;
    }
}
