using System.Text;
using Clircs.Commands;
using Clircs.Identity;
using Clircs.Infrastructure;
using Clircs.Protocol;
using Clircs.Sessions;
using Clircs.State;

namespace Clircs.ConsoleClient;

internal sealed partial class ClientApplication
{
    private static readonly IReadOnlyDictionary<string, string?> ReadOutputFields =
        new Dictionary<string, string?> { ["event"] = "read.output" };

    private readonly object _readQueueGate = new();
    private readonly Dictionary<BufferId, WindowReadQueue> _readQueues = [];

    private ValueTask<CommandResult> ReadFileAsync(
        CommandContext context,
        CommandInput input,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var request = ReadFileRequest.Parse(input.Arguments, _textDirectory);

        var (session, buffer) = ResolveWindowContext(context);
        if (buffer is null)
        {
            return ValueTask.FromResult(CommandResult.Failure("No originating window."));
        }

        CancellationToken? connectionToken = null;
        if (request.Say)
        {
            if (session is null || buffer.Kind is not (BufferKind.Channel or BufferKind.Query))
            {
                return ValueTask.FromResult(
                    CommandResult.Failure("/read --say requires a connected channel or query."));
            }

            connectionToken = session.CaptureOnlineConnectionToken();
            if (connectionToken is null)
            {
                return ValueTask.FromResult(CommandResult.Failure("Not connected to a server."));
            }

            if (buffer.Kind == BufferKind.Channel &&
                (!session.State.TryGetChannel(buffer.Name, out var channel) ||
                 !channel!.TryGetMember(session.CurrentNickname, out _)))
            {
                return ValueTask.FromResult(
                    CommandResult.Failure($"You are not joined to {buffer.Name}."));
            }
        }

        var job = new QueuedRead(request, connectionToken);

        var destination = new CommandContext(session?.State.Id, buffer.Id);
        lock (_readQueueGate)
        {
            if (_readQueues.TryGetValue(buffer.Id, out var queue))
            {
                queue.Pending.Enqueue(job);
                return ValueTask.FromResult(CommandResult.Success("Read queued."));
            }

            queue = new WindowReadQueue();
            queue.Pending.Enqueue(job);
            _readQueues.Add(buffer.Id, queue);
            if (!_applicationWork.TryStart(
                "/read",
                () => RunReadQueueAsync(buffer.Id, destination, queue),
                LogUnexpectedApplicationWorkFailure))
            {
                _readQueues.Remove(buffer.Id);
                return ValueTask.FromResult(CommandResult.Failure("clircs is shutting down."));
            }
        }

        return ValueTask.FromResult(CommandResult.Success());
    }

    private async Task RunReadQueueAsync(
        BufferId bufferId,
        CommandContext destination,
        WindowReadQueue queue)
    {
        try
        {
            while (true)
            {
                QueuedRead? job;
                CancellationTokenSource active;
                lock (_readQueueGate)
                {
                    if (_applicationWork.Token.IsCancellationRequested ||
                        !queue.Pending.TryDequeue(out job))
                    {
                        _readQueues.Remove(bufferId);
                        return;
                    }

                    active = job.ConnectionToken is { } connection
                        ? CancellationTokenSource.CreateLinkedTokenSource(_applicationWork.Token, connection)
                        : CancellationTokenSource.CreateLinkedTokenSource(_applicationWork.Token);
                    queue.Active = active;
                    queue.ActiveIsSend = job.ConnectionToken.HasValue;
                }

                try
                {
                    var (session, buffer) = ResolveWindowContext(destination);
                    if (buffer is null)
                    {
                        CancelWindowReads(bufferId);
                        continue;
                    }

                    await PlayReadAsync(job, destination, session, buffer, active.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (
                    active.IsCancellationRequested || job.ConnectionToken.HasValue)
                {
                    // The read was stopped or its destination closed.
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException or NotSupportedException
                        or IrcProtocolException or InvalidOperationException)
                {
                    var message = exception is FileNotFoundException or DirectoryNotFoundException
                        ? $"File not found: {job.Request.FilePath}"
                        : exception.Message;

                    _applicationEvents.Dispatch(() =>
                    {
                        if (!active.IsCancellationRequested &&
                            ResolveWindowContext(destination).Buffer is not null)
                        {
                            DisplayCommandResultCore(CommandResult.Failure(message), destination);
                        }
                    });
                }
                finally
                {
                    lock (_readQueueGate)
                    {
                        queue.Active = null;
                        queue.ActiveIsSend = false;
                        active.Dispose();
                    }
                }
            }
        }
        finally
        {
            lock (_readQueueGate)
            {
                if (_readQueues.TryGetValue(bufferId, out var current) &&
                    ReferenceEquals(current, queue))
                {
                    _readQueues.Remove(bufferId);
                }
            }
        }
    }

    private bool CancelWindowReads(BufferId bufferId)
    {
        lock (_readQueueGate)
        {
            if (!_readQueues.TryGetValue(bufferId, out var queue)) return false;

            var stopped = queue.Pending.Count > 0 ||
                queue.Active is { IsCancellationRequested: false };
            queue.Pending.Clear();
            queue.Active?.Cancel();
            return stopped;
        }
    }

    private void CancelWindowReadSends(BufferId bufferId)
    {
        lock (_readQueueGate)
        {
            if (!_readQueues.TryGetValue(bufferId, out var queue)) return;

            var localReads = queue.Pending.Where(job => !job.ConnectionToken.HasValue).ToArray();
            queue.Pending.Clear();
            foreach (var job in localReads)
            {
                queue.Pending.Enqueue(job);
            }

            if (queue.ActiveIsSend) queue.Active?.Cancel();
        }
    }

    private async Task PlayReadAsync(
        QueuedRead job,
        CommandContext destination,
        IrcNetworkSession? session,
        BufferState buffer,
        CancellationToken cancellationToken)
    {
        var request = job.Request;
        var first = true;
        await foreach (var (number, line) in Utf8TextFile.ReadLinesAsync(
            request.FilePath, request.Lines, cancellationToken).ConfigureAwait(false))
        {
            var expanded = ExpandReadTabs(line, request.FilePath, number, _presenter.WidthMode);
            if (job.ConnectionToken is { } connection)
            {
                if (session is null) return;

                await session.SendChatPlaybackLineAsync(
                    buffer,
                    expanded,
                    request.DelayMilliseconds,
                    delayBeforeFirst: !first,
                    playbackConnection: connection,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            else
            {
                if (!first && request.DelayMilliseconds > 0)
                {
                    await Task.Delay(request.DelayMilliseconds, cancellationToken).ConfigureAwait(false);
                }

                var formatted = IrcTextFormatting.Parse(expanded);
                if (!WriteLocalReadLine(destination, formatted, cancellationToken)) return;
            }

            first = false;
        }
    }

    private static string ExpandReadTabs(
        string text,
        string path,
        long lineNumber,
        TerminalWidthMode widthMode)
    {
        if (!text.Contains('\t')) return text;

        var expanded = new StringBuilder(text.Length);
        var remaining = text.AsSpan();
        var columns = 0;
        var bytes = Encoding.UTF8.GetByteCount(text);
        var tab = remaining.IndexOf('\t');
        while (tab >= 0)
        {
            var beforeTab = remaining[..tab];
            var visible = IrcTextFormatting.ToPlainText(beforeTab.ToString());
            columns += TerminalText.MeasureColumns(visible, widthMode);

            var spaces = 8 - columns % 8;
            bytes += spaces - 1;
            if (bytes > Utf8TextFile.MaximumLineBytes)
            {
                throw new IOException(
                    $"Line {lineNumber} of '{path}' exceeds the 64 KiB line limit after tab expansion.");
            }

            expanded.Append(beforeTab).Append(' ', spaces);
            columns += spaces;
            remaining = remaining[(tab + 1)..];
            tab = remaining.IndexOf('\t');
        }

        return expanded.Append(remaining).ToString();
    }

    private bool WriteLocalReadLine(
        CommandContext destination,
        IrcFormattedText formatted,
        CancellationToken cancellationToken)
    {
        var written = false;
        _applicationEvents.Dispatch(() =>
        {
            BufferState buffer;
            SessionEvent sessionEvent;
            StoredWindowEvent stored;
            lock (_windowTransactionGate)
            {
                if (cancellationToken.IsCancellationRequested ||
                    ResolveWindowContext(destination).Buffer is not { } target)
                {
                    return;
                }

                buffer = target;
                sessionEvent = new SessionEvent(
                    buffer.NetworkSessionId,
                    buffer.Id,
                    SessionEventKind.Status,
                    formatted.PlainText,
                    DateTimeOffset.Now,
                    ReadOutputFields,
                    FormattedContent: formatted);

                stored = StoreWindowEventUnsafe(
                    sessionEvent,
                    buffer.Name,
                    isReplay: false,
                    trackUnread: false,
                    assignNumber: buffer.Id != _localStatusBuffer.Id);
            }

            if (!stored.Stored) return;
            written = true;
            if (stored.IsActive && !stored.IsScrolled)
            {
                if (stored.Replaced) RedrawActiveBuffer();
                else PresentWindowEvent(sessionEvent, buffer.Name, stored.DateChange);
            }

            if (stored.IsActive) RefreshWindowChrome();
        });

        return written;
    }

    private sealed record QueuedRead(ReadFileRequest Request, CancellationToken? ConnectionToken);

    private sealed class WindowReadQueue
    {
        public Queue<QueuedRead> Pending { get; } = new();
        public CancellationTokenSource? Active { get; set; }
        public bool ActiveIsSend { get; set; }
    }
}
