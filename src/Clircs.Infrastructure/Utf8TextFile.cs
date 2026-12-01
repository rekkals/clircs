using System.Runtime.CompilerServices;
using System.Text;

namespace Clircs.Infrastructure;

public static class Utf8TextFile
{
    public const int MaximumLineBytes = 64 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private const int MaximumTextBytes = 1024 * 1024;

    private static ReadOnlySpan<byte> Utf8Preamble => "\uFEFF"u8;

    public static string ReadText(string path)
    {
        using var file = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        var length = file.Length;
        if (length > MaximumTextBytes)
        {
            throw TextLimitExceeded(path);
        }

        using var contents = new MemoryStream((int)length);
        Span<byte> chunk = stackalloc byte[4096];
        while (true)
        {
            var remaining = MaximumTextBytes - (int)contents.Length;
            var count = file.Read(chunk[..Math.Min(chunk.Length, remaining + 1)]);
            if (count > remaining)
            {
                throw TextLimitExceeded(path);
            }

            if (count == 0) break;
            contents.Write(chunk[..count]);
        }

        var bytes = contents.GetBuffer().AsSpan(0, (int)contents.Length);
        if (bytes.StartsWith(Utf8Preamble))
        {
            bytes = bytes[Utf8Preamble.Length..];
        }

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException exception)
        {
            throw new IOException($"Invalid UTF-8 in '{path}'.", exception);
        }
    }

    private static IOException TextLimitExceeded(string path) =>
        new($"File '{path}' exceeds the 1 MiB read limit.");

    public static async IAsyncEnumerable<(long Number, string Text)> ReadLinesAsync(
        string path,
        (long Start, long End)? range,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var file = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        var fileLength = file.Length;
        var preamble = new byte[Utf8Preamble.Length];
        var contentStart = 0;
        if (fileLength >= preamble.Length &&
            await file.ReadAtLeastAsync(preamble, preamble.Length, false, cancellationToken)
                .ConfigureAwait(false) == preamble.Length &&
            preamble.AsSpan().SequenceEqual(Utf8Preamble))
        {
            contentStart = preamble.Length;
        }

        var reader = new LineReader(file, fileLength);
        reader.Reset(contentStart);

        if (range is { } selection)
        {
            var found = 0L;
            while (found < selection.End &&
                   await reader.ReadNextAsync(null, found + 1, cancellationToken)
                       .ConfigureAwait(false) >= 0)
            {
                found++;
            }

            if (found < selection.End)
            {
                var requested = selection.Start == selection.End
                    ? $"line {selection.Start}"
                    : $"lines {selection.Start}-{selection.End}";
                throw new IOException(
                    $"Requested {requested} from '{path}', which contains {found} lines.");
            }

            reader.Reset(contentStart);
        }

        var bytes = new byte[MaximumLineBytes];
        var first = range?.Start ?? 1L;
        for (var number = 1L; ; number++)
        {
            var selected = number >= first;
            var length = await reader.ReadNextAsync(
                selected ? bytes : null,
                number,
                cancellationToken).ConfigureAwait(false);

            if (length < 0) yield break;
            if (!selected) continue;

            string text;
            try
            {
                text = StrictUtf8.GetString(bytes, 0, length);
            }
            catch (DecoderFallbackException exception)
            {
                throw new IOException($"Invalid UTF-8 on line {number} of '{path}'.", exception);
            }

            yield return (number, text);
            if (number == range?.End) yield break;
        }
    }

    private sealed class LineReader(FileStream file, long fileLength)
    {
        private readonly byte[] _buffer = new byte[4096];
        private int _offset;
        private int _count;
        private bool _skipLineFeed;

        public void Reset(long position)
        {
            file.Position = position;
            _offset = 0;
            _count = 0;
            _skipLineFeed = false;
        }

        public async ValueTask<int> ReadNextAsync(
            byte[]? destination,
            long lineNumber,
            CancellationToken cancellationToken)
        {
            var length = 0;
            var sawContent = false;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_offset == _count && !await FillAsync(cancellationToken).ConfigureAwait(false))
                {
                    return sawContent ? length : -1;
                }

                if (_skipLineFeed)
                {
                    _skipLineFeed = false;
                    if (_buffer[_offset] == (byte)'\n')
                    {
                        _offset++;
                        continue;
                    }
                }

                var available = _count - _offset;
                var separator = _buffer.AsSpan(_offset, available).IndexOfAny((byte)'\r', (byte)'\n');
                var count = separator < 0 ? available : separator;

                if (destination is not null)
                {
                    if (count > destination.Length - length)
                    {
                        throw new IOException(
                            $"Line {lineNumber} of '{file.Name}' exceeds the 64 KiB line limit.");
                    }

                    Array.Copy(_buffer, _offset, destination, length, count);
                    length += count;
                }

                _offset += count;
                if (separator >= 0)
                {
                    _skipLineFeed = _buffer[_offset++] == (byte)'\r';
                    return length;
                }

                sawContent = true;
            }
        }

        private async ValueTask<bool> FillAsync(CancellationToken cancellationToken)
        {
            var remaining = fileLength - file.Position;
            if (remaining <= 0) return false;

            var count = (int)Math.Min(_buffer.Length, remaining);
            _count = await file.ReadAsync(_buffer.AsMemory(0, count), cancellationToken)
                .ConfigureAwait(false);
            if (_count == 0)
            {
                throw new IOException($"File '{file.Name}' was shortened during the read.");
            }

            _offset = 0;
            return true;
        }
    }
}
