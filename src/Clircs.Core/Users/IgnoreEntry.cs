using System.Text.RegularExpressions;
using Clircs.Protocol;

namespace Clircs.Users;

public sealed class IgnoreEntry
{
    private readonly Regex? _regex;

    public IgnoreEntry(string sender, string? pattern = null)
    {
        Sender = NetworkUserDirectory.ValidateIgnoreEntry(sender);
        if (pattern is null) return;
        if (pattern.Length == 0)
        {
            throw new ArgumentException("Ignore regex must not be empty.", nameof(pattern));
        }

        _regex = new Regex(
            pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, Regex.InfiniteMatchTimeout);
    }

    public string Sender { get; }
    public string? Pattern => _regex?.ToString();

    public bool HasKey(string sender, string? pattern, IrcNameComparer comparer) =>
        comparer.Equals(Sender, sender) && string.Equals(Pattern, pattern, StringComparison.Ordinal);

    internal bool MatchesText(string? text) =>
        _regex is null || (text is not null && _regex.IsMatch(text));
}
