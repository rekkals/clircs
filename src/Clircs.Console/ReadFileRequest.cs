using System.Globalization;
using Clircs.Commands;

namespace Clircs.ConsoleClient;

internal sealed record ReadFileRequest(
    string FilePath,
    bool Say,
    (long Start, long End)? Lines,
    int DelayMilliseconds)
{
    private const string Usage =
        "/read <file> [--say] [--lines <number|start-end>] [--delay <milliseconds>]";

    internal static ReadFileRequest Parse(IReadOnlyList<string> arguments, string textDirectory)
    {
        if (arguments.Count == 0 ||
            string.IsNullOrWhiteSpace(arguments[0]) ||
            arguments[0].StartsWith("--", StringComparison.Ordinal))
        {
            throw new CommandLineException($"Usage: {Usage}");
        }

        var say = false;
        (long Start, long End)? lines = null;
        int? delay = null;

        for (var index = 1; index < arguments.Count; index++)
        {
            var option = arguments[index];
            switch (option.ToLowerInvariant())
            {
                case "--say" when !say:
                    say = true;
                    break;

                case "--lines" when lines is null:
                    if (++index >= arguments.Count)
                    {
                        throw new CommandLineException("--lines requires a line number or inclusive range.");
                    }

                    lines = ParseLines(arguments[index]);
                    break;

                case "--delay" when delay is null:
                    if (++index >= arguments.Count ||
                        !int.TryParse(
                            arguments[index],
                            NumberStyles.None,
                            CultureInfo.InvariantCulture,
                            out var milliseconds))
                    {
                        throw new CommandLineException(
                            "--delay requires a whole number of milliseconds from 0 to 2147483647.");
                    }

                    delay = milliseconds;
                    break;

                case "--say":
                case "--lines":
                case "--delay":
                    throw new CommandLineException($"{option} can only be specified once.");

                default:
                    throw new CommandLineException($"Unknown /read option or argument '{option}'.");
            }
        }

        try
        {
            var expandedPath = Environment.ExpandEnvironmentVariables(arguments[0]);
            ArgumentException.ThrowIfNullOrWhiteSpace(expandedPath);
            var path = Path.GetFullPath(expandedPath, textDirectory);
            return new ReadFileRequest(path, say, lines, delay ?? 0);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or IOException)
        {
            throw new CommandLineException(
                $"Could not resolve /read file '{arguments[0]}'. {exception.Message}");
        }
    }

    private static (long Start, long End) ParseLines(string value)
    {
        var separator = value.IndexOf('-');
        var startText = separator < 0 ? value.AsSpan() : value.AsSpan(0, separator);
        var endText = separator < 0 ? startText : value.AsSpan(separator + 1);

        if (!long.TryParse(startText, NumberStyles.None, CultureInfo.InvariantCulture, out var start) ||
            !long.TryParse(endText, NumberStyles.None, CultureInfo.InvariantCulture, out var end) ||
            start < 1 || end < start)
        {
            throw new CommandLineException(
                "--lines requires a positive line number or an ascending inclusive range.");
        }

        return (start, end);
    }
}
