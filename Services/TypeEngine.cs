using GClient.Interop;

namespace GClient.Services;

public enum TypeOrder { TopToBottom, BottomToTop, Random, SelectedOnly }

/// <summary>
/// Receives the keystrokes produced by <see cref="TypeEngine"/>. The default
/// implementation sends real SendInput events; tests can substitute a fake.
/// </summary>
public interface ITypeSink
{
    void Char(char c);
    void Enter();
    void ShiftEnter();
}

public sealed class NativeTypeSink : ITypeSink
{
    public static readonly NativeTypeSink Instance = new();

    public void Char(char c) => Native.TypeChar(c);
    public void Enter() => Native.TypeVk(Native.VK_RETURN);
    public void ShiftEnter() => Native.TypeShiftEnter();
}

/// <summary>
/// Types a message list with SendInput Unicode events, so characters arrive as
/// real keystrokes (works in games / full-screen apps that ignore WM_CHAR).
/// Supports pausing in place and resuming from the exact message and character.
/// </summary>
public sealed class TypeEngine
{
    /// <summary>
    /// The start / resume hotkey is usually still physically held when the engine
    /// starts. Typing immediately can interleave with the key-up and duplicate the
    /// first character ("tttt..."), so every run waits briefly before the first key.
    /// </summary>
    private const int StartGraceMs = 80;

    private readonly struct TypeToken
    {
        public readonly char Char;
        public readonly bool IsBreak;

        public TypeToken(char c, bool isBreak = false)
        {
            Char = c;
            IsBreak = isBreak;
        }
    }

    private readonly ITypeSink _sink;
    private readonly int _startGraceMs;
    private readonly object _gate = new();

    private Thread? _thread;
    private volatile bool _running;
    private volatile bool _paused;
    private volatile bool _resetting;
    private volatile bool _lineBreakShiftEnter = true;
    private int _sentCount;

    // Session snapshot: fixed for the whole start -> pause -> resume -> finish run.
    private List<string>? _messages;
    private List<TypeToken>? _tokens;
    private int _charDelayMs;
    private int _lineDelayMs;
    private int _jitterMs;
    private int _selectedIndex;
    private int _limit;
    private TypeOrder _order;
    private bool _enterAfter;
    private Random _rnd = new();

    // Cursor: exactly where the next keystroke will continue.
    private int _sent;
    private int _listCursor;
    private int _msgIndex = -1;
    private int _cursor;
    private bool _inMessage;

    public TypeEngine(ITypeSink? sink = null, int startGraceMs = StartGraceMs)
    {
        _sink = sink ?? NativeTypeSink.Instance;
        _startGraceMs = Math.Max(0, startGraceMs);
    }

    /// <summary>True while the worker thread is actively typing.</summary>
    public bool IsRunning => _running;

    /// <summary>True while a session is paused, preserving its exact position.</summary>
    public bool IsPaused => _paused;

    /// <summary>How a line break inside a message is sent: Shift+Enter or Enter.</summary>
    public bool LineBreakShiftEnter
    {
        get => _lineBreakShiftEnter;
        set => _lineBreakShiftEnter = value;
    }

    public int SentCount => Volatile.Read(ref _sentCount);

    public string? CurrentMessage
    {
        get
        {
            lock (_gate)
                return _inMessage && _messages is not null && _msgIndex >= 0 ? _messages[_msgIndex] : null;
        }
    }

    /// <summary>Index of the next character / line-break token in the current message.</summary>
    public int CharIndex
    {
        get { lock (_gate) return _cursor; }
    }

    public event Action<string>? MessageSent;
    public event Action? Stopped;
    /// <summary>Raised when the requested repeat count finished on its own.</summary>
    public event Action? Completed;

    public bool Start(IReadOnlyList<string> messages, int charDelayMs, int lineDelayMs, int jitterMs, TypeOrder order,
                      bool enterAfter, int selectedIndex, int repeatCount, bool infinite, bool lineBreakShiftEnter = true)
    {
        var list = messages.Where(m => !string.IsNullOrWhiteSpace(m)).ToList();
        if (list.Count == 0) return false;

        lock (_gate)
        {
            if (_running || _paused) return false;

            _messages = list;
            _charDelayMs = Math.Clamp(charDelayMs, 0, 2000);
            _lineDelayMs = Math.Clamp(lineDelayMs, 50, 3_600_000);
            _jitterMs = Math.Clamp(jitterMs, 0, 60_000);
            _order = order;
            _enterAfter = enterAfter;
            _selectedIndex = selectedIndex;
            _lineBreakShiftEnter = lineBreakShiftEnter;
            _limit = infinite
                ? int.MaxValue
                : (int)Math.Min(int.MaxValue, (long)Math.Clamp(repeatCount, 1, 100_000) * list.Count);

            _sent = 0;
            _listCursor = order == TypeOrder.BottomToTop ? list.Count - 1 : 0;
            _msgIndex = -1;
            _cursor = 0;
            _inMessage = false;
            _tokens = null;
            _rnd = new Random(unchecked((int)DateTime.Now.Ticks));
            Volatile.Write(ref _sentCount, 0);

            _resetting = false;
            _paused = false;
            _running = true;
            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "GClient.TypeEngine"
            };
            _thread.Start();
            return true;
        }
    }

    /// <summary>
    /// Freezes the session at its exact message / character and keeps it for a
    /// later <see cref="Resume"/>. Returns false if the run already finished.
    /// </summary>
    public bool Pause()
    {
        Thread? thread = null;
        lock (_gate)
        {
            if (!_running) return false;
            _running = false;
            thread = _thread;
        }

        if (thread is not null && thread != Thread.CurrentThread)
        {
            try { thread.Join(2000); } catch { }
        }

        lock (_gate)
            return _paused && !_running && _messages is not null;
    }

    /// <summary>Continues a paused session from the exact spot where it stopped.</summary>
    public bool Resume()
    {
        lock (_gate)
        {
            if (!_paused || _running || _messages is null) return false;

            _paused = false;
            _resetting = false;
            _running = true;
            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "GClient.TypeEngine"
            };
            _thread.Start();
            return true;
        }
    }

    /// <summary>
    /// Hard stop: clears the saved position and sent count without raising
    /// Completed. Used by Reset, auto-reset and application shutdown.
    /// </summary>
    public bool Reset()
    {
        Thread? thread = null;
        bool hadSession;
        lock (_gate)
        {
            hadSession = _running || _paused || _messages is not null || SentCount > 0;
            if (!hadSession) return false;
            _resetting = true;
            _running = false;
            _paused = false;
            thread = _thread;
        }

        if (thread is not null && thread != Thread.CurrentThread)
        {
            try { thread.Join(2000); } catch { }
        }

        lock (_gate)
        {
            _thread = null;
            _running = false;
            _paused = false;
            _resetting = false;
            ClearSessionLocked();
            Volatile.Write(ref _sentCount, 0);
        }

        Stopped?.Invoke();
        return true;
    }

    /// <summary>Legacy hard stop; equivalent to Reset.</summary>
    public void Stop() => Reset();

    private void Run()
    {
        bool naturalFinish = false;
        try
        {
            // Grace period: let the hotkey's key-up reach the target first.
            if (!Delay(_startGraceMs)) return;

            while (_running)
            {
                if (!_inMessage)
                {
                    if (_sent >= _limit) { naturalFinish = true; break; }
                    BeginNextMessage();
                }

                string? msg;
                lock (_gate)
                    msg = _messages is not null && _msgIndex >= 0 ? _messages[_msgIndex] : null;

                if (!TypeMessage()) return;
                if (msg is not null) CompleteMessage(msg);

                if (_sent >= _limit) { naturalFinish = true; break; }

                if (!Delay(_lineDelayMs)) return;
            }
        }
        finally
        {
            lock (_gate)
            {
                _thread = null;
                _running = false;
                if (naturalFinish || _resetting || _messages is null)
                    ClearSessionLocked();
                else
                    _paused = true;
            }

            if (naturalFinish) Completed?.Invoke();
        }
    }

    private void BeginNextMessage()
    {
        lock (_gate)
        {
            var list = _messages!;
            int idx;

            switch (_order)
            {
                case TypeOrder.SelectedOnly:
                    idx = Math.Clamp(_selectedIndex, 0, list.Count - 1);
                    break;
                case TypeOrder.BottomToTop:
                    idx = Math.Clamp(_listCursor, 0, list.Count - 1);
                    _listCursor = idx - 1;
                    if (_listCursor < 0) _listCursor = list.Count - 1;
                    break;
                case TypeOrder.Random:
                    idx = _rnd.Next(list.Count);
                    break;
                default:
                    idx = Math.Clamp(_listCursor, 0, list.Count - 1);
                    _listCursor = idx + 1;
                    if (_listCursor >= list.Count) _listCursor = 0;
                    break;
            }

            _msgIndex = idx;
            _tokens = Tokenize(list[idx]);
            _cursor = 0;
            _inMessage = true;
        }
    }

    /// <summary>
    /// Sends the rest of the current message. Returns false when interrupted by
    /// pause / reset; the cursor has already advanced past every sent token.
    /// </summary>
    private bool TypeMessage()
    {
        while (true)
        {
            if (!_running) return false;

            TypeToken? token = null;
            bool finalEnter = false;

            lock (_gate)
            {
                if (_tokens is null) return false;

                if (_cursor < _tokens.Count)
                    token = _tokens[_cursor];
                else if (_enterAfter && _cursor == _tokens.Count)
                    finalEnter = true;
                else
                    return true;
            }

            if (token.HasValue)
            {
                var step = token.Value;
                if (step.IsBreak)
                {
                    if (_lineBreakShiftEnter) _sink.ShiftEnter();
                    else _sink.Enter();
                }
                else
                {
                    _sink.Char(step.Char);
                }

                lock (_gate) _cursor++;

                int delay = JitteredDelay(_rnd, _charDelayMs, _jitterMs);
                if (delay > 0 && !Delay(delay)) return false;
            }
            else if (finalEnter)
            {
                _sink.Enter();
                lock (_gate) _cursor++;
                return true;
            }
        }
    }

    private void CompleteMessage(string msg)
    {
        lock (_gate)
        {
            _inMessage = false;
            _tokens = null;
            _cursor = 0;
            _msgIndex = -1;
            _sent++;
            Volatile.Write(ref _sentCount, _sent);
        }

        MessageSent?.Invoke(msg);
    }

    private void ClearSessionLocked()
    {
        _messages = null;
        _tokens = null;
        _inMessage = false;
        _msgIndex = -1;
        _cursor = 0;
        _sent = 0;
        _limit = 0;
        _paused = false;
    }

    /// <summary>
    /// Splits a message into characters and line-break tokens. CRLF, lone CR and
    /// lone LF each count as a single line break; every other char is one token.
    /// </summary>
    private static List<TypeToken> Tokenize(string text)
    {
        var tokens = new List<TypeToken>(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                tokens.Add(new TypeToken('\n', isBreak: true));
            }
            else if (c == '\n')
            {
                tokens.Add(new TypeToken('\n', isBreak: true));
            }
            else
            {
                tokens.Add(new TypeToken(c));
            }
        }
        return tokens;
    }

    /// <summary>Widens a keystroke interval into a human-looking +/- window.</summary>
    private static int JitteredDelay(Random rnd, int baseMs, int jitterMs)
    {
        if (jitterMs <= 0) return baseMs;
        int low = Math.Max(0, baseMs - jitterMs);
        int high = Math.Max(low + 1, baseMs + jitterMs);
        return rnd.Next(low, high + 1);
    }

    /// <summary>Sleeps in small slices so Pause / Reset are honoured promptly.</summary>
    private bool Delay(int ms)
    {
        if (ms <= 0) return _running;

        long until = Environment.TickCount64 + ms;
        while (_running && Environment.TickCount64 < until)
        {
            long left = until - Environment.TickCount64;
            if (left <= 0) break;
            Thread.Sleep((int)Math.Min(10, left));
        }
        return _running;
    }
}
