namespace Clircs.Sessions;

public readonly record struct IrcOutgoingChatSegment(
    string PlainText,
    string WireText,
    bool IsFishEncrypted = false);

public delegate IReadOnlyList<IrcOutgoingChatSegment>? IrcOutgoingChatPreparation(
    IrcNetworkSession session,
    string target,
    int maximumWireBytes,
    Func<int, IReadOnlyList<string>> splitText);
