using System.Security.Cryptography;
using Clircs.Infrastructure;
using Clircs.Protocol;
using Clircs.Sessions;

namespace Clircs.ConsoleClient;

internal sealed partial class ClientApplication
{
    private bool HasFishChannelKey(IrcNetworkSession session, string channel)
    {
        if (_fishKeys.LoadError is not null || ProfileIdFor(session) is not { } profileId)
        {
            return false;
        }

        try
        {
            return _fishKeys.HasKey(profileId, channel, session.State.CaseMapping);
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private IReadOnlyList<IrcOutgoingChatSegment>? PrepareFishChat(
        IrcNetworkSession session,
        string target,
        int maximumWireBytes,
        Func<int, IReadOnlyList<string>> splitText)
    {
        if (ProfileIdFor(session) is not { } profileId)
        {
            return null;
        }

        var caseMapping = session.State.CaseMapping;
        FishKey? key;
        try
        {
            if (target.Contains(','))
            {
                foreach (var recipient in target.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var keyTarget = session.Features.NormalizeMessageTarget(recipient);
                    if (_fishKeys.HasKey(profileId, keyTarget, caseMapping))
                    {
                        throw new IrcProtocolException(
                            $"{keyTarget} has a FiSH key. Send to each target separately.");
                    }
                }

                return null;
            }

            var singleTarget = session.Features.NormalizeMessageTarget(target);
            key = _fishKeys.Get(profileId, singleTarget, caseMapping);
        }
        catch (InvalidDataException exception)
        {
            throw new IrcProtocolException(exception.Message);
        }

        if (key is null)
        {
            return null;
        }

        try
        {
            var maximumPlaintextBytes = FishCodec.MaximumPlaintextBytes(key.Mode, maximumWireBytes);
            var segments = splitText(maximumPlaintextBytes);
            var prepared = new List<IrcOutgoingChatSegment>(segments.Count);
            foreach (var plainText in segments)
            {
                var wireText = key.Mode == FishMode.Cbc
                    ? FishCodec.EncryptCbc(plainText, key.Key)
                    : FishCodec.EncryptEcb(plainText, key.Key);

                prepared.Add(new IrcOutgoingChatSegment(plainText, wireText, IsFishEncrypted: true));
            }

            return prepared;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key.Key);
        }
    }

    private string? DecryptFishChat(IrcNetworkSession session, IrcMessage message)
    {
        const string actionPrefix = "\u0001ACTION ";

        var wireText = message.Parameters[1];
        var wrappedAction = wireText.StartsWith(actionPrefix, StringComparison.OrdinalIgnoreCase) &&
            wireText.EndsWith('\u0001');
        var payload = wrappedAction ? wireText[actionPrefix.Length..^1] : wireText;
        if (!payload.StartsWith("+OK ", StringComparison.Ordinal) ||
            ProfileIdFor(session) is not { } profileId)
        {
            return null;
        }

        var caseMapping = session.State.CaseMapping;
        var keyTarget = session.Features.NormalizeMessageTarget(message.Parameters[0]);
        if (!session.Features.IsChannel(keyTarget))
        {
            var sender = IrcSessionProcessor.NickFromPrefix(message.Prefix);
            if (!new IrcNameComparer(caseMapping).Equals(sender, session.CurrentNickname))
            {
                keyTarget = sender;
            }
        }

        if (string.IsNullOrWhiteSpace(keyTarget))
        {
            return null;
        }

        FishKey? key;
        try
        {
            key = _fishKeys.Get(profileId, keyTarget, caseMapping);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        if (key is null)
        {
            return null;
        }

        try
        {
            payload = payload.TrimEnd(' ');
            if (!FishCodec.TryDecryptCbc(payload, key.Key, out var text) &&
                !FishCodec.TryDecryptEcb(payload, key.Key, out text))
            {
                return null;
            }

            if (!text.Contains('\u0001'))
            {
                return wrappedAction ? $"{actionPrefix}{text}\u0001" : text;
            }

            // Some peers encrypt the entire ACTION frame.
            if (!wrappedAction &&
                text.StartsWith(actionPrefix, StringComparison.OrdinalIgnoreCase) &&
                text.EndsWith('\u0001') &&
                !text.AsSpan(1, text.Length - 2).Contains('\u0001'))
            {
                return text;
            }

            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key.Key);
        }
    }
}
