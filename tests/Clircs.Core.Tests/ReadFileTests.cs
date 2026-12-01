using System.Text;
using Clircs.Infrastructure;
using Clircs.Sessions;

namespace Clircs.Core.Tests;

internal static class ReadFileTests
{
    public static void Register(TestSuite suite)
    {
        suite.Add("read checks the whole requested range before yielding", RangeIsCheckedBeforeOutputAsync);
        suite.Add("read rejects invalid UTF-8 on the offending line", InvalidUtf8FailsAsync);
        suite.Add("read accepts the line limit and rejects the next byte", OversizedLineFailsAsync);
        suite.Add("read playback preserves a literal comma after an IRC color", PlaybackPreservesLiteralComma);
    }

    private static async ValueTask RangeIsCheckedBeforeOutputAsync()
    {
        var path = Path.GetTempFileName();
        try
        {
            // With the BOM skipped, the first CR lands at the end of a reader chunk.
            File.WriteAllText(
                path, new string('x', 4095) + "\r\n\r\nlast.", new UTF8Encoding(true));

            await using var shortRange = Utf8TextFile.ReadLinesAsync(path, (2, 4)).GetAsyncEnumerator();
            var error = await Assert.ThrowsAsync<IOException>(() => shortRange.MoveNextAsync().AsTask());
            Assert.True(error.Message.Contains("contains 3 lines", StringComparison.Ordinal));

            var rows = new List<(long Number, string Text)>();
            await foreach (var row in Utf8TextFile.ReadLinesAsync(path, (2, 3)))
            {
                rows.Add(row);
            }

            Assert.True(rows.SequenceEqual([(2L, ""), (3L, "last.")]));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static async ValueTask InvalidUtf8FailsAsync()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, [0x61, 0x0A, 0xC3, 0x28]);
            await using var reader = Utf8TextFile.ReadLinesAsync(path, null).GetAsyncEnumerator();
            Assert.True(await reader.MoveNextAsync());
            Assert.Equal((1L, "a"), reader.Current);

            var error = await Assert.ThrowsAsync<IOException>(() => reader.MoveNextAsync().AsTask());
            Assert.True(error.Message.Contains("Invalid UTF-8 on line 2", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static async ValueTask OversizedLineFailsAsync()
    {
        var path = Path.GetTempFileName();
        try
        {
            var atLimit = new string('x', Utf8TextFile.MaximumLineBytes);
            File.WriteAllText(path, atLimit + "\n" + atLimit + "x");
            await using var reader = Utf8TextFile.ReadLinesAsync(path, null).GetAsyncEnumerator();
            Assert.True(await reader.MoveNextAsync());
            Assert.Equal(atLimit, reader.Current.Text);

            var error = await Assert.ThrowsAsync<IOException>(() => reader.MoveNextAsync().AsTask());
            Assert.True(error.Message.Contains("64 KiB line limit", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void PlaybackPreservesLiteralComma()
    {
        var filtered = IrcTextSegmenter.FilterPlaybackText("\u000304,\u001b12");
        var formatted = IrcTextFormatting.Parse(filtered);
        Assert.False(filtered.Contains('\u001b'));
        Assert.Equal(",12", formatted.PlainText);
        Assert.Equal(4, formatted.Runs.Single().Style.Foreground ?? -1);
    }
}
