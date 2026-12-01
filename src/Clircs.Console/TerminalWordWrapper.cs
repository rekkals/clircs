using System.Globalization;

namespace Clircs.ConsoleClient;

internal sealed record WrappedTerminalLine(string Leading, string Text, int TextOffset);

internal static class TerminalWordWrapper
{
    public static IReadOnlyList<WrappedTerminalLine> Wrap(
        string leading,
        string text,
        int width,
        TerminalWidthMode widthMode = TerminalWidthMode.Graphemes)
        => Wrap(leading, string.Empty, text, width, widthMode);

    public static IReadOnlyList<WrappedTerminalLine> Wrap(
        string leading,
        string continuationLeading,
        string text,
        int width,
        TerminalWidthMode widthMode = TerminalWidthMode.Graphemes,
        bool preserveWhitespace = false)
    {
        leading ??= string.Empty;
        continuationLeading ??= string.Empty;
        text ??= string.Empty;

        var lineWidth = Math.Max(2, width - 1);
        var firstAvailable = Math.Max(1, lineWidth - TerminalText.MeasureColumns(leading, widthMode));
        var continuationAvailable =
            Math.Max(1, lineWidth - TerminalText.MeasureColumns(continuationLeading, widthMode));
        var lines = new List<WrappedTerminalLine>();
        IReadOnlyList<TerminalHyperlinkSpan>? links = null;

        var logicalStart = 0;
        while (true)
        {
            var newline = text.AsSpan(logicalStart).IndexOfAny('\r', '\n');
            var logicalEnd = newline < 0 ? text.Length : logicalStart + newline;
            var start = logicalStart;

            do
            {
                var first = lines.Count == 0;
                var lineLeading = first ? leading : continuationLeading;
                var available = first ? firstAvailable : continuationAvailable;
                var remaining = text.AsSpan(start, logicalEnd - start);
                var (fittedLength, trimmedLength, wordBreak, wordLength) = FitRow(remaining, available, widthMode);

                if (fittedLength == remaining.Length)
                {
                    lines.Add(new WrappedTerminalLine(lineLeading, text[start..logicalEnd], start));
                    break;
                }

                if (fittedLength == 0)
                {
                    if (first && continuationAvailable > available)
                    {
                        lines.Add(new WrappedTerminalLine(lineLeading, string.Empty, start));
                        continue;
                    }

                    // A fixed indent can leave too little room even on a fresh row.
                    // Consume one whole grapheme so wrapping still makes progress.
                    fittedLength = StringInfo.GetNextTextElementLength(remaining);
                    trimmedLength = fittedLength;
                }

                var next = start + fittedLength;
                var textLength = preserveWhitespace ? fittedLength : trimmedLength;
                if (wordBreak > 0 &&
                    !(links ??= TerminalHyperlinkDetector.Find(text)).Any(
                        link => link.Start < next && link.Start + link.Length > next))
                {
                    textLength = preserveWhitespace ? wordBreak + 1 : wordLength;
                    next = start + (preserveWhitespace ? textLength : wordBreak);
                }

                lines.Add(new WrappedTerminalLine(lineLeading, text.Substring(start, textLength), start));
                start = preserveWhitespace ? next : SkipWrapWhitespace(text, next, logicalEnd);
            } while (start < logicalEnd);

            if (logicalEnd == text.Length) break;

            logicalStart = logicalEnd + 1;
            if (text[logicalEnd] == '\r' && logicalStart < text.Length && text[logicalStart] == '\n')
            {
                logicalStart++;
            }
        }

        return lines;
    }

    private static (int FittedLength, int TrimmedLength, int WordBreak, int WordLength) FitRow(
        ReadOnlySpan<char> text,
        int available,
        TerminalWidthMode widthMode)
    {
        var length = 0;
        var columns = 0;
        var trimmedLength = 0;
        var wordBreak = -1;
        var wordLength = 0;

        while (length < text.Length)
        {
            var graphemeLength = StringInfo.GetNextTextElementLength(text[length..]);
            var grapheme = text.Slice(length, graphemeLength);
            var graphemeColumns = grapheme[0] == '\t' ? 1 : TerminalText.MeasureGrapheme(grapheme, widthMode);
            if (columns + graphemeColumns > available) break;

            if (grapheme.Length == 1 && grapheme[0] == ' ')
            {
                wordBreak = length;
                wordLength = trimmedLength;
            }

            length += graphemeLength;
            columns += graphemeColumns;
            if (!grapheme.IsWhiteSpace()) trimmedLength = length;
        }

        return (length, trimmedLength, wordBreak, wordLength);
    }

    private static int SkipWrapWhitespace(string text, int start, int end)
    {
        while (start < end)
        {
            var graphemeLength = StringInfo.GetNextTextElementLength(text.AsSpan(start, end - start));
            if (!text.AsSpan(start, graphemeLength).IsWhiteSpace()) break;
            start += graphemeLength;
        }

        return start;
    }
}
