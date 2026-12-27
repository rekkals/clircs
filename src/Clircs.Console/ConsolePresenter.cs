using System.Globalization;
using System.Text;
using System.Runtime.InteropServices;
using Clircs.Identity;
using Clircs.Sessions;

namespace Clircs.ConsoleClient;

internal sealed class ConsolePresenter
{
    internal const string FullScreenEnterSequence = "\u001b[?1049h\u001b[?1007l\u001b[2J\u001b[H";
    internal const string FullScreenExitSequence = "\u001b[?1007h\u001b[?1049l";
    internal static IReadOnlyList<(ConsoleColor Foreground, ConsoleColor Background)> StartupLogoColors { get; } =
    [
        (ConsoleColor.White, ConsoleColor.DarkCyan),
        (ConsoleColor.White, ConsoleColor.DarkRed),
        (ConsoleColor.White, ConsoleColor.DarkGreen),
        (ConsoleColor.Yellow, ConsoleColor.DarkBlue),
        (ConsoleColor.Magenta, ConsoleColor.DarkCyan),
        (ConsoleColor.White, ConsoleColor.DarkRed)
    ];
    private readonly object _consoleLock = new();
    private readonly SemaphoreSlim _specialInputGate = new(1, 1);
    private bool _specialInputActive;
    private readonly StringBuilder _input = new();
    private readonly InputHistory _defaultInputHistory = new();
    private readonly Dictionary<BufferId, InputHistory> _inputHistories = [];
    private InputHistory _activeInputHistory;
    private readonly NicknameCompletion _nicknameCompletion = new();
    private string _prompt = string.Empty;
    private string? _normalPrompt;
    private string? _inputPrefill;
    private bool _inputWasPrefilled;
    private int _inputCursor;
    private int _inputViewStart;
    private int _renderTop;
    private int _renderRows = 2;
    private bool _readingInput;
    private volatile bool _inputCancellationRequested;
    private bool _chromeVisible;
    private bool _maskInput;
    private Func<string, IReadOnlyList<string>>? _nicknameMatchProvider;
    private Action? _resizeViewport;
    private StatusBarModel _statusBar = new(["offline"], []);
    private BufferHeaderModel _bufferHeader = new(null, []);
    private BufferHeaderLayout? _topicBar;
    private bool _topicBarWasVisible;
    private TerminalTheme _theme = TerminalTheme.BuiltIns["clircs"];
    private bool _showHosts = true;
    private bool _stripCodes;
    private bool _fullScreen;
    private bool _virtualTerminalEnabled;
    private bool _redrawing;
    private int _eventBatchDepth;
    private bool _eventBatchOutputStarted;
    private bool _eventBatchChromeDirty;
    private uint? _originalOutputMode;
    private int _observedWidth;

    public ConsolePresenter()
    {
        _activeInputHistory = _defaultInputHistory;
    }
    private int _observedHeight;
    private int _renderedWidth;
    private int _renderedHeight;
    private DateTimeOffset _resizeObservedAt;

    public void SetResizeHandler(Action resizeViewport)
    {
        ArgumentNullException.ThrowIfNull(resizeViewport);
        _resizeViewport = resizeViewport;
    }

    public TerminalTheme Theme => _theme;

    private static bool HasInteractiveConsole => !Console.IsInputRedirected && !Console.IsOutputRedirected;

    internal TerminalWidthMode WidthMode { get; private set; } = TerminalWidthMode.Graphemes;

    public int ViewportContentRows => HasInteractiveConsole
        ? Math.Max(1, Console.WindowHeight - 2 - (_topicBar is null ? 0 : 1))
        : 50;

    internal int OutputWidth => EffectiveWidth(null);

    public int ViewportContentRowsFor(BufferHeaderModel header, int width)
    {
        if (!HasInteractiveConsole) return 50;
        var headerWidth = Math.Max(1, width - 1);
        var hasHeader = BufferHeaderComposer.Compose(
            header, headerWidth, _theme.HeaderSeparator, WidthMode) is not null;
        return ContentRowsForHeight(Console.WindowHeight, hasHeader);
    }

    internal static int ContentRowsForHeight(int windowHeight, bool hasHeader) =>
        Math.Max(1, windowHeight - 2 - (hasHeader ? 1 : 0));

    public void EnterFullScreen()
    {
        if (!HasInteractiveConsole || _fullScreen) return;

        _virtualTerminalEnabled = false;
        var output = GetStdHandle(-11);
        if (output != IntPtr.Zero && output != new IntPtr(-1) && GetConsoleMode(output, out var mode))
        {
            _originalOutputMode = mode;
            _virtualTerminalEnabled = SetConsoleMode(output, mode | 0x0004);
        }

        Console.Write(FullScreenEnterSequence);
        _fullScreen = true;
        WidthMode = _virtualTerminalEnabled
            ? ProbeWidthMode()
            : TerminalWidthMode.Graphemes;
        _observedWidth = _renderedWidth = Console.BufferWidth;
        _observedHeight = _renderedHeight = Console.WindowHeight;
        _resizeObservedAt = DateTimeOffset.UtcNow;
    }

    private static TerminalWidthMode ProbeWidthMode()
    {
        try
        {
            var start = Console.GetCursorPosition();
            var available = Math.Min(Console.BufferWidth, Console.WindowWidth) - start.Left;
            if (available < 12)
            {
                return TerminalWidthMode.Graphemes;
            }

            try
            {
                Console.Write("e\u0301");
                var afterAccent = Console.GetCursorPosition();
                Console.Write(" \U0001F469\u200D\U0001F4BB");
                var afterEmoji = Console.GetCursorPosition();

                var accentColumns = afterAccent.Left - start.Left;
                var emojiColumns = afterEmoji.Left - afterAccent.Left - 1;
                return afterAccent.Top == start.Top &&
                    afterEmoji.Top == start.Top &&
                    accentColumns == 2 &&
                    emojiColumns == 5
                    ? TerminalWidthMode.ClassicConsole
                    : TerminalWidthMode.Graphemes;
            }
            finally
            {
                Console.Write("\u001b[2J\u001b[H");
            }
        }
        catch (Exception exception) when (exception is IOException or PlatformNotSupportedException)
        {
            return TerminalWidthMode.Graphemes;
        }
    }

    public void ExitFullScreen()
    {
        if (!_fullScreen) return;
        Console.ResetColor();
        Console.Write(FullScreenExitSequence);
        if (_originalOutputMode is { } mode)
        {
            var output = GetStdHandle(-11);
            if (output != IntPtr.Zero && output != new IntPtr(-1)) SetConsoleMode(output, mode);
        }
        _virtualTerminalEnabled = false;
        _fullScreen = false;
    }

    public void SetTheme(TerminalTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        lock (_consoleLock)
        {
            if (_chromeVisible && HasInteractiveConsole)
            {
                ClearInputUnsafe();
            }
            _theme = theme;
            if (_chromeVisible && HasInteractiveConsole)
            {
                RenderInputUnsafe();
            }
        }
    }

    public void SetShowHosts(bool showHosts)
    {
        lock (_consoleLock)
        {
            _showHosts = showHosts;
        }
    }

    public void SetStripCodes(bool stripCodes)
    {
        lock (_consoleLock)
        {
            _stripCodes = stripCodes;
        }
    }

    public bool SetChrome(WindowChromeModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        lock (_consoleLock)
        {
            _normalPrompt = model.Prompt;
            var previousHeaderVisible = _topicBar is not null;
            var changed = _inputPrefill != model.InputPrefill || !HeaderEquals(_bufferHeader, model.Header) ||
                !StatusEquals(_statusBar, model.Status) ||
                (_readingInput && !_specialInputActive && !string.Equals(_prompt, model.Prompt, StringComparison.Ordinal));
            if (!changed) return false;

            if (!_fullScreen && _eventBatchDepth == 0 && _chromeVisible && HasInteractiveConsole)
            {
                ClearInputUnsafe();
            }
            ApplyChromeUnsafe(model);
            var layoutChanged = previousHeaderVisible != (_topicBar is not null);
            if (_eventBatchDepth > 0)
            {
                _eventBatchChromeDirty = true;
            }
            else if (!layoutChanged && _chromeVisible && HasInteractiveConsole)
            {
                RenderInputUnsafe();
                SetCursorVisibleUnsafe(_readingInput);
            }
            return layoutChanged;
        }
    }

    public void RenderChrome()
    {
        lock (_consoleLock)
        {
            if (!_chromeVisible || !HasInteractiveConsole || _eventBatchDepth > 0) return;

            RenderInputUnsafe();
            SetCursorVisibleUnsafe(_readingInput);
        }
    }

    private void ApplyChromeUnsafe(WindowChromeModel model, int? width = null)
    {
        var prefillChanged = _inputPrefill != model.InputPrefill;
        _inputPrefill = model.InputPrefill;
        _normalPrompt = model.Prompt;
        _bufferHeader = model.Header;
        _topicBar = BufferHeaderComposer.Compose(
            model.Header,
            Math.Max(1, EffectiveWidth(width) - 1),
            _theme.HeaderSeparator,
            WidthMode);
        _statusBar = model.Status;
        if (_readingInput && !_specialInputActive)
        {
            _prompt = model.Prompt;
            if (prefillChanged) RefreshInputPrefillUnsafe();
        }
    }

    private static bool HeaderEquals(BufferHeaderModel left, BufferHeaderModel right) =>
        string.Equals(left.Primary, right.Primary, StringComparison.Ordinal) &&
        left.Auxiliary.SequenceEqual(right.Auxiliary);

    private static bool StatusEquals(StatusBarModel left, StatusBarModel right) =>
        left.Fields.SequenceEqual(right.Fields) &&
        left.Activity.SequenceEqual(right.Activity) &&
        left.Warning == right.Warning;

    public void Banner()
    {
        lock (_consoleLock)
        {
            if (HasInteractiveConsole)
            {
                Console.Clear();
                var top = Math.Max(Console.WindowTop,
                    Console.WindowTop + Console.WindowHeight - 2 - StartupRows(Console.BufferWidth));
                Console.SetCursorPosition(0, Math.Min(top, Console.BufferHeight - 1));
            }
            WriteStartupBlockUnsafe();
        }
    }

    public void About(int? width = null)
    {
        lock (_consoleLock)
        {
            BeginOutputUnsafe();
            WriteStartupBlockUnsafe(width);
            EndOutputUnsafe();
        }
    }

    private void WriteStartupBlockUnsafe(int? width = null)
    {
        var consoleWidth = EffectiveWidth(width);
        WriteStartupLineUnsafe(string.Empty, _theme.Normal);
        if (HasInteractiveConsole && consoleWidth >= 45)
        {
            WriteStartupLogo();
        }
        else
        {
            WriteStartupLineUnsafe("clircs", _theme.Accent);
        }
        WriteStartupQuoteUnsafe(ProductInfo.StartupQuote, consoleWidth);
        WriteStartupLineUnsafe(string.Empty, _theme.Normal);
        WriteStartupLineUnsafe(ProductInfo.DisplayName, _theme.Dim);
        WriteStartupLineUnsafe(WindowsVersionDisplay.Current, _theme.Dim);
        WriteStartupLineUnsafe(ProductInfo.StartupHelp, _theme.Dim);
    }

    internal static int StartupRows(int width) => width >= 45 ? 13 : 7;

    internal static bool IsStartupEvent(SessionEvent sessionEvent) =>
        SessionEventPresentation.From(sessionEvent).Subtype == SessionEventSubtype.Startup;

    private void WriteStartupLineUnsafe(string text, ConsoleColor color)
    {
        WriteColoredUnsafe(text, color);
        Console.WriteLine();
    }

    private void WriteStartupLogo()
    {
        var colors = StartupLogoColors;
        var tiles = new[]
        {
            (Lines: new[] { " █████ ", "██     ", "██     ", "██     ", " █████ " }, colors[0].Foreground, colors[0].Background, Offset: 1),
            (Lines: new[] { "██    ", "██    ", "██    ", "██    ", "█████ " }, colors[1].Foreground, colors[1].Background, Offset: 0),
            (Lines: new[] { "  ██  ", "      ", "  ██  ", "  ██  ", "  ██  " }, colors[2].Foreground, colors[2].Background, Offset: 1),
            (Lines: new[] { "████  ", "██ ██ ", "███   ", "██ ██ ", "██  ██" }, colors[3].Foreground, colors[3].Background, Offset: 0),
            (Lines: new[] { "      ", " ████ ", "██    ", "██    ", " ████ " }, colors[4].Foreground, colors[4].Background, Offset: 1),
            (Lines: new[] { "      ", " ████ ", "███   ", "  ███ ", "████  " }, colors[5].Foreground, colors[5].Background, Offset: 1)
        };

        lock (_consoleLock)
        {
            for (var row = 0; row < 7; row++)
            {
                for (var index = 0; index < tiles.Length; index++)
                {
                    var tile = tiles[index];
                    var localRow = row - tile.Offset;
                    if (localRow >= 0 && localRow < tile.Lines.Length)
                    {
                        SetConsoleColorsUnsafe(tile.Foreground, tile.Background);
                        Console.Write(tile.Lines[localRow]);
                    }
                    else
                    {
                        ResetConsoleColorsUnsafe();
                        Console.Write(new string(' ', tile.Lines[0].Length));
                    }
                    ResetConsoleColorsUnsafe();
                    if (index < tiles.Length - 1) Console.Write(' ');
                }
                Console.WriteLine();
            }
            ResetConsoleColorsUnsafe();
        }
    }

    private void WriteStartupQuoteUnsafe(string? quote, int width)
    {
        quote = TerminalTextSanitizer.Sanitize(quote ?? string.Empty).Trim();
        if (quote.Length == 0) return;
        if (quote.Length >= width) quote = quote[..Math.Max(1, width - 1)];
        var indent = HasInteractiveConsole ? Math.Min(16, Math.Max(2, width - quote.Length - 1)) : 4;
        WriteStartupLineUnsafe(new string(' ', indent) + quote, ConsoleColor.Blue);
    }

    public void Event(SessionEvent sessionEvent, string bufferName) =>
        EventRows(sessionEvent, bufferName, skipRows: 0, takeRows: int.MaxValue);

    // Socket delivery groups short bursts before they reach the terminal. Holding the
    // console lock for one bounded group lets every line remain visible while the input,
    // topic, and status rows are removed and restored only once.
    public void RunEventBatch(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_consoleLock)
        {
            _eventBatchDepth++;
            try
            {
                action();
            }
            finally
            {
                _eventBatchDepth--;
                if (_eventBatchDepth == 0)
                {
                    if (_eventBatchOutputStarted)
                    {
                        FinishOutputUnsafe();
                    }
                    else if (_eventBatchChromeDirty && _chromeVisible && HasInteractiveConsole)
                    {
                        RenderInputUnsafe();
                        SetCursorVisibleUnsafe(_readingInput);
                    }
                    _eventBatchOutputStarted = false;
                    _eventBatchChromeDirty = false;
                }
            }
        }
    }

    public void EventRows(
        SessionEvent sessionEvent,
        string bufferName,
        int skipRows,
        int takeRows,
        int? width = null)
    {
        if (takeRows <= 0) return;
        skipRows = Math.Max(0, skipRows);
        var consoleWidth = EffectiveWidth(width);

        if (IsStartupEvent(sessionEvent))
        {
            if (skipRows < StartupRows(consoleWidth))
            {
                About(consoleWidth);
            }

            return;
        }

        if (sessionEvent.Presentation is { } block)
        {
            WritePresentation(sessionEvent, bufferName, block, skipRows, takeRows, consoleWidth);
            return;
        }

        WriteWrappedEventRows(sessionEvent, bufferName, skipRows, takeRows, consoleWidth);
    }

    public void Result(string message, bool success = true) =>
        WriteLine(message, success ? _theme.Label : _theme.Error);

    public void LocalResult(string message) => WriteLine(message, _theme.Dim);

    public void Warning(string message) => WriteLine(message, _theme.Warning);

    public void Presentation(PresentationBlock presentation) => WritePresentation(
        new SessionEvent(NetworkSessionId.New(), BufferId.New(), SessionEventKind.Server, string.Empty, DateTimeOffset.Now,
            Presentation: presentation),
        "help",
        presentation);

    public string? ReadPrompt(string prompt)
    {
        return ReadSpecialInput(prompt, maskInput: false);
    }

    internal string? ReadPrompt(
        string prompt,
        PresentationBlock details,
        CancellationToken cancellationToken)
    {
        if (!HasInteractiveConsole) return null;

        return ReadSpecialInput(prompt, maskInput: false, cancellationToken, details);
    }

    private string? ReadSpecialInput(
        string prompt,
        bool maskInput,
        CancellationToken cancellationToken = default,
        PresentationBlock? details = null)
    {
        return WithSpecialInput(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!HasInteractiveConsole)
            {
                Console.Write(prompt);
                return Console.ReadLine();
            }

            if (details is not null) Presentation(details);
            var value = new StringBuilder();

            lock (_consoleLock)
            {
                var chromeWasVisible = _chromeVisible;
                _prompt = prompt;
                _input.Clear();
                _inputCursor = 0;
                _inputViewStart = 0;
                _maskInput = maskInput;
                _readingInput = true;
                _chromeVisible = true;
                _nicknameMatchProvider = null;
                _nicknameCompletion.Reset();

                if (ShouldReserveChromeRows(chromeWasVisible))
                {
                    ReserveChromeRowsUnsafe();
                }
                else
                {
                    ClearInputUnsafe();
                }

                RenderInputUnsafe();
                SetCursorVisibleUnsafe(true);
            }

            while (true)
            {
                var receivedKey = false;

                lock (_consoleLock)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (_inputCancellationRequested)
                    {
                        return null;
                    }

                    receivedKey = TryReadInputKeyUnsafe(
                            specialInput: true, out var key);

                    if (receivedKey)
                    {
                        if (key.Key == ConsoleKey.Enter)
                        {
                            return value.ToString();
                        }

                        if (key.Key == ConsoleKey.Escape)
                        {
                            return null;
                        }

                        if (key.Key == ConsoleKey.Backspace)
                        {
                            if (value.Length > 0)
                            {
                                UpdateInputRowUnsafe(() =>
                                {
                                    Span<char> text = new char[value.Length];
                                    try
                                    {
                                        value.CopyTo(0, text, text.Length);
                                        value.Length = TerminalText.GraphemeAt(text, text.Length - 1).Start;
                                    }
                                    finally
                                    {
                                        text.Clear();
                                    }

                                    _input.Length = value.Length;
                                    _inputCursor = _input.Length;
                                });
                            }
                        }
                        else if (!char.IsControl(key.KeyChar))
                        {
                            UpdateInputRowUnsafe(() =>
                            {
                                value.Append(key.KeyChar);
                                _input.Append(maskInput ? '*' : key.KeyChar);
                                _inputCursor = _input.Length;
                            });
                        }
                    }
                }

                if (!receivedKey && ResizeReady())
                {
                    _resizeViewport?.Invoke();
                }

                if (!receivedKey)
                {
                    Thread.Sleep(25);
                }
            }
        }, cancellationToken);
    }

    private string? WithSpecialInput(Func<string?> readInput, CancellationToken cancellationToken)
    {
        _specialInputGate.Wait(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Action restoreInput;

            lock (_consoleLock)
            {
                var savedPrompt = _prompt;
                var savedInput = _input.ToString();
                var savedPrefill = _inputPrefill;
                var savedCursor = _inputCursor;
                var savedViewStart = _inputViewStart;
                var savedReadingInput = _readingInput;
                var savedChromeVisible = _chromeVisible;
                var savedMaskInput = _maskInput;
                var savedHistory = _activeInputHistory;
                var savedMatchProvider = _nicknameMatchProvider;

                restoreInput = () =>
                {
                    _prompt = savedReadingInput
                        ? _normalPrompt ?? savedPrompt
                        : savedPrompt;
                    _input.Clear();
                    _input.Append(savedInput);
                    _inputCursor = savedCursor;
                    _inputViewStart = savedViewStart;
                    if (savedReadingInput && savedPrefill != _inputPrefill)
                        RefreshInputPrefillUnsafe();
                    _readingInput = savedReadingInput;
                    _chromeVisible = savedChromeVisible;
                    _maskInput = savedMaskInput;
                    _activeInputHistory = savedHistory;
                    _nicknameMatchProvider = savedMatchProvider;
                    _nicknameCompletion.Reset();
                };

                _specialInputActive = true;
            }

            try
            {
                return readInput();
            }
            finally
            {
                lock (_consoleLock)
                {
                    try
                    {
                        ClearInputUnsafe();
                    }
                    finally
                    {
                        restoreInput();
                        _specialInputActive = false;
                        Monitor.PulseAll(_consoleLock);
                    }

                    if (_chromeVisible)
                    {
                        RenderInputUnsafe();
                    }

                    SetCursorVisibleUnsafe(_readingInput);
                }
            }
        }
        finally
        {
            _specialInputGate.Release();
        }
    }

    private bool TryReadInputKeyUnsafe(
    bool specialInput,
    out ConsoleKeyInfo key)
    {
        key = default;

        if (_specialInputActive != specialInput || !Console.KeyAvailable)
        {
            return false;
        }

        key = Console.ReadKey(intercept: true);
        return true;
    }

    internal void CancelPendingInput() => _inputCancellationRequested = true;

    public string? ReadLine(
        string prompt,
        Func<string, IReadOnlyList<string>>? nicknameMatchProvider = null,
        Action<int>? scrollViewport = null,
        Action? resizeViewport = null,
        BufferId? historyKey = null,
        Func<string, bool>? shouldStoreInHistory = null)
    {
        if (!HasInteractiveConsole)
        {
            Console.Write(prompt);
            return Console.ReadLine();
        }

        lock (_consoleLock)
        {
            while (_specialInputActive)
            {
                Monitor.Wait(_consoleLock);
            }

            _prompt = prompt;
            ReplaceInputUnsafe(_inputPrefill ?? string.Empty);
            _inputWasPrefilled = _inputPrefill is not null;
            _maskInput = false;
            _activeInputHistory = HistoryForUnsafe(historyKey);
            _activeInputHistory.Begin();
            _nicknameCompletion.Reset();
            _nicknameMatchProvider = nicknameMatchProvider;
            if (ShouldReserveChromeRows(_chromeVisible))
            {
                ReserveChromeRowsUnsafe();
            }
            else
            {
                ClearInputUnsafe();
            }
            _renderTop = HasInteractiveConsole ? Console.CursorTop : 0;
            _renderRows = 2;
            _readingInput = true;
            _chromeVisible = true;
            RenderInputUnsafe();
            SetCursorVisibleUnsafe(true);
        }

        // Pasted text arrives as individual keys, so apply them in order without repainting each one.
        const int maxKeysBeforeRedraw = 64;
        var pendingInputKeys = 0;

        while (true)
        {
            var scrollDirection = 0;
            var checkResize = false;
            var receivedKey = false;

            lock (_consoleLock)
            {
                if (_inputCancellationRequested)
                {
                    ClearInputUnsafe();
                    _readingInput = false;
                    _chromeVisible = false;
                    _nicknameMatchProvider = null;
                    return null;
                }

                receivedKey = TryReadInputKeyUnsafe(
                    specialInput: false, out var key);

                if (!receivedKey)
                {
                    if (pendingInputKeys > 0 && !_specialInputActive)
                    {
                        UpdateInputRowUnsafe();
                        pendingInputKeys = 0;
                    }
                    checkResize = !_specialInputActive;
                }
                else if (key.Key is ConsoleKey.PageUp or ConsoleKey.PageDown ||
                    (key.Modifiers == ConsoleModifiers.Alt &&
                     key.Key is ConsoleKey.U or ConsoleKey.D))
                {
                    if (pendingInputKeys > 0)
                    {
                        UpdateInputRowUnsafe();
                        pendingInputKeys = 0;
                    }

                    scrollDirection = key.Key is ConsoleKey.PageUp or ConsoleKey.U ? 1 : -1;
                }
                else if (key.Key == ConsoleKey.Enter)
                {
                    var result = _input.ToString();
                    if (shouldStoreInHistory?.Invoke(result) != false)
                    {
                        _activeInputHistory.Commit(result);
                    }
                    _readingInput = false;
                    _prompt = string.Empty;
                    _input.Clear();
                    _inputCursor = 0;
                    _inputViewStart = 0;
                    _nicknameMatchProvider = null;
                    RenderInputUnsafe();
                    SetCursorVisibleUnsafe(false);
                    return result;
                }
                else
                {
                    ApplyKeyUnsafe(key);
                    if (_inputWasPrefilled && _input.ToString() != _inputPrefill)
                        _inputWasPrefilled = false;
                    if (++pendingInputKeys >= maxKeysBeforeRedraw || !Console.KeyAvailable)
                    {
                        UpdateInputRowUnsafe();
                        pendingInputKeys = 0;
                    }
                }
            }

            if (scrollDirection != 0)
            {
                scrollViewport?.Invoke(scrollDirection);
            }
            else if (checkResize && ResizeReady())
            {
                resizeViewport?.Invoke();
            }

            if (!receivedKey)
            {
                Thread.Sleep(25);
            }
        }
    }

    public void ForgetInputHistory(BufferId bufferId)
    {
        lock (_consoleLock)
        {
            if (_inputHistories.Remove(bufferId, out var removed) &&
                ReferenceEquals(_activeInputHistory, removed))
            {
                _activeInputHistory = _defaultInputHistory;
            }
        }
    }

    internal InputHistory HistoryFor(BufferId? bufferId)
    {
        lock (_consoleLock)
        {
            return HistoryForUnsafe(bufferId);
        }
    }

    private InputHistory HistoryForUnsafe(BufferId? bufferId)
    {
        if (bufferId is null) return _defaultInputHistory;
        if (!_inputHistories.TryGetValue(bufferId.Value, out var history))
        {
            history = new InputHistory();
            _inputHistories.Add(bufferId.Value, history);
        }
        return history;
    }

    public string? ReadSecret(string prompt)
    {
        return ReadSpecialInput(prompt, maskInput: true);
    }

    private void RefreshInputPrefillUnsafe()
    {
        if (!_inputWasPrefilled && _input.Length != 0) return;

        ReplaceInputUnsafe(_inputPrefill ?? string.Empty);
        _inputWasPrefilled = _inputPrefill is not null;
    }

    private bool ResizeReady()
    {
        var width = Console.BufferWidth;
        var height = Console.WindowHeight;
        if (width != _observedWidth || height != _observedHeight)
        {
            _observedWidth = width;
            _observedHeight = height;
            _resizeObservedAt = DateTimeOffset.UtcNow;
            return false;
        }
        if (width == _renderedWidth && height == _renderedHeight ||
            DateTimeOffset.UtcNow - _resizeObservedAt < TimeSpan.FromMilliseconds(125)) return false;
        _renderedWidth = width;
        _renderedHeight = height;
        return true;
    }

    public void Clear(int outputRows = 0)
    {
        lock (_consoleLock)
        {
            if (_chromeVisible)
            {
                ClearInputUnsafe();
            }
            if (HasInteractiveConsole) Console.Clear();
            _chromeVisible = false;
            if (HasInteractiveConsole && outputRows > 0)
            {
                var contentTop = Console.WindowTop + (_topicBar is null ? 0 : 1);
                var top = Math.Max(contentTop, Console.WindowTop + Console.WindowHeight - 2 - outputRows);
                Console.SetCursorPosition(0, Math.Min(top, Console.BufferHeight - 1));
            }
            _renderTop = HasInteractiveConsole ? Console.CursorTop : 0;
        }
    }

    public void Redraw(WindowChromeModel chrome, int outputRows, Action draw, int? width = null)
    {
        ArgumentNullException.ThrowIfNull(chrome);
        ArgumentNullException.ThrowIfNull(draw);
        lock (_consoleLock)
        {
            if (_chromeVisible) ClearInputUnsafe();
            ApplyChromeUnsafe(chrome, width);
            if (HasInteractiveConsole)
            {
                Console.Clear();
                _topicBarWasVisible = false;
            }
            if (HasInteractiveConsole && outputRows > 0)
            {
                var contentTop = Console.WindowTop + (_topicBar is null ? 0 : 1);
                var top = Math.Max(contentTop, Console.WindowTop + Console.WindowHeight - 2 - outputRows);
                Console.SetCursorPosition(0, Math.Min(top, Console.BufferHeight - 1));
            }
            _renderTop = HasInteractiveConsole ? Console.CursorTop : 0;
            _redrawing = true;
            try
            {
                draw();
            }
            finally
            {
                _redrawing = false;
                if (HasInteractiveConsole) Console.ResetColor();
                if (_eventBatchDepth > 0)
                {
                    _eventBatchOutputStarted = true;
                    _eventBatchChromeDirty = true;
                }
                else if (_chromeVisible && HasInteractiveConsole)
                {
                    ReserveChromeRowsUnsafe();
                    _renderTop = Console.CursorTop;
                    RenderInputUnsafe();
                    SetCursorVisibleUnsafe(_readingInput);
                }
            }
        }
    }

    internal int MeasureTextRows(string text, int? width = null) =>
        RowsForLength(TerminalTextSanitizer.Sanitize(text).Length, EffectiveWidth(width));

    internal int MeasureEventRows(SessionEvent sessionEvent, string bufferName, int? width = null)
    {
        var consoleWidth = EffectiveWidth(width);
        if (IsStartupEvent(sessionEvent)) return StartupRows(consoleWidth);
        if (sessionEvent.Presentation is not { } block)
        {
            return WrapEvent(sessionEvent, bufferName, consoleWidth).Lines.Count;
        }

        var writer = new PresentationRowWriter(null, consoleWidth, 0, int.MaxValue, WidthMode);
        LayoutPresentation(block, EventPrefix(sessionEvent, bufferName), consoleWidth, writer);
        return writer.RowCount;
    }

    private static int RowsForLength(int length, int width) => Math.Max(1, length / Math.Max(2, width) + 1);

    private static int EffectiveWidth(int? width) => width ?? (HasInteractiveConsole ? Math.Max(2, Console.BufferWidth) : 120);

    private static int PresentationColumns(string text, TerminalWidthMode widthMode) =>
        TerminalText.MeasureColumns(text, widthMode) + text.AsSpan().Count('\t');

    private static int PresentationGraphemeColumns(
        ReadOnlySpan<char> grapheme,
        TerminalWidthMode widthMode) =>
        grapheme[0] == '\t' ? 1 : TerminalText.MeasureGrapheme(grapheme, widthMode);

    private static int PresentationFieldLabelWidth(PresentationBlock block, TerminalWidthMode widthMode) =>
        block.FieldLabelWidth ?? (block.Fields ?? [])
            .Where(field => !field.IsSectionHeading)
            .Select(field => PresentationColumns(field.Label, widthMode))
            .DefaultIfEmpty(0)
            .Max();

    internal static FieldLayout? CalculateFieldLayout(
        PresentationBlock block,
        int availableWidth,
        TerminalWidthMode widthMode = TerminalWidthMode.Graphemes)
    {
        if (!block.AutoFieldColumns ||
            block.Fields is not { Count: > 1 } fields ||
            fields.Any(field => field.IsSectionHeading || field.BlankLineBefore))
        {
            return null;
        }

        const int gap = 4;
        const int minimumValueWidth = 20;

        availableWidth = Math.Max(0, availableWidth);
        var labelWidth = Math.Max(
            block.FieldLabelWidth ?? 0,
            fields.Max(field => PresentationColumns(field.Label, widthMode)));
        var minimumColumnWidth = labelWidth + 2 + minimumValueWidth;
        var columnCount = Math.Min(
            fields.Count,
            (availableWidth + gap) / (minimumColumnWidth + gap));

        // Keep the existing single-column path when multiple columns cannot fit.
        if (columnCount < 2) return null;

        var columnWidth =
            (availableWidth - (columnCount - 1) * gap) / columnCount;
        var leading = new string(' ', labelWidth + 2);
        var columns = new List<IReadOnlyList<FieldLine>>(columnCount);
        var fieldsPerColumn = fields.Count / columnCount;
        var extraFields = fields.Count % columnCount;
        var start = 0;
        var rowCount = 0;

        for (var column = 0; column < columnCount; column++)
        {
            var count = fieldsPerColumn + (column < extraFields ? 1 : 0);
            var lines = new List<FieldLine>();

            for (var index = start; index < start + count; index++)
            {
                var field = fields[index];

                // The wrapper reserves its final column so give this cell its full width.
                var value = field.FormattedValue?.PlainText ?? field.Value;
                var wrapped = TerminalWordWrapper.Wrap(leading, leading, value, columnWidth + 1, widthMode);

                for (var line = 0; line < wrapped.Count; line++)
                {
                    var row = wrapped[line];
                    lines.Add(new FieldLine(field, row.Text, row.TextOffset, line == 0));
                }
            }

            columns.Add(lines);
            rowCount = Math.Max(rowCount, lines.Count);
            start += count;
        }

        return new FieldLayout(labelWidth, columnWidth, gap, columns, rowCount);
    }

    internal sealed record FieldLine(
        PresentationField Field,
        string Text,
        int TextOffset,
        bool ShowLabel);

    internal sealed record FieldLayout(
        int LabelWidth,
        int ColumnWidth,
        int Gap,
        IReadOnlyList<IReadOnlyList<FieldLine>> Columns,
        int RowCount);

    private static (int ColumnWidth, int Columns) CalculateGridLayout(
        IReadOnlyList<string> grid,
        int availableWidth,
        int bracketWidth,
        TerminalWidthMode widthMode)
    {
        var available = Math.Max(8, availableWidth);
        var longest = Math.Min(Math.Max(1, available - bracketWidth), grid.Max(cell => PresentationColumns(cell, widthMode)));
        var columnWidth = Math.Min(available, longest + bracketWidth + 2);
        var columns = Math.Max(1, available / Math.Max(1, columnWidth));
        columnWidth = Math.Max(1, available / columns);
        return (columnWidth, columns);
    }

    internal static TableLayout CalculateTableLayout(PresentationTable table, int available, TerminalWidthMode widthMode = TerminalWidthMode.Graphemes)
    {
        var preserved = table.PreserveColumns ?? new HashSet<int>();
        var visible = Enumerable.Range(0, table.Columns.Count).ToList();
        var headerWidths = table.Columns.Select(column => PresentationColumns(column, widthMode)).ToArray();
        var widths = Enumerable.Range(0, table.Columns.Count)
            .Select(index => Math.Max(headerWidths[index],
                table.Rows.Count == 0
                    ? 0
                    : table.Rows.Max(row => index < row.Count ? PresentationColumns(row[index], widthMode) : 0)))
            .Select((width, index) =>
            {
                var maximum = table.MaximumWidths is not null && index < table.MaximumWidths.Count
                    ? Math.Max(1, table.MaximumWidths[index])
                    : preserved.Contains(index) ? int.MaxValue : 32;
                return Math.Min(maximum, width);
            })
            .ToArray();

        if (table.KeepAllColumns)
        {
            while (visible.Sum(index => widths[index] + 2) > available &&
                   visible.Any(index => widths[index] > 3))
            {
                var widest = visible
                    .Where(index => widths[index] > 3)
                    .OrderByDescending(index => widths[index])
                    .First();
                widths[widest]--;
            }
        }
        else while (visible.Count > 2 && visible.Sum(index => widths[index] + 2) > available)
        {
            var removableColumns = visible.Where(index => !preserved.Contains(index)).ToArray();
            if (removableColumns.Length == 0) break;
            var removable = removableColumns[^1];
            visible.Remove(removable);
        }
        while (visible.Sum(index => widths[index] + 2) > available &&
               visible.Any(index => !preserved.Contains(index) && widths[index] > Math.Max(4, headerWidths[index])))
        {
            var widest = visible
                .Where(index => !preserved.Contains(index) && widths[index] > Math.Max(4, headerWidths[index]))
                .OrderByDescending(index => widths[index])
                .First();
            widths[widest]--;
        }
        foreach (var index in visible.Where(preserved.Contains))
        {
            var room = available - visible.Where(other => other != index).Sum(other => widths[other] + 2) - 2;
            widths[index] = Math.Max(headerWidths[index], Math.Min(widths[index], Math.Max(4, room)));
        }
        return new TableLayout(visible, widths, preserved);
    }

    internal sealed record TableLayout(
        IReadOnlyList<int> VisibleColumns,
        int[] Widths,
        IReadOnlySet<int> PreservedColumns);

    private string FormatSemanticEvent(SessionEvent sessionEvent)
    {
        var semantics = SessionEventPresentation.From(sessionEvent);

        if (sessionEvent.Kind == SessionEventKind.Join && semantics.Nick is { } joinedNick)
        {
            var identity = FormatIdentity(semantics);
            return $"{_theme.JoinMarker} {joinedNick}{identity} joined {semantics.Channel}";
        }

        if (sessionEvent.Kind == SessionEventKind.Part && semantics.Nick is { } partedNick)
        {
            var quit = semantics.Subtype == SessionEventSubtype.Quit;
            var identity = FormatIdentity(semantics);
            var reason = string.IsNullOrWhiteSpace(semantics.Reason)
                ? string.Empty
                : $" ({semantics.Reason})";
            return quit
                ? $"{_theme.PartMarker} {partedNick}{identity} quit{reason}"
                : semantics.Subtype == SessionEventSubtype.Kick
                    ? sessionEvent.Text
                    : $"{_theme.PartMarker} {partedNick}{identity} left {semantics.Channel}{reason}";
        }

        return sessionEvent.Text;
    }

    private string EventPrefix(SessionEvent sessionEvent, string bufferName) => _theme.ShowBufferName
        ? $"[{sessionEvent.Timestamp:HH:mm:ss}] [{bufferName}] "
        : $"[{sessionEvent.Timestamp:HH:mm:ss}] ";

    private string FormatIdentity(SessionEventPresentation semantics) =>
        _showHosts && semantics.Username is { } user && semantics.Host is { } host
            ? $" [{user}@{host}]"
            : string.Empty;

    private void WritePresentation(
        SessionEvent sessionEvent,
        string bufferName,
        PresentationBlock block,
        int skipRows = 0,
        int takeRows = int.MaxValue,
        int? width = null)
    {
        if (takeRows <= 0) return;

        lock (_consoleLock)
        {
            var consoleWidth = EffectiveWidth(width);
            var writer = new PresentationRowWriter(this, consoleWidth, skipRows, takeRows, WidthMode);
            try
            {
                LayoutPresentation(block, EventPrefix(sessionEvent, bufferName), consoleWidth, writer);
            }
            finally
            {
                if (writer.WroteRows) EndOutputUnsafe();
            }
        }
    }

    private void LayoutPresentation(
        PresentationBlock block,
        string prefix,
        int consoleWidth,
        PresentationRowWriter writer)
    {
        var sideColumns = PresentationColumns(prefix, WidthMode) + PresentationColumns(_theme.InfoSide, WidthMode);
        var available = consoleWidth - sideColumns - 1;

        writer.Write(prefix, _theme.Dim);
        writer.Write(_theme.InfoTop, _theme.Label);
        if (TitleContainsHighlight(block))
        {
            var highlightStart = block.Title.IndexOf(block.TitleHighlight!, StringComparison.Ordinal);
            writer.Write(block.Title[..highlightStart], _theme.Accent);
            writer.Write(block.TitleHighlight!, ConsoleColor.White);
            writer.Write(block.Title[(highlightStart + block.TitleHighlight!.Length)..], _theme.Accent);
        }
        else
        {
            writer.Write(block.Title, _theme.Accent);
            if (!string.IsNullOrWhiteSpace(block.TitleHighlight))
            {
                writer.Write(" ", _theme.Normal);
                writer.Write(block.TitleHighlight, ConsoleColor.White);
            }
        }
        writer.EndLine();
        if (writer.IsComplete) return;

        var fieldLayout = CalculateFieldLayout(block, available, WidthMode);
        if (fieldLayout is not null)
        {
            var rowColumns = sideColumns + fieldLayout.Columns.Count * fieldLayout.ColumnWidth +
                (fieldLayout.Columns.Count - 1) * fieldLayout.Gap;

            for (var row = 0; row < fieldLayout.RowCount && !writer.IsComplete; row++)
            {
                if (writer.TrySkipSingleRow(rowColumns)) continue;

                WriteSide();
                for (var column = 0; column < fieldLayout.Columns.Count; column++)
                {
                    var lines = fieldLayout.Columns[column];
                    var usedColumns = 0;
                    if (row < lines.Count)
                    {
                        var line = lines[row];
                        var label = line.ShowLabel ? line.Field.Label : string.Empty;
                        writer.WritePadded(label, fieldLayout.LabelWidth, _theme.Label);
                        writer.Write("  ", _theme.Normal);
                        WriteFieldValue(line.Field, line.Text, line.TextOffset);
                        usedColumns = fieldLayout.LabelWidth + 2 + PresentationColumns(line.Text, WidthMode);
                    }

                    if (column < fieldLayout.Columns.Count - 1)
                    {
                        writer.WriteSpaces(
                            fieldLayout.ColumnWidth - usedColumns + fieldLayout.Gap, _theme.Normal);
                    }
                }
                writer.EndLine();
            }
        }
        else if (block.Fields is { Count: > 0 } fields)
        {
            var labelWidth = PresentationFieldLabelWidth(block, WidthMode);
            var continuationLeading = new string(' ', sideColumns + labelWidth + 2);
            foreach (var field in fields)
            {
                if (writer.IsComplete) return;
                if (field.BlankLineBefore)
                {
                    WriteSide();
                    writer.EndLine();
                    if (writer.IsComplete) return;
                }

                if (field.IsSectionHeading)
                {
                    var headingRail = (_theme.InfoTop, _theme.InfoSide) switch
                    {
                        ("┌─ ", "│ ") => "├─ ",
                        ("+-- ", "| ") => "+-- ",
                        ("", "") => string.Empty,
                        _ => _theme.InfoSide + " "
                    };
                    var headingPadding = PresentationColumns(headingRail, WidthMode)
                        - PresentationColumns(_theme.InfoSide, WidthMode);
                    var continuationRail = _theme.InfoSide + new string(' ', headingPadding);
                    var headingLeading = new string(' ', sideColumns + headingPadding);
                    var headingLines = TerminalWordWrapper.Wrap(
                        headingLeading, headingLeading, field.Label, consoleWidth, WidthMode);
                    for (var index = 0; index < headingLines.Count; index++)
                    {
                        if (writer.IsComplete) return;
                        WriteSide(index == 0 ? headingRail : continuationRail);
                        writer.Write(headingLines[index].Text, _theme.Accent);
                        writer.EndLine();
                    }
                    continue;
                }

                var firstLabelWidth = Math.Max(labelWidth, PresentationColumns(field.Label, WidthMode));
                var firstLeading = firstLabelWidth == labelWidth
                    ? continuationLeading
                    : new string(' ', sideColumns + firstLabelWidth + 2);
                var value = field.FormattedValue?.PlainText ?? field.Value;
                var lines = TerminalWordWrapper.Wrap(firstLeading, continuationLeading, value, consoleWidth, WidthMode);
                for (var index = 0; index < lines.Count && !writer.IsComplete; index++)
                {
                    WriteSide();
                    if (index == 0)
                    {
                        writer.WritePadded(field.Label, labelWidth, _theme.Label);
                    }
                    else
                    {
                        writer.WriteSpaces(labelWidth, _theme.Label);
                    }

                    writer.Write("  ", _theme.Normal);
                    var line = lines[index];
                    WriteFieldValue(field, line.Text, line.TextOffset);
                    writer.EndLine();
                }
            }
        }
        if (writer.IsComplete) return;

        if (block.Grid is { Count: > 0 } grid)
        {
            var bracketWidth = block.BracketGridCells
                ? PresentationColumns(_theme.GridOpen, WidthMode) + PresentationColumns(_theme.GridClose, WidthMode)
                : 0;
            var calculated = CalculateGridLayout(grid, available, bracketWidth, WidthMode);
            var columnWidth = Math.Max(1, block.GridColumnWidth ?? calculated.ColumnWidth);
            var columns = Math.Max(1, block.GridColumns ?? calculated.Columns);
            var cellWidth = Math.Max(1, columnWidth - bracketWidth);
            for (var offset = 0; offset < grid.Count && !writer.IsComplete; offset += columns)
            {
                var cells = Math.Min(columns, grid.Count - offset);
                var rowColumns = sideColumns + cells * (cellWidth + bracketWidth);
                if (writer.TrySkipSingleRow(rowColumns)) continue;

                WriteSide();
                for (var column = 0; column < cells; column++)
                {
                    var value = grid[offset + column];
                    if (block.BracketGridCells)
                    {
                        writer.Write(_theme.GridOpen, _theme.Label);
                        writer.WriteCell(value, cellWidth, _theme.Normal);
                        writer.Write(_theme.GridClose, _theme.Label);
                    }
                    else
                    {
                        writer.WriteCell(value, cellWidth, _theme.Normal, pad: column < cells - 1);
                    }
                }
                writer.EndLine();
            }
        }
        if (writer.IsComplete) return;

        if (block.Table is { } table)
        {
            var layout = CalculateTableLayout(table, Math.Max(20, available), WidthMode);
            var rowColumns = sideColumns + layout.VisibleColumns.Sum(index => layout.Widths[index] + 2);

            if (!writer.TrySkipSingleRow(rowColumns))
            {
                WriteSide();
                foreach (var index in layout.VisibleColumns)
                {
                    writer.WriteCell(table.Columns[index], layout.Widths[index], _theme.Label);
                    writer.Write("  ", _theme.Label);
                }
                writer.EndLine();
            }

            for (var rowIndex = 0; rowIndex < table.Rows.Count && !writer.IsComplete; rowIndex++)
            {
                if (writer.TrySkipSingleRow(rowColumns)) continue;

                var row = table.Rows[rowIndex];
                WriteSide();
                foreach (var index in layout.VisibleColumns)
                {
                    var formatted = table.FormattedRows is { } formattedRows &&
                        rowIndex < formattedRows.Count && index < formattedRows[rowIndex].Count
                            ? formattedRows[rowIndex][index]
                            : null;
                    var value = formatted?.PlainText ?? (index < row.Count ? row[index] : string.Empty);
                    writer.WriteCell(value, layout.Widths[index], _theme.Normal, formatted);
                    writer.Write("  ", _theme.Normal);
                }
                writer.EndLine();
            }
        }
        if (writer.IsComplete) return;

        if (!string.IsNullOrWhiteSpace(block.Summary))
        {
            WriteSide();
            writer.Write(block.Summary, _theme.Dim);
            writer.EndLine();
        }
        if (!writer.IsComplete && _theme.InfoBottom.Length > 0)
        {
            writer.Write(prefix, _theme.Dim);
            writer.Write(_theme.InfoBottom, _theme.Label);
            writer.EndLine();
        }

        void WriteSide(string? rail = null)
        {
            writer.Write(prefix, _theme.Dim);
            writer.Write(rail ?? _theme.InfoSide, _theme.Label);
        }

        void WriteFieldValue(PresentationField field, string text, int offset)
        {
            if (field.FormattedValue is { } formatted)
            {
                writer.WriteFormatted(formatted, offset, text.Length, _theme.Normal);
            }
            else
            {
                writer.Write(text, _theme.Normal);
            }
        }
    }

    private sealed class PresentationRowWriter(
        ConsolePresenter? presenter,
        int width,
        int skipRows,
        int takeRows,
        TerminalWidthMode widthMode)
    {
        private readonly int _lineWidth = Math.Max(2, width - 1);
        private readonly int _skipRows = Math.Max(0, skipRows);
        private readonly long _endRow = (long)Math.Max(0, skipRows) + Math.Max(0, takeRows);
        private readonly StringBuilder _line = new();
        private readonly List<PresentationRange> _ranges = [];

        public int RowCount { get; private set; }
        public bool WroteRows { get; private set; }
        public bool IsComplete => RowCount >= _endRow;

        public void Write(string text, ConsoleColor color) =>
            AddRange(text, 0, text.Length, color, null);

        public void WriteFormatted(IrcFormattedText formatted, int start, int length, ConsoleColor color) =>
            AddRange(formatted.PlainText, start, length, color, formatted);

        public void WriteSpaces(int columns, ConsoleColor color)
        {
            if (columns > 0) Write(new string(' ', columns), color);
        }

        public void WritePadded(string text, int columns, ConsoleColor color)
        {
            Write(text, color);
            WriteSpaces(columns - PresentationColumns(text, widthMode), color);
        }

        public void WriteCell(
            string text,
            int width,
            ConsoleColor color,
            IrcFormattedText? formatted = null,
            bool pad = true)
        {
            var (length, columns, ellipsis) = FitCell(text, width);
            AddRange(text, 0, length, color, formatted);
            if (ellipsis) Write("…", color);
            if (pad) WriteSpaces(width - columns, color);
        }

        public bool TrySkipSingleRow(int maximumColumns)
        {
            if (IsComplete) return true;
            if (maximumColumns > _lineWidth || (presenter is not null && RowCount >= _skipRows))
            {
                return false;
            }

            RowCount++;
            return true;
        }

        public void EndLine()
        {
            var text = _line.ToString();
            var rowStart = 0;
            var columns = 0;
            for (var offset = 0; offset < text.Length && !IsComplete;)
            {
                var length = StringInfo.GetNextTextElementLength(text.AsSpan(offset));
                var glyphColumns = PresentationGraphemeColumns(text.AsSpan(offset, length), widthMode);
                if (columns + glyphColumns > _lineWidth)
                {
                    EmitRow(text, rowStart, offset);
                    rowStart = offset;
                    columns = 0;
                }

                columns += glyphColumns;
                offset += length;
            }

            if (!IsComplete) EmitRow(text, rowStart, text.Length);
            _line.Clear();
            _ranges.Clear();
        }

        private void AddRange(
            string text, int start, int length, ConsoleColor color, IrcFormattedText? formatted)
        {
            if (length <= 0 || IsComplete) return;
            _ranges.Add(new PresentationRange(_line.Length, length, start, color, formatted));
            _line.Append(text, start, length);
        }

        private void EmitRow(string text, int start, int end)
        {
            if (presenter is { } target && RowCount >= _skipRows)
            {
                if (!WroteRows)
                {
                    target.BeginOutputUnsafe();
                    WroteRows = true;
                }

                foreach (var range in _ranges)
                {
                    if (range.Start >= end) break;
                    var from = Math.Max(start, range.Start);
                    var to = Math.Min(end, range.Start + range.Length);
                    if (from >= to) continue;

                    if (range.Formatted is { } formatted)
                    {
                        target.WriteIrcFormattedRangeUnsafe(
                            formatted, range.SourceStart + from - range.Start, to - from, range.Color);
                    }
                    else
                    {
                        target.WriteColoredUnsafe(text.AsSpan(from, to - from), range.Color);
                    }
                }

                Console.WriteLine();
            }

            RowCount++;
        }

        private (int Length, int Columns, bool Ellipsis) FitCell(string text, int width)
        {
            if (width <= 0) return (0, 0, false);

            var fullWidth = PresentationColumns(text, widthMode);
            if (fullWidth <= width) return (text.Length, fullWidth, false);

            var limit = Math.Max(1, width - 1);
            var length = 0;
            var columns = 0;
            while (length < text.Length)
            {
                var graphemeLength = StringInfo.GetNextTextElementLength(text.AsSpan(length));
                var graphemeColumns = PresentationGraphemeColumns(text.AsSpan(length, graphemeLength), widthMode);
                if (columns + graphemeColumns > limit) break;
                length += graphemeLength;
                columns += graphemeColumns;
            }

            var ellipsis = width > 1 || columns == 0;
            return (length, columns + (ellipsis ? 1 : 0), ellipsis);
        }

        private readonly record struct PresentationRange(
            int Start, int Length, int SourceStart, ConsoleColor Color, IrcFormattedText? Formatted);
    }

    private static bool TitleContainsHighlight(PresentationBlock block) =>
        !string.IsNullOrWhiteSpace(block.TitleHighlight) &&
        block.Title.Contains(block.TitleHighlight, StringComparison.Ordinal);

    private static IrcFormattedText SliceFormattedText(IrcFormattedText formatted, int start, int length)
    {
        if (length <= 0) return new IrcFormattedText(string.Empty, []);
        var end = start + length;
        var runStart = 0;
        var runs = new List<IrcTextRun>();
        foreach (var run in formatted.Runs)
        {
            var runEnd = runStart + run.Text.Length;
            var sliceStart = Math.Max(start, runStart);
            var sliceEnd = Math.Min(end, runEnd);
            if (sliceEnd > sliceStart)
            {
                runs.Add(new IrcTextRun(
                    run.Text.Substring(sliceStart - runStart, sliceEnd - sliceStart),
                    run.Style));
            }
            if (runEnd >= end) break;
            runStart = runEnd;
        }
        return new IrcFormattedText(formatted.PlainText.Substring(start, length), runs);
    }


    private void ApplyKeyUnsafe(ConsoleKeyInfo key)
    {
        if (key.Key == ConsoleKey.Tab && _nicknameMatchProvider is not null)
        {
            var completedCursor = _nicknameCompletion.Complete(_input, _inputCursor, _nicknameMatchProvider);
            if (completedCursor is { } offset)
            {
                SetInputCursorAtBoundaryUnsafe(offset);
            }

            return;
        }

        _nicknameCompletion.Reset();
        if (InputFormattingControls.TryTranslate(key, out var formattingControl))
        {
            _input.Insert(_inputCursor, formattingControl);
            _inputCursor++;
            return;
        }

        if (key.Modifiers.HasFlag(ConsoleModifiers.Control))
        {
            switch (key.Key)
            {
                case ConsoleKey.A: _inputCursor = 0; return;
                case ConsoleKey.E: _inputCursor = _input.Length; return;
                case ConsoleKey.W:
                case ConsoleKey.LeftArrow:
                case ConsoleKey.RightArrow:
                    ApplyEditingKeyUnsafe(key.Key, byWord: true);
                    return;
            }
        }

        switch (key.Key)
        {
            case ConsoleKey.UpArrow: ReplaceInputUnsafe(_activeInputHistory.Previous(_input.ToString())); return;
            case ConsoleKey.DownArrow: ReplaceInputUnsafe(_activeInputHistory.Next()); return;
            case ConsoleKey.Home: _inputCursor = 0; return;
            case ConsoleKey.End: _inputCursor = _input.Length; return;
            case ConsoleKey.Escape: _input.Clear(); _inputCursor = 0; return;
            case ConsoleKey.LeftArrow:
            case ConsoleKey.RightArrow:
            case ConsoleKey.Backspace:
            case ConsoleKey.Delete:
                ApplyEditingKeyUnsafe(key.Key);
                return;
        }

        if (!char.IsControl(key.KeyChar))
        {
            // Keep consecutive typed or pasted code units together at the insertion point.
            _input.Insert(_inputCursor, key.KeyChar);
            _inputCursor++;
        }
    }

    private void ReplaceInputUnsafe(string? value)
    {
        if (value is null) return;
        _input.Clear();
        _input.Append(value);
        _inputCursor = _input.Length;
        _inputViewStart = 0;
    }

    private void ApplyEditingKeyUnsafe(ConsoleKey key, bool byWord = false)
    {
        var text = GetInputDisplayTextUnsafe();
        var cursor = TerminalText.GraphemeBoundaryAtOrAfter(text, _inputCursor);
        var target = key switch
        {
            ConsoleKey.W or ConsoleKey.LeftArrow when byWord => FindPreviousWordStart(text, cursor),
            ConsoleKey.RightArrow when byWord => FindNextWordStart(text, cursor),
            ConsoleKey.LeftArrow or ConsoleKey.Backspace => TerminalText.GraphemeAt(text, cursor - 1).Start,
            ConsoleKey.RightArrow or ConsoleKey.Delete => TerminalText.GraphemeAt(text, cursor).End,
            _ => cursor
        };

        if (target != cursor && (key is ConsoleKey.Backspace or ConsoleKey.Delete or ConsoleKey.W))
        {
            var start = Math.Min(cursor, target);
            _input.Remove(start, Math.Abs(cursor - target));
            SetInputCursorAtBoundaryUnsafe(start);
            return;
        }

        _inputCursor = target;
    }

    private void SetInputCursorAtBoundaryUnsafe(int offset)
    {
        _inputCursor = offset == 0 || offset == _input.Length
            ? offset
            : TerminalText.GraphemeBoundaryAtOrAfter(GetInputDisplayTextUnsafe(), offset);
    }

    private string GetInputDisplayTextUnsafe() =>
        InputFormattingControls.ToDisplayText(_input.ToString());

    private static int FindPreviousWordStart(ReadOnlySpan<char> text, int cursor)
    {
        var wordStart = 0;
        var inWord = false;

        for (var offset = 0; offset < cursor;)
        {
            var isWord = !char.IsWhiteSpace(text[offset]);
            if (isWord && !inWord)
            {
                wordStart = offset;
            }

            inWord = isWord;
            offset += StringInfo.GetNextTextElementLength(text[offset..]);
        }

        return wordStart;
    }

    private static int FindNextWordStart(ReadOnlySpan<char> text, int cursor)
    {
        while (cursor < text.Length && !char.IsWhiteSpace(text[cursor]))
        {
            cursor += StringInfo.GetNextTextElementLength(text[cursor..]);
        }

        while (cursor < text.Length && char.IsWhiteSpace(text[cursor]))
        {
            cursor += StringInfo.GetNextTextElementLength(text[cursor..]);
        }

        return cursor;
    }

    private void ClearInputUnsafe()
    {
        var width = Math.Max(2, Console.BufferWidth);
        var top = Math.Clamp(_renderTop, 0, Console.BufferHeight - 1);
        Console.ResetColor();
        for (var row = 0; row < _renderRows && top + row < Console.BufferHeight; row++)
        {
            Console.SetCursorPosition(0, top + row);
            EraseCurrentRowUnsafe(width);
        }
        Console.SetCursorPosition(0, top);
    }

    private void UpdateInputRowUnsafe(Action? update = null)
    {
        update?.Invoke();
        RenderInputRowUnsafe(updateCaretVisibility: true);
    }

    private static void SetCursorVisibleUnsafe(bool visible)
    {
        try
        {
            Console.CursorVisible = visible;
        }
        catch (Exception exception) when (exception is IOException or PlatformNotSupportedException)
        {
            // Some redirected and pseudo-console hosts do not expose cursor visibility.
        }
    }

    private void RenderInputUnsafe()
    {
        var width = Math.Max(2, Console.BufferWidth);
        var statusTop = ChromeStatusRow(Console.WindowTop, Console.WindowHeight, Console.BufferHeight);
        Console.SetCursorPosition(0, statusTop);
        _renderTop = statusTop;
        _renderRows = 2;
        WriteStatusBarUnsafe(width);
        RenderInputRowUnsafe();
        WriteTopicBarUnsafe(width);
    }

    private void RenderInputRowUnsafe(bool updateCaretVisibility = false)
    {
        var width = Math.Max(2, Console.BufferWidth);
        var statusTop = Math.Clamp(_renderTop, 0, Console.BufferHeight - 1);
        var inputTop = Math.Min(Console.BufferHeight - 1, statusTop + 1);
        var renderedInput = _maskInput
            ? new string('*', _input.Length)
            : GetInputDisplayTextUnsafe();
        var layout = InputLineLayouter.Calculate(
            _prompt, renderedInput, _inputCursor, width, _inputViewStart, WidthMode);
        _inputViewStart = layout.ViewStart;

        if (updateCaretVisibility && _virtualTerminalEnabled)
        {
            var viewportRow = inputTop - Console.WindowTop + 1;
            if (viewportRow >= 1 && viewportRow <= Console.WindowHeight &&
                Console.WindowLeft == 0 && width == Console.WindowWidth)
            {
                try
                {
                    Console.Write(FormatInputRowRepaint(layout, _theme.Dim, viewportRow));
                }
                catch
                {
                    SetCursorVisibleUnsafe(true);
                    throw;
                }

                return;
            }
        }

        if (updateCaretVisibility) SetCursorVisibleUnsafe(false);
        try
        {
            Console.SetCursorPosition(0, inputTop);
            if (_virtualTerminalEnabled)
            {
                Console.Write(FormatInputRowText(layout, _theme.Dim));
            }
            else
            {
                WriteColoredUnsafe(layout.Prompt, _theme.Dim);
                Console.Write(layout.Text.PadRight(layout.Text.Length + layout.PaddingColumns));
            }
            Console.SetCursorPosition(layout.CursorColumn, inputTop);
        }
        finally
        {
            if (updateCaretVisibility) SetCursorVisibleUnsafe(true);
        }
    }

    private static string FormatInputRowText(InputLineLayout layout, ConsoleColor promptColor) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"\u001b[{AnsiForeground(promptColor)}m{layout.Prompt}\u001b[0m{layout.Text}\u001b[K");

    internal static string FormatInputRowRepaint(
        InputLineLayout layout,
        ConsoleColor promptColor,
        int viewportRow) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"\u001b[?25l\u001b[{viewportRow};1H" +
            $"{FormatInputRowText(layout, promptColor)}" +
            $"\u001b[{layout.CursorColumn + 1}G\u001b[?25h");

    internal static int ChromeStatusRow(int windowTop, int windowHeight, int bufferHeight) =>
        Math.Max(windowTop, Math.Min(Math.Max(0, bufferHeight - 2), windowTop + windowHeight - 2));

    internal static int ChromeReservationScrolls(int cursorTop, int statusTop) =>
        Math.Max(0, cursorTop - statusTop);

    internal static bool ShouldReserveChromeRows(bool chromeVisible) => !chromeVisible;

    private void ReserveChromeRowsUnsafe()
    {
        var statusTop = ChromeStatusRow(Console.WindowTop, Console.WindowHeight, Console.BufferHeight);
        var scrolls = ChromeReservationScrolls(Console.CursorTop, statusTop);
        for (var index = 0; index < scrolls; index++)
        {
            Console.SetCursorPosition(0, Math.Min(Console.CursorTop, Console.BufferHeight - 1));
            Console.WriteLine();
        }
    }

    private void WriteTopicBarUnsafe(int width)
    {
        var topicBar = BufferHeaderComposer.Compose(
            _bufferHeader,
            Math.Max(1, width - 1),
            _theme.HeaderSeparator,
            WidthMode);
        _topicBar = topicBar;
        if (!HasInteractiveConsole || (topicBar is null && !_topicBarWasVisible)) return;

        var left = Console.CursorLeft;
        var top = Console.CursorTop;
        var barTop = Math.Clamp(Console.WindowTop, 0, Console.BufferHeight - 1);
        Console.SetCursorPosition(0, barTop);
        if (topicBar is null || !_fullScreen)
        {
            EraseCurrentRowUnsafe(width);
        }

        if (topicBar is not null)
        {
            if (_fullScreen)
            {
                Console.Write(FormatTopicBarRow(topicBar, _theme, _stripCodes));
            }
            else
            {
                if (topicBar.FormattedPrimary is { } formatted)
                {
                    WriteIrcFormattedRangeUnsafe(
                        formatted,
                        topicBar.PrimaryOffset,
                        topicBar.StyledLength,
                        _theme.TopicForeground,
                        _theme.TopicBackground);
                }

                SetConsoleColorsUnsafe(_theme.TopicForeground, _theme.TopicBackground);
                Console.Write(topicBar.Text[topicBar.StyledLength..] +
                    new string(' ', topicBar.PaddingColumns));
                ResetConsoleColorsUnsafe();
            }
        }

        _topicBarWasVisible = topicBar is not null;
        var restoreTop = topicBar is not null && top == barTop && barTop + 1 < Console.BufferHeight
            ? barTop + 1
            : top;
        Console.SetCursorPosition(Math.Min(left, width - 1), Math.Min(restoreTop, Console.BufferHeight - 1));
    }

    internal static string FormatTopicBarRow(
        BufferHeaderLayout topicBar, TerminalTheme theme, bool stripCodes = false)
    {
        var output = new StringBuilder();
        if (topicBar.FormattedPrimary is { } formatted)
        {
            AppendIrcFormattedRange(
                output,
                formatted,
                topicBar.PrimaryOffset,
                topicBar.StyledLength,
                theme,
                theme.TopicForeground,
                theme.TopicBackground,
                stripCodes);
        }

        output.Append(
            $"\u001b[{AnsiForeground(theme.TopicForeground)};{AnsiBackground(theme.TopicBackground)}m");
        output.Append(topicBar.Text.AsSpan(topicBar.StyledLength));
        output.Append(' ', topicBar.PaddingColumns);
        output.Append("\u001b[0m");
        return output.ToString();
    }

    private static void AppendIrcFormattedRange(
        StringBuilder output,
        IrcFormattedText formatted,
        int start,
        int length,
        TerminalTheme theme,
        ConsoleColor defaultColor,
        ConsoleColor defaultBackground,
        bool stripCodes)
    {
        if (length <= 0) return;

        var end = start + length;
        var runStart = 0;
        foreach (var run in formatted.Runs)
        {
            var runEnd = runStart + run.Text.Length;
            var sliceStart = Math.Max(start, runStart);
            var sliceEnd = Math.Min(end, runEnd);
            if (sliceEnd > sliceStart)
            {
                var (foreground, background) = FormattedColors(
                    theme, run.Style, defaultColor, defaultBackground, stripCodes);

                output.Append($"\u001b[{AnsiForeground(foreground)};{AnsiBackground(background)}m");
                if (!stripCodes && run.Style.Italic) output.Append("\u001b[3m");
                if (!stripCodes && run.Style.Underline) output.Append("\u001b[4m");

                AppendHyperlinkedRange(
                    output, formatted.PlainText, sliceStart, sliceEnd - sliceStart);
                output.Append("\u001b[0m");
            }
            if (runEnd >= end) break;
            runStart = runEnd;
        }
    }

    private static void AppendHyperlinkedRange(
        StringBuilder output,
        string text,
        int start,
        int length)
    {
        if (length <= 0) return;

        var end = Math.Min(text.Length, start + length);
        var cursor = start;
        foreach (var link in TerminalHyperlinkDetector.Find(text))
        {
            var linkStart = Math.Max(start, link.Start);
            var linkEnd = Math.Min(end, link.Start + link.Length);
            if (linkEnd <= linkStart) continue;

            if (linkStart > cursor)
            {
                output.Append(text, cursor, linkStart - cursor);
            }

            output.Append("\u001b]8;;")
                .Append(link.Target)
                .Append("\u001b\\")
                .Append(text, linkStart, linkEnd - linkStart)
                .Append("\u001b]8;;\u001b\\");
            cursor = linkEnd;
        }

        if (cursor < end)
        {
            output.Append(text, cursor, end - cursor);
        }
    }

    private void WriteStatusBarUnsafe(int width)
    {
        if (_fullScreen)
        {
            Console.Write(FormatStatusBarRow(_statusBar, _theme, width, WidthMode));
            return;
        }

        EraseCurrentRowUnsafe(width);
        foreach (var segment in BuildStatusBarSegments(_statusBar, _theme, width, WidthMode))
        {
            SetConsoleColorsUnsafe(segment.Foreground, _theme.StatusBackground);
            Console.Write(segment.Text);
        }
        ResetConsoleColorsUnsafe();
    }

    internal static string FormatStatusBarRow(
        StatusBarModel status,
        TerminalTheme theme,
        int width,
        TerminalWidthMode widthMode = TerminalWidthMode.Graphemes)
    {
        var output = new StringBuilder();
        ConsoleColor? foreground = null;
        foreach (var segment in BuildStatusBarSegments(status, theme, width, widthMode))
        {
            if (foreground != segment.Foreground)
            {
                output.Append("\u001b[")
                    .Append(AnsiForeground(segment.Foreground))
                    .Append(';')
                    .Append(AnsiBackground(theme.StatusBackground))
                    .Append('m');
                foreground = segment.Foreground;
            }
            output.Append(segment.Text);
        }
        output.Append("\u001b[0m");
        return output.ToString();
    }

    private static IReadOnlyList<(string Text, ConsoleColor Foreground)> BuildStatusBarSegments(
        StatusBarModel status,
        TerminalTheme theme,
        int width,
        TerminalWidthMode widthMode)
    {
        var segments = new List<(string Text, ConsoleColor Foreground)>();
        var activityLayout = CalculateStatusActivityLayout(status.Activity, width);
        var fullContext = string.Join(theme.StatusSeparator, status.Fields);
        var maximumContext = Math.Max(0, width - 1) - activityLayout.Width;
        var (visibleLength, contextColumns, ellipsis) = FitStatusContext(fullContext, maximumContext, widthMode);
        var paddedContext = fullContext[..visibleLength] +
            (ellipsis ? "…" : string.Empty) +
            new string(' ', maximumContext - contextColumns);

        if (ClipStatusWarning(status.Warning, visibleLength) is { } warning)
        {
            segments.Add((paddedContext[..warning.Start], theme.StatusForeground));
            segments.Add((
                paddedContext.Substring(warning.Start, warning.Length),
                ReadableStatusWarningColor(theme, warning)));
            segments.Add((
                paddedContext[(warning.Start + warning.Length)..],
                theme.StatusForeground));
        }
        else
        {
            segments.Add((paddedContext, theme.StatusForeground));
        }

        if (activityLayout.Width > 0)
        {
            segments.Add((" Act: ", theme.StatusForeground));
            for (var index = 0; index < activityLayout.VisibleCount; index++)
            {
                if (index > 0)
                {
                    segments.Add((",", theme.StatusForeground));
                }

                var entry = status.Activity[index];
                segments.Add((
                    entry.Number.ToString(),
                    ReadableActivityColor(
                        theme, entry.Kind, entry.IsSelfKick, entry.IsHighlighted)));
            }

            if (activityLayout.HiddenCount > 0)
            {
                if (activityLayout.VisibleCount > 0)
                {
                    segments.Add((",", theme.StatusForeground));
                }

                segments.Add((
                    $"+{activityLayout.HiddenCount}",
                    theme.StatusForeground));
            }
        }

        return segments;
    }

    internal static (int VisibleCount, int HiddenCount, int Width) CalculateStatusActivityLayout(
        IReadOnlyList<StatusActivity> activity,
        int width)
    {
        var budget = Math.Max(0, width - 1) / 2;
        if (activity.Count == 0)
        {
            return (0, 0, 0);
        }

        var visibleCount = 0;
        var activityWidth = " Act: ".Length;

        // First determine whether the complete list fits.
        while (visibleCount < activity.Count)
        {
            var additionalWidth = activity[visibleCount].Number.ToString().Length +
                (visibleCount > 0 ? 1 : 0);
            if (additionalWidth > budget - activityWidth)
            {
                break;
            }

            activityWidth += additionalWidth;
            visibleCount++;
        }

        if (visibleCount == activity.Count)
        {
            return (visibleCount, 0, activityWidth);
        }

        // Remove whole entries until the overflow count also fits.
        while (true)
        {
            var hiddenCount = activity.Count - visibleCount;
            var overflowWidth = $"+{hiddenCount}".Length +
                (visibleCount > 0 ? 1 : 0);
            if (activityWidth + overflowWidth <= budget)
            {
                return (visibleCount, hiddenCount, activityWidth + overflowWidth);
            }

            if (visibleCount == 0)
            {
                return (0, activity.Count, 0);
            }

            visibleCount--;
            activityWidth -= activity[visibleCount].Number.ToString().Length +
                (visibleCount > 0 ? 1 : 0);
        }
    }

    internal static (int VisibleLength, int Columns, bool Ellipsis) FitStatusContext(
        string context,
        int maximumColumns,
        TerminalWidthMode widthMode = TerminalWidthMode.Graphemes)
    {
        if (maximumColumns <= 0) return (0, 0, false);

        var fit = TerminalText.FitPrefix(context, maximumColumns, widthMode);
        if (fit.Length == context.Length)
        {
            return (fit.Length, fit.Columns, false);
        }

        if (maximumColumns == 1) return (0, 0, false);

        fit = TerminalText.FitPrefix(context, maximumColumns - 1, widthMode);
        return (fit.Length, fit.Columns + 1, true);
    }

    internal static StatusWarning? ClipStatusWarning(StatusWarning? warning, int visibleLength)
    {
        if (warning is null ||
            warning.Start < 0 ||
            warning.Start >= visibleLength ||
            warning.Length <= 0)
        {
            return null;
        }

        var available = visibleLength - warning.Start;
        return warning.Length <= available
            ? warning
            : warning with { Length = available };
    }

    internal static ConsoleColor ReadableStatusWarningColor(
        TerminalTheme theme,
        StatusWarning warning) =>
        ReadableStatusColor(
            theme,
            warning.Severity == LagMeterSeverity.Severe
                ? theme.Error
                : theme.Warning);

    internal static ConsoleColor ReadableActivityColor(
        TerminalTheme theme,
        SessionEventKind kind,
        bool isSelfKick = false,
        bool isHighlighted = false) =>
        ReadableStatusColor(
            theme,
            isSelfKick ? theme.Kick :
            isHighlighted ? theme.Highlight :
            theme.EventColor(kind));

    internal static ConsoleColor ReadableStatusColor(TerminalTheme theme, ConsoleColor color)
    {
        if (color != theme.StatusBackground) return color;
        return theme.StatusForeground == theme.StatusBackground
            ? ConsoleColor.White
            : theme.StatusForeground;
    }

    private void SetConsoleColorsUnsafe(ConsoleColor foreground, ConsoleColor background)
    {
        if (_virtualTerminalEnabled)
        {
            Console.Write($"\u001b[{AnsiForeground(foreground)};{AnsiBackground(background)}m");
        }
        else if (HasInteractiveConsole)
        {
            Console.ForegroundColor = foreground;
            Console.BackgroundColor = background;
        }
    }

    private void ResetConsoleColorsUnsafe()
    {
        if (_virtualTerminalEnabled) Console.Write("\u001b[0m");
        else if (HasInteractiveConsole) Console.ResetColor();
    }

    internal static int AnsiForeground(ConsoleColor color) => color switch
    {
        ConsoleColor.Black => 30,
        ConsoleColor.DarkRed => 31,
        ConsoleColor.DarkGreen => 32,
        ConsoleColor.DarkYellow => 33,
        ConsoleColor.DarkBlue => 34,
        ConsoleColor.DarkMagenta => 35,
        ConsoleColor.DarkCyan => 36,
        ConsoleColor.Gray => 37,
        ConsoleColor.DarkGray => 90,
        ConsoleColor.Red => 91,
        ConsoleColor.Green => 92,
        ConsoleColor.Yellow => 93,
        ConsoleColor.Blue => 94,
        ConsoleColor.Magenta => 95,
        ConsoleColor.Cyan => 96,
        ConsoleColor.White => 97,
        _ => 37
    };

    internal static int AnsiBackground(ConsoleColor color) => AnsiForeground(color) + 10;

    private void WriteLine(string text, ConsoleColor color)
    {
        lock (_consoleLock)
        {
            BeginOutputUnsafe();
            WriteColoredUnsafe(text, color);
            Console.WriteLine();
            EndOutputUnsafe();
        }
    }

    private WrappedEvent WrapEvent(SessionEvent sessionEvent, string bufferName, int width)
    {
        var semantics = SessionEventPresentation.From(sessionEvent);
        var prefix = EventPrefix(sessionEvent, bufferName);

        var defaultColor = _theme.EventColor(sessionEvent);

        if (sessionEvent.Kind is SessionEventKind.Message or SessionEventKind.Action &&
            semantics.Nick is { } nick && semantics.Message is { } message)
        {
            var formatted = sessionEvent.FormattedContent ?? IrcTextFormatting.Parse(message);
            var isAction = sessionEvent.Kind == SessionEventKind.Action;
            var displayNick = !isAction && _theme.ShowNickPrefix ? $"{semantics.NickPrefix}{nick}" : nick;
            var opening = isAction ? "* " : "<";
            var closing = isAction ? " " : "> ";
            if (sessionEvent.IsPlaintextInFishChannel)
            {
                opening = "!";
                closing = "! ";
            }

            if (sessionEvent.IsHighlighted)
            {
                var bodyColor = isAction ? _theme.Action : _theme.Normal;
                var timestampColor = semantics.IsHighlightEcho
                    ? _theme.Dim
                    : isAction ? _theme.Action : _theme.Message;
                var sourceText = semantics.IsHighlightEcho && semantics.Source is { } source
                    ? $"[{source}] "
                    : string.Empty;

                return WrapFormatted(
                    prefix + sourceText + opening + displayNick + closing,
                    formatted,
                    bodyColor,
                    [
                        (prefix, timestampColor),
                        (sourceText, _theme.Accent),
                        (opening, bodyColor),
                        (displayNick, _theme.Highlight),
                        (closing, bodyColor)
                    ]);
            }

            return WrapFormatted(prefix + opening + displayNick + closing, formatted, defaultColor);
        }

        if (sessionEvent.Kind == SessionEventKind.Notice &&
            semantics.Subtype != SessionEventSubtype.Ctcp &&
            semantics.Nick is { } noticeNick && semantics.Message is { } noticeMessage)
        {
            return WrapFormatted(
                $"{prefix}-{noticeNick}- ",
                sessionEvent.FormattedContent ?? IrcTextFormatting.Parse(noticeMessage),
                defaultColor);
        }

        if (sessionEvent.Fields?.GetValueOrDefault("event") == "read.output")
        {
            var formatted = sessionEvent.FormattedContent ?? IrcTextFormatting.Parse(sessionEvent.Text);
            return new WrappedEvent(
                TerminalWordWrapper.Wrap(
                    string.Empty,
                    string.Empty,
                    formatted.PlainText,
                    width,
                    WidthMode,
                    preserveWhitespace: true),
                formatted.PlainText,
                formatted,
                defaultColor);
        }

        if (sessionEvent.Fields?.GetValueOrDefault("event") == "script.output")
        {
            return WrapFormatted(
                prefix,
                sessionEvent.FormattedContent ?? IrcTextFormatting.Parse(sessionEvent.Text),
                defaultColor);
        }

        var text = FormatSemanticEvent(sessionEvent);
        if (sessionEvent.FormattedContent is { } formattedContent &&
            text.EndsWith(formattedContent.PlainText, StringComparison.Ordinal))
        {
            var leadingText = text[..(text.Length - formattedContent.PlainText.Length)];
            return WrapFormatted(prefix + leadingText, formattedContent, defaultColor);
        }

        return new WrappedEvent(TerminalWordWrapper.Wrap(prefix, text, width, WidthMode), text, null, defaultColor);

        WrappedEvent WrapFormatted(
            string leading,
            IrcFormattedText formatted,
            ConsoleColor color,
            (string Text, ConsoleColor Color)[]? highlightLeading = null) =>
            new(
                TerminalWordWrapper.Wrap(
                    leading,
                    string.Empty,
                    formatted.PlainText,
                    width,
                    WidthMode,
                    preserveWhitespace: formatted.Runs.Any(
                        run => run.Style.Background is not null || run.Style.Reverse)),
                formatted.PlainText,
                formatted,
                color,
                highlightLeading);
    }

    private void WriteWrappedEventRows(
        SessionEvent sessionEvent,
        string bufferName,
        int skipRows,
        int takeRows,
        int width)
    {
        lock (_consoleLock)
        {
            var wrapped = WrapEvent(sessionEvent, bufferName, width);
            var end = (int)Math.Min(wrapped.Lines.Count, (long)skipRows + takeRows);
            if (skipRows >= end) return;

            BeginOutputUnsafe();
            for (var index = skipRows; index < end; index++)
            {
                var line = wrapped.Lines[index];
                if (index == 0 && wrapped.HighlightLeading is { } highlightLeading)
                {
                    foreach (var (text, color) in highlightLeading)
                    {
                        if (text.Length > 0) WriteColoredUnsafe(text, color);
                    }
                }
                else
                {
                    WriteColoredUnsafe(line.Leading, wrapped.Color);
                }

                if (wrapped.Formatted is { } formatted)
                {
                    WriteIrcFormattedRangeUnsafe(
                        formatted, line.TextOffset, line.Text.Length, wrapped.Color);
                }
                else
                {
                    WriteColoredEventRangeUnsafe(
                        wrapped.Text, line.TextOffset, line.Text.Length, wrapped.Color);
                }

                Console.WriteLine();
            }

            EndOutputUnsafe();
        }
    }

    private sealed record WrappedEvent(
        IReadOnlyList<WrappedTerminalLine> Lines,
        string Text,
        IrcFormattedText? Formatted,
        ConsoleColor Color,
        (string Text, ConsoleColor Color)[]? HighlightLeading = null);

    private void WriteIrcFormattedRangeUnsafe(
        IrcFormattedText formatted,
        int start,
        int length,
        ConsoleColor defaultColor,
        ConsoleColor defaultBackground = ConsoleColor.Black)
    {
        if (length <= 0) return;

        if (_virtualTerminalEnabled)
        {
            var output = new StringBuilder();
            AppendIrcFormattedRange(
                output, formatted, start, length, _theme, defaultColor, defaultBackground, _stripCodes);
            Console.Write(output.ToString());
            return;
        }

        var end = start + length;
        var runStart = 0;
        foreach (var run in formatted.Runs)
        {
            var runEnd = runStart + run.Text.Length;
            var sliceStart = Math.Max(start, runStart);
            var sliceEnd = Math.Min(end, runEnd);
            if (sliceEnd > sliceStart)
            {
                var (foreground, background) = FormattedColors(
                    _theme, run.Style, defaultColor, defaultBackground, _stripCodes);
                SetConsoleColorsUnsafe(foreground, background);
                Console.Write(formatted.PlainText.AsSpan(sliceStart, sliceEnd - sliceStart));
                ResetConsoleColorsUnsafe();
            }
            if (runEnd >= end) break;
            runStart = runEnd;
        }
    }

    private static (ConsoleColor Foreground, ConsoleColor Background) FormattedColors(
        TerminalTheme theme,
        IrcTextStyle style,
        ConsoleColor defaultColor,
        ConsoleColor defaultBackground,
        bool stripCodes)
    {
        var foreground = FormattedForeground(theme, style, defaultColor, stripCodes);
        if (stripCodes) return (foreground, defaultBackground);

        var background = IrcColor(style.Background, defaultBackground);
        if (style.Reverse) (foreground, background) = (background, foreground);
        if (style.Bold) foreground = Brighten(foreground);
        return (foreground, background);
    }

    internal static ConsoleColor FormattedForeground(
        TerminalTheme theme,
        IrcTextStyle style,
        ConsoleColor fallback,
        bool stripCodes = false)
    {
        var baseColor = style.ForegroundRole is { } role
            ? theme.RoleColor(role)
            : style.BaseForeground ?? fallback;

        return stripCodes ? baseColor : IrcColor(style.Foreground, baseColor);
    }

    internal static ConsoleColor IrcColor(int? color, ConsoleColor fallback)
    {
        if (color is null) return fallback;
        if (color is >= 0 and <= 15) return BaseIrcColors[color.Value];
        if (color is < 16 or > 98) return fallback;
        var rgb = ExtendedIrcColors[color.Value - 16];
        return ConsolePalette.MinBy(entry => ColorDistance(rgb, entry.Rgb)).Color;
    }

    private static long ColorDistance(int left, int right)
    {
        var red = (left >> 16 & 0xff) - (right >> 16 & 0xff);
        var green = (left >> 8 & 0xff) - (right >> 8 & 0xff);
        var blue = (left & 0xff) - (right & 0xff);
        return red * red + green * green + blue * blue;
    }

    private static readonly ConsoleColor[] BaseIrcColors =
    [
        ConsoleColor.White, ConsoleColor.Black, ConsoleColor.DarkBlue, ConsoleColor.DarkGreen,
        ConsoleColor.Red, ConsoleColor.DarkRed, ConsoleColor.DarkMagenta, ConsoleColor.DarkYellow,
        ConsoleColor.Yellow, ConsoleColor.Green, ConsoleColor.DarkCyan, ConsoleColor.Cyan,
        ConsoleColor.Blue, ConsoleColor.Magenta, ConsoleColor.DarkGray, ConsoleColor.Gray
    ];

    private static readonly int[] ExtendedIrcColors =
    [
        0x470000, 0x472100, 0x474700, 0x324700, 0x004700, 0x00472c, 0x004747, 0x002747,
        0x000047, 0x2e0047, 0x470047, 0x47002a, 0x740000, 0x743a00, 0x747400, 0x517400,
        0x007400, 0x007449, 0x007474, 0x004074, 0x000074, 0x4b0074, 0x740074, 0x740045,
        0xb50000, 0xb56300, 0xb5b500, 0x7db500, 0x00b500, 0x00b571, 0x00b5b5, 0x0063b5,
        0x0000b5, 0x7500b5, 0xb500b5, 0xb5006b, 0xff0000, 0xff8c00, 0xffff00, 0xb2ff00,
        0x00ff00, 0x00ffa0, 0x00ffff, 0x008cff, 0x0000ff, 0xa500ff, 0xff00ff, 0xff0098,
        0xff5959, 0xffb459, 0xffff71, 0xcfff60, 0x6fff6f, 0x65ffc9, 0x6dffff, 0x59b4ff,
        0x5959ff, 0xc459ff, 0xff66ff, 0xff59bc, 0xff9c9c, 0xffd39c, 0xffff9c, 0xe2ff9c,
        0x9cff9c, 0x9cffdb, 0x9cffff, 0x9cd3ff, 0x9c9cff, 0xdc9cff, 0xff9cff, 0xff94d3,
        0x000000, 0x131313, 0x282828, 0x363636, 0x4d4d4d, 0x656565, 0x818181, 0x9f9f9f,
        0xbcbcbc, 0xe2e2e2, 0xffffff
    ];

    private static readonly (ConsoleColor Color, int Rgb)[] ConsolePalette =
    [
        (ConsoleColor.Black, 0x000000), (ConsoleColor.DarkBlue, 0x000080),
        (ConsoleColor.DarkGreen, 0x008000), (ConsoleColor.DarkCyan, 0x008080),
        (ConsoleColor.DarkRed, 0x800000), (ConsoleColor.DarkMagenta, 0x800080),
        (ConsoleColor.DarkYellow, 0x808000), (ConsoleColor.Gray, 0xc0c0c0),
        (ConsoleColor.DarkGray, 0x808080), (ConsoleColor.Blue, 0x0000ff),
        (ConsoleColor.Green, 0x00ff00), (ConsoleColor.Cyan, 0x00ffff),
        (ConsoleColor.Red, 0xff0000), (ConsoleColor.Magenta, 0xff00ff),
        (ConsoleColor.Yellow, 0xffff00), (ConsoleColor.White, 0xffffff)
    ];

    private static ConsoleColor Brighten(ConsoleColor color) => color switch
    {
        ConsoleColor.Black => ConsoleColor.DarkGray,
        ConsoleColor.DarkBlue => ConsoleColor.Blue,
        ConsoleColor.DarkGreen => ConsoleColor.Green,
        ConsoleColor.DarkCyan => ConsoleColor.Cyan,
        ConsoleColor.DarkRed => ConsoleColor.Red,
        ConsoleColor.DarkMagenta => ConsoleColor.Magenta,
        ConsoleColor.DarkYellow => ConsoleColor.Yellow,
        ConsoleColor.Gray => ConsoleColor.White,
        _ => color
    };

    private void WriteColoredEventRangeUnsafe(string text, int start, int length, ConsoleColor color)
    {
        if (length <= 0) return;
        if (!_virtualTerminalEnabled)
        {
            WriteColoredUnsafe(text.AsSpan(start, length), color);
            return;
        }

        var output = new StringBuilder();
        AppendHyperlinkedRange(output, text, start, length);
        WriteColoredUnsafe(output.ToString(), color);
    }

    private void BeginOutputUnsafe()
    {
        if (_eventBatchDepth > 0)
        {
            if (_eventBatchOutputStarted) return;
            _eventBatchOutputStarted = true;
        }
        if (!_redrawing && _chromeVisible && HasInteractiveConsole) ClearInputUnsafe();
        if (!_redrawing && HasInteractiveConsole && _topicBarWasVisible) ClearTopicBarRowUnsafe(Math.Max(2, Console.BufferWidth));
    }

    private void EndOutputUnsafe()
    {
        ResetConsoleColorsUnsafe();
        if (_eventBatchDepth > 0) return;
        FinishOutputUnsafe();
    }

    private void FinishOutputUnsafe()
    {
        if (!_redrawing && _chromeVisible && HasInteractiveConsole)
        {
            ReserveChromeRowsUnsafe();
            _renderTop = Console.CursorTop;
            RenderInputUnsafe();
            SetCursorVisibleUnsafe(_readingInput);
        }
    }

    private void WriteColoredUnsafe(ReadOnlySpan<char> text, ConsoleColor color)
    {
        if (_virtualTerminalEnabled)
        {
            Console.Write(string.Create(
                CultureInfo.InvariantCulture,
                $"\u001b[{AnsiForeground(color)}m{text}\u001b[0m"));
            return;
        }

        if (HasInteractiveConsole) Console.ForegroundColor = color;
        Console.Write(text);
        ResetConsoleColorsUnsafe();
    }

    private void ClearTopicBarRowUnsafe(int width)
    {
        var left = Console.CursorLeft;
        var top = Console.CursorTop;
        var barTop = Math.Clamp(Console.WindowTop, 0, Console.BufferHeight - 1);
        Console.SetCursorPosition(0, barTop);
        EraseCurrentRowUnsafe(width);
        Console.SetCursorPosition(Math.Min(left, width - 1), Math.Min(top, Console.BufferHeight - 1));
    }

    private void EraseCurrentRowUnsafe(int width)
    {
        Console.ResetColor();
        if (_fullScreen)
        {
            Console.Write("\u001b[2K\r");
        }
        else
        {
            Console.Write(new string(' ', Math.Max(1, width - 1)));
            Console.SetCursorPosition(0, Console.CursorTop);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetConsoleMode(IntPtr consoleHandle, out uint mode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleMode(IntPtr consoleHandle, uint mode);
}
