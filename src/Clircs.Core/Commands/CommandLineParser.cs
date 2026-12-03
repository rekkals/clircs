using System.Collections.ObjectModel;
using System.Text;

namespace Clircs.Commands;

public abstract record ParsedInput;

public sealed record ChatInput(string Text) : ParsedInput;

public sealed record CommandInput(string Name, IReadOnlyList<string> Arguments, string RawArguments) : ParsedInput;

public static class CommandLineParser
{
    public static ParsedInput Parse(
        string input,
        Func<string, CommandArgumentMode>? resolveArgumentMode = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!input.StartsWith('/'))
        {
            return new ChatInput(input);
        }

        if (input.StartsWith("//", StringComparison.Ordinal))
        {
            return new ChatInput(input[1..]);
        }

        var content = input[1..].TrimStart();
        if (content.Length == 0)
        {
            throw new CommandLineException("A slash must be followed by a command name.");
        }

        var nameEnd = 0;
        while (nameEnd < content.Length && !char.IsWhiteSpace(content[nameEnd])) nameEnd++;

        var name = NormalizeName(content[..nameEnd]);
        if (nameEnd == content.Length)
        {
            return new CommandInput(name, Array.Empty<string>(), string.Empty);
        }

        var argumentMode = resolveArgumentMode?.Invoke(name)
            ?? CommandArgumentMode.Tokenized;
        if (!Enum.IsDefined(argumentMode))
        {
            throw new ArgumentOutOfRangeException(nameof(resolveArgumentMode));
        }

        var rawArguments = content[(nameEnd + 1)..];
        string[] arguments;
        if (argumentMode == CommandArgumentMode.Text)
        {
            arguments = rawArguments.Length == 0 ? [] : [rawArguments];
        }
        else
        {
            rawArguments = rawArguments.TrimStart();
            arguments = Tokenize(rawArguments);
        }

        return new CommandInput(
            name,
            new ReadOnlyCollection<string>(arguments),
            rawArguments);
    }

    public static string NormalizeName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var normalized = name.TrimStart('/').ToLowerInvariant();
        if (normalized.Length == 0 || normalized.Any(char.IsWhiteSpace))
        {
            throw new CommandLineException("A command name must be one token.");
        }

        return normalized;
    }

    public static string? ReadArgument(
        string text,
        out string remainder,
        string? allowedInitialCharacters = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        var offset = 0;
        var argument = ReadArgument(text, ref offset, allowedInitialCharacters);
        remainder = argument is null && allowedInitialCharacters is not null
            ? text
            : text[offset..].TrimStart();
        return argument;
    }

    private static string[] Tokenize(string rawArguments)
    {
        if (rawArguments.Length == 0)
        {
            return [];
        }

        var tokens = new List<string>();
        var offset = 0;
        while (ReadArgument(rawArguments, ref offset) is { } argument)
        {
            tokens.Add(argument);
        }

        return tokens.ToArray();
    }

    private static string? ReadArgument(
        string text,
        ref int offset,
        string? allowedInitialCharacters = null)
    {
        while (offset < text.Length && char.IsWhiteSpace(text[offset]))
        {
            offset++;
        }

        if (offset == text.Length)
        {
            return null;
        }

        var token = new StringBuilder();
        var quoted = false;
        for (; offset < text.Length; offset++)
        {
            var character = text[offset];

            if (character == '\\' && quoted && offset + 1 < text.Length &&
                text[offset + 1] is '\\' or '"')
            {
                character = text[++offset];
            }
            else if (character == '"')
            {
                quoted = !quoted;
                continue;
            }
            else if (char.IsWhiteSpace(character) && !quoted)
            {
                break;
            }

            if (allowedInitialCharacters is not null && token.Length == 0 &&
                !allowedInitialCharacters.Contains(character))
            {
                return null;
            }

            token.Append(character);
        }

        if (allowedInitialCharacters is not null && token.Length == 0)
        {
            return null;
        }

        if (quoted)
        {
            throw new CommandLineException("The command contains an unfinished quoted argument.");
        }

        return token.ToString();
    }
}

public sealed class CommandLineException : Exception
{
    public CommandLineException(string message)
        : base(message)
    {
    }
}
