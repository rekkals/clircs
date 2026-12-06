using Clircs.Identity;
using System.Diagnostics;

namespace Clircs.Networking;

internal sealed class IrcOutboundScheduler : IAsyncDisposable
{
    internal const int DefaultQueueLimit = 512;
    internal const int DefaultCriticalQueueLimit = 32;
    private const int DefaultBurstTokens = 4;
    private static readonly TimeSpan DefaultTokenInterval = TimeSpan.FromMilliseconds(750);

    private readonly IIrcTransport _transport;
    private readonly Func<bool>? _floodControlEnabled;
    private readonly List<OutboundItem>[] _queues;
    private readonly object _lifecycleGate = new();
    private readonly SemaphoreSlim _available = new(0, 1);
    private TaskCompletionSource? _queueSpaceChanged;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _writerTask;
    private readonly int _queueLimit;
    private readonly int _criticalQueueLimit;
    private readonly int _burstTokens;
    private readonly TimeSpan _tokenInterval;
    private double _availableTokens;
    private long _lastRefillTimestamp;
    private BufferId? _lastChatBufferId;
    private bool _accepting = true;
    private int _disposed;

    public IrcOutboundScheduler(
        IIrcTransport transport,
        int queueLimit = DefaultQueueLimit,
        int criticalQueueLimit = DefaultCriticalQueueLimit,
        int burstTokens = DefaultBurstTokens,
        TimeSpan? tokenInterval = null,
        Func<bool>? floodControlEnabled = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(queueLimit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(criticalQueueLimit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(burstTokens);
        _transport = transport;
        _queueLimit = queueLimit;
        _criticalQueueLimit = criticalQueueLimit;
        _burstTokens = burstTokens;
        _tokenInterval = tokenInterval ?? DefaultTokenInterval;
        if (_tokenInterval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(tokenInterval));
        _availableTokens = burstTokens;
        _lastRefillTimestamp = Stopwatch.GetTimestamp();
        _queues = Enumerable.Range(0, Enum.GetValues<IrcOutboundPriority>().Length)
            .Select(_ => new List<OutboundItem>())
            .ToArray();
        _floodControlEnabled = floodControlEnabled;
        _writerTask = Task.Run(WriteLoopAsync);
    }

    public async ValueTask EnqueueAsync(
        ReadOnlyMemory<byte> bytes,
        IrcOutboundPriority priority,
        CancellationToken cancellationToken,
        bool cancelBeforeSend = false,
        Action? beforeWrite = null,
        Action? afterWrite = null)
    {
        var completion = Enqueue(bytes, priority, cancellationToken, cancelBeforeSend, beforeWrite, afterWrite);
        var wait = cancelBeforeSend
            ? completion
            : completion.WaitAsync(cancellationToken);
        await wait.ConfigureAwait(false);
    }

    internal Task<bool> Enqueue(
        ReadOnlyMemory<byte> bytes,
        IrcOutboundPriority priority,
        CancellationToken cancellationToken,
        bool cancelBeforeSend = false,
        Action? beforeWrite = null,
        Action? afterWrite = null,
        BufferId? chatBufferId = null,
        Func<bool>? canWrite = null)
    {
        if (cancelBeforeSend) cancellationToken.ThrowIfCancellationRequested();

        lock (_lifecycleGate)
        {
            return TryEnqueueUnsafe(
                bytes,
                priority,
                cancelBeforeSend ? cancellationToken : default,
                beforeWrite,
                afterWrite,
                chatBufferId,
                canWrite)
                ?? throw new InvalidOperationException(
                    priority == IrcOutboundPriority.Critical
                        ? "The critical send queue is full"
                        : "The IRC send queue is full, so excess output was not sent");
        }
    }

    internal async Task EnqueueChatWhenSpaceAvailableAsync(
        ReadOnlyMemory<byte> bytes,
        BufferId bufferId,
        CancellationToken cancellationToken,
        Action beforeWrite,
        Action afterWrite)
    {
        Task completion;
        while (true)
        {
            Task waitForSpace;
            lock (_lifecycleGate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (TryEnqueueUnsafe(
                    bytes,
                    IrcOutboundPriority.Interactive,
                    cancellationToken,
                    beforeWrite,
                    afterWrite,
                    bufferId) is { } queued)
                {
                    completion = queued;
                    break;
                }

                _queueSpaceChanged ??= new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                waitForSpace = _queueSpaceChanged.Task;
            }

            await waitForSpace.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        await completion.ConfigureAwait(false);
    }

    // Call while holding _lifecycleGate.
    private Task<bool>? TryEnqueueUnsafe(
        ReadOnlyMemory<byte> bytes,
        IrcOutboundPriority priority,
        CancellationToken beforeSendCancellation,
        Action? beforeWrite,
        Action? afterWrite,
        BufferId? chatBufferId,
        Func<bool>? canWrite = null)
    {
        if (!_accepting)
        {
            throw new InvalidOperationException("The outbound scheduler is stopped.");
        }

        var queue = _queues[(int)priority];
        var full = priority == IrcOutboundPriority.Critical
            ? queue.Count >= _criticalQueueLimit
            : _queues.Sum(candidate => candidate.Count) -
                _queues[(int)IrcOutboundPriority.Critical].Count >= _queueLimit;
        if (full) return null;

        var item = new OutboundItem(bytes.ToArray())
        {
            Priority = priority,
            BeforeSendCancellation = beforeSendCancellation,
            CanWrite = canWrite,
            BeforeWrite = beforeWrite,
            AfterWrite = afterWrite,
            ChatBufferId = chatBufferId
        };

        queue.Add(item);
        WakeWriter();
        return item.Completion.Task;
    }

    internal bool CancelQueuedChat(BufferId bufferId)
    {
        lock (_lifecycleGate)
        {
            if (!_accepting)
            {
                return false;
            }

            var queue = _queues[(int)IrcOutboundPriority.Interactive];
            var canceled = false;
            for (var index = queue.Count - 1; index >= 0; index--)
            {
                var item = queue[index];
                if (item.ChatBufferId != bufferId)
                {
                    continue;
                }

                queue.RemoveAt(index);
                item.Completion.TrySetCanceled();
                canceled = true;
            }

            if (canceled)
            {
                SignalQueueSpaceChangedUnsafe();
                WakeWriter();
            }

            return canceled;
        }
    }

    internal void FloodControlChanged()
    {
        lock (_lifecycleGate)
        {
            if (_accepting)
            {
                WakeWriter();
            }
        }
    }

    // Call while holding _lifecycleGate.
    private void WakeWriter()
    {
        if (_available.CurrentCount == 0)
        {
            _available.Release();
        }
    }

    // Also call while holding _lifecycleGate.
    private void SignalQueueSpaceChangedUnsafe()
    {
        var signal = _queueSpaceChanged;
        _queueSpaceChanged = null;
        signal?.TrySetResult();
    }

    internal void StopWriting()
    {
        lock (_lifecycleGate)
        {
            _accepting = false;
            SignalQueueSpaceChangedUnsafe();
        }

        _stopping.Cancel();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        StopWriting();
        try
        {
            await _writerTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        FailPending(new OperationCanceledException("The IRC outbound scheduler stopped."));
        _available.Dispose();
        _stopping.Dispose();
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            while (true)
            {
                var item = await TakeNextAsync().ConfigureAwait(false);

                var writeStarted = false;
                try
                {
                    item.BeforeSendCancellation.ThrowIfCancellationRequested();
                    if (item.CanWrite is { } canWrite)
                    {
                        if (!canWrite())
                        {
                            item.Completion.TrySetResult(false);
                            continue;
                        }

                        item.BeforeSendCancellation.ThrowIfCancellationRequested();
                    }

                    // Once writing starts, finish the line even if its request is canceled.
                    writeStarted = true;
                    item.BeforeWrite?.Invoke();
                    await _transport.WriteAsync(item.Bytes, _stopping.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (
                    !writeStarted &&
                    item.BeforeSendCancellation.IsCancellationRequested &&
                    !_stopping.IsCancellationRequested)
                {
                    item.Completion.TrySetCanceled(item.BeforeSendCancellation);
                    continue;
                }
                catch (Exception exception)
                {
                    item.Completion.TrySetException(exception);
                    if (writeStarted) throw;
                    continue;
                }
                try
                {
                    item.AfterWrite?.Invoke();
                    item.Completion.TrySetResult(true);
                }
                catch (Exception exception)
                {
                    item.Completion.TrySetException(exception);
                }
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            lock (_lifecycleGate)
            {
                _accepting = false;
            }
            FailPending(exception);
        }
    }

    private async ValueTask<OutboundItem> TakeNextAsync()
    {
        var stopping = _stopping.Token;

        while (true)
        {
            stopping.ThrowIfCancellationRequested();
            var delay = Timeout.InfiniteTimeSpan;
            var lineCancellation = CancellationToken.None;

            lock (_lifecycleGate)
            {
                var floodControlEnabled = _floodControlEnabled?.Invoke() == true;
                foreach (var queue in _queues)
                {
                    if (queue.Count == 0)
                    {
                        continue;
                    }

                    var index = floodControlEnabled && queue[0].Priority == IrcOutboundPriority.Interactive
                        ? NextInteractiveIndex(queue)
                        : 0;
                    var item = queue[index];
                    var destination = item.ChatBufferId;
                    var canceled = item.BeforeSendCancellation.IsCancellationRequested;

                    if (floodControlEnabled && item.Priority != IrcOutboundPriority.Critical && !canceled)
                    {
                        RefillTokens();
                        var cost = SendCost(item.Bytes.Length);
                        if (_availableTokens < cost)
                        {
                            delay = BudgetDelay(cost);
                            lineCancellation = item.BeforeSendCancellation;
                            break;
                        }

                        _availableTokens -= cost;
                    }

                    queue.RemoveAt(index);
                    SignalQueueSpaceChangedUnsafe();
                    if (floodControlEnabled && destination.HasValue && !canceled)
                    {
                        _lastChatBufferId = destination;
                        var remaining = queue.FindAll(candidate => candidate.ChatBufferId == destination);
                        queue.RemoveAll(candidate => candidate.ChatBufferId == destination);
                        queue.AddRange(remaining);
                    }

                    return item;
                }
            }

            using var waitCancellation = lineCancellation.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(stopping, lineCancellation)
                : null;

            try
            {
                await _available.WaitAsync(delay, waitCancellation?.Token ?? stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (
                lineCancellation.IsCancellationRequested && !stopping.IsCancellationRequested)
            {
                // Recheck the queue so the canceled entry can be retired.
            }
        }
    }

    private int NextInteractiveIndex(List<OutboundItem> queue)
    {
        var command = queue.FindIndex(item => item.ChatBufferId is null);
        if (command >= 0)
        {
            return command;
        }

        var otherDestination = queue.FindIndex(item => item.ChatBufferId != _lastChatBufferId);
        return otherDestination >= 0 ? otherDestination : 0;
    }

    private void FailPending(Exception exception)
    {
        lock (_lifecycleGate)
        {
            foreach (var queue in _queues)
            {
                foreach (var item in queue)
                {
                    if (item.ChatBufferId.HasValue)
                    {
                        item.Completion.TrySetCanceled();
                    }
                    else
                    {
                        item.Completion.TrySetException(exception);
                    }
                }

                queue.Clear();
            }
            SignalQueueSpaceChangedUnsafe();
        }
    }

    private int SendCost(int byteCount) =>
        Math.Min(_burstTokens, Math.Max(1, (int)Math.Ceiling(byteCount / 120d)));

    private TimeSpan BudgetDelay(int cost) =>
        TimeSpan.FromTicks((long)Math.Ceiling((cost - _availableTokens) * _tokenInterval.Ticks));

    private void RefillTokens()
    {
        var now = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(_lastRefillTimestamp, now);
        _lastRefillTimestamp = now;
        _availableTokens = Math.Min(
            _burstTokens,
            _availableTokens + elapsed.TotalSeconds / _tokenInterval.TotalSeconds);
    }

    private sealed record OutboundItem(byte[] Bytes)
    {
        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IrcOutboundPriority Priority { get; init; }

        public CancellationToken BeforeSendCancellation { get; init; }

        public Func<bool>? CanWrite { get; init; }

        public Action? BeforeWrite { get; init; }

        public Action? AfterWrite { get; init; }

        public BufferId? ChatBufferId { get; init; }
    }
}
