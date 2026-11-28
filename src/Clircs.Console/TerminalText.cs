using System.Globalization;
using Wcwidth;

namespace Clircs.ConsoleClient;

internal static class TerminalText
{
    public static (int Start, int End) GraphemeAt(ReadOnlySpan<char> text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        if (offset == text.Length)
        {
            return (offset, offset);
        }

        var start = 0;
        var end = StringInfo.GetNextTextElementLength(text);
        while (offset >= end)
        {
            start = end;
            end = start + StringInfo.GetNextTextElementLength(text[start..]);
        }

        return (start, end);
    }

    public static int GraphemeBoundaryAtOrAfter(ReadOnlySpan<char> text, int offset)
    {
        var (start, end) = GraphemeAt(text, offset);
        return offset <= start ? start : end;
    }

    public static int MeasureColumns(ReadOnlySpan<char> text)
    {
        var columns = 0;
        while (!text.IsEmpty)
        {
            var length = StringInfo.GetNextTextElementLength(text);
            columns += MeasureGrapheme(text[..length]);
            text = text[length..];
        }

        return columns;
    }

    public static (int Length, int Columns) FitPrefix(ReadOnlySpan<char> text, int maximumColumns)
    {
        var length = 0;
        var columns = 0;

        while (length < text.Length)
        {
            var graphemeLength = StringInfo.GetNextTextElementLength(text[length..]);
            var graphemeColumns = MeasureGrapheme(text.Slice(length, graphemeLength));
            if (columns + graphemeColumns > maximumColumns)
            {
                break;
            }

            length += graphemeLength;
            columns += graphemeColumns;
        }

        return (length, columns);
    }

    public static int MeasureGrapheme(ReadOnlySpan<char> grapheme)
    {
        var columns = 0;
        foreach (var rune in grapheme.EnumerateRunes())
        {
            // Windows Terminal's grapheme mode treats the emoji presentation
            // selector as wide and caps each cluster at two columns.
            if (rune.Value == 0xFE0F)
            {
                return 2;
            }

            columns += Math.Max(0, UnicodeCalculator.GetWidth(rune));
            if (columns >= 2)
            {
                return 2;
            }
        }

        return columns;
    }
}
