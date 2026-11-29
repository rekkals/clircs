using System.Globalization;

namespace Clircs.ConsoleClient;

internal sealed record InputLineLayout(
    string Prompt,
    string Text,
    int ViewStart,
    int CursorColumn,
    int PaddingColumns);

internal static class InputLineLayouter
{
    public static InputLineLayout Calculate(
        string prompt,
        string input,
        int cursor,
        int width,
        int previousViewStart,
        TerminalWidthMode widthMode = TerminalWidthMode.Graphemes)
    {
        prompt ??= string.Empty;
        input ??= string.Empty;
        width = Math.Max(2, width);

        var (promptLength, promptColumns) = TerminalText.FitPrefix(prompt.AsSpan(), width - 2, widthMode);
        var available = width - 1 - promptColumns;
        var text = input.AsSpan();

        cursor = TerminalText.GraphemeBoundaryAtOrAfter(text, cursor);
        var start = TerminalText.GraphemeAt(text, Math.Min(previousViewStart, cursor)).Start;
        var startColumn = TerminalText.MeasureColumns(text[..start], widthMode);
        var cursorColumn = startColumn + TerminalText.MeasureColumns(text[start..cursor], widthMode);
        var inputColumns = cursorColumn + TerminalText.MeasureColumns(text[cursor..], widthMode);
        var desiredStartColumn = Math.Clamp(
            startColumn,
            Math.Max(0, cursorColumn - available),
            Math.Max(0, inputColumns - available));

        if (startColumn > desiredStartColumn)
        {
            start = 0;
            startColumn = 0;
        }

        while (startColumn < desiredStartColumn)
        {
            var graphemeLength = StringInfo.GetNextTextElementLength(text[start..]);
            startColumn += TerminalText.MeasureGrapheme(text.Slice(start, graphemeLength), widthMode);
            start += graphemeLength;
        }

        var (visibleLength, visibleColumns) = TerminalText.FitPrefix(text[start..], available, widthMode);
        return new InputLineLayout(
            prompt[..promptLength],
            input.Substring(start, visibleLength),
            start,
            promptColumns + cursorColumn - startColumn,
            available - visibleColumns);
    }
}
