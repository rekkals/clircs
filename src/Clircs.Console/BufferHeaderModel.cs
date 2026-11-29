using Clircs.Sessions;

namespace Clircs.ConsoleClient;

internal sealed record BufferHeaderItem(string Text, int Priority, int MinimumWidth);

internal sealed record BufferHeaderModel(
    string? Primary,
    IReadOnlyList<BufferHeaderItem> Auxiliary,
    IrcFormattedText? FormattedPrimary = null)
{
    public bool IsEmpty => string.IsNullOrWhiteSpace(Primary) && Auxiliary.Count == 0;
}

internal sealed record BufferHeaderLayout(
    string Text,
    int PaddingColumns,
    IrcFormattedText? FormattedPrimary,
    int PrimaryOffset,
    int StyledLength);

internal static class BufferHeaderComposer
{
    public static BufferHeaderLayout? Compose(
        BufferHeaderModel model,
        int width,
        string separator = " | ",
        TerminalWidthMode widthMode = TerminalWidthMode.Graphemes)
    {
        width = Math.Max(1, width);
        separator = string.IsNullOrEmpty(separator) ? " | " : separator;

        var plainPrimary = model.Primary is { } rawPrimary
            ? model.FormattedPrimary?.PlainText ?? TerminalTextSanitizer.Sanitize(rawPrimary)
            : string.Empty;
        var trimmedStart = plainPrimary.AsSpan().TrimStart();
        var primaryOffset = plainPrimary.Length - trimmedStart.Length;
        var primary = trimmedStart.TrimEnd().ToString();
        var items = model.Auxiliary
            .Select(item => item with { Text = TerminalTextSanitizer.Sanitize(item.Text).Trim() })
            .Where(item => item.Text.Length > 0)
            .OrderByDescending(item => item.Priority)
            .ToList();

        var auxiliary = FitAuxiliary(items, width, primary.Length > 0, separator, widthMode);
        if (primary.Length == 0)
        {
            return CreateLayout(Clip(auxiliary, width, widthMode).Text, 0);
        }
        if (auxiliary.Length == 0)
        {
            return PrimaryOnly();
        }

        var primaryColumns = TerminalText.MeasureColumns(primary, widthMode);
        var auxiliaryColumns = TerminalText.MeasureColumns(auxiliary, widthMode);
        var separatorColumns = TerminalText.MeasureColumns(separator, widthMode);
        if (primaryColumns + separatorColumns + auxiliaryColumns <= width)
        {
            return CreateLayout(primary + separator + auxiliary, primary.Length);
        }

        var itemMinimum = Math.Min(width / 2, Math.Max(8, items[0].MinimumWidth));
        var auxiliaryWidth = Math.Min(auxiliaryColumns, Math.Max(itemMinimum, width / 3));
        auxiliaryWidth = Math.Min(auxiliaryWidth, Math.Max(0, width - separatorColumns - 8));

        var (visibleAuxiliary, _) = Clip(auxiliary, auxiliaryWidth, widthMode);
        if (visibleAuxiliary.Length == 0)
        {
            return PrimaryOnly();
        }

        var primaryWidth = width - separatorColumns - auxiliaryWidth;
        var (visiblePrimary, primaryLength) = Clip(primary, primaryWidth, widthMode);
        return CreateLayout(visiblePrimary + separator + visibleAuxiliary, primaryLength);

        BufferHeaderLayout? PrimaryOnly()
        {
            var clipped = Clip(primary, width, widthMode);
            return CreateLayout(clipped.Text, clipped.SourceLength);
        }

        BufferHeaderLayout? CreateLayout(string text, int primaryLength)
        {
            if (text.Length == 0) return null;

            var formatted = primaryLength > 0 ? model.FormattedPrimary : null;
            return new BufferHeaderLayout(
                text,
                Math.Max(0, width - TerminalText.MeasureColumns(text, widthMode)),
                formatted,
                primaryOffset,
                formatted is null ? 0 : primaryLength);
        }
    }

    private static string FitAuxiliary(
        List<BufferHeaderItem> items,
        int width,
        bool hasPrimary,
        string separator,
        TerminalWidthMode widthMode)
    {
        while (items.Count > 1)
        {
            var joined = string.Join(separator, items.Select(item => item.Text));
            var reserved = hasPrimary ? Math.Max(8, width / 3) : 0;
            if (TerminalText.MeasureColumns(joined, widthMode) + reserved <= width)
            {
                return joined;
            }
            items.RemoveAt(items.Count - 1);
        }
        return items.Count == 0 ? string.Empty : items[0].Text;
    }

    private static (string Text, int SourceLength) Clip(string text, int width, TerminalWidthMode widthMode)
    {
        if (width <= 0) return (string.Empty, 0);

        var fit = TerminalText.FitPrefix(text, width, widthMode);
        if (fit.Length == text.Length || width <= 3)
        {
            return (text[..fit.Length], fit.Length);
        }

        fit = TerminalText.FitPrefix(text, width - 3, widthMode);
        return (text[..fit.Length] + "...", fit.Length);
    }
}
