// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using Kodo.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Kodo;

public sealed class ConsoleTerminal : Control
{
    private static readonly Color[] AnsiPalette =
    [
        Color.FromRgb(12,  12,  12),
        Color.FromRgb(197, 15,  31),
        Color.FromRgb(19,  161, 14),
        Color.FromRgb(193, 156, 0),
        Color.FromRgb(0,   55,  218),
        Color.FromRgb(136, 23,  152),
        Color.FromRgb(58,  150, 221),
        Color.FromRgb(204, 204, 204),
        Color.FromRgb(118, 118, 118),
        Color.FromRgb(231, 72,  86),
        Color.FromRgb(22,  198, 12),
        Color.FromRgb(249, 241, 165),
        Color.FromRgb(59,  120, 255),
        Color.FromRgb(180, 0,   158),
        Color.FromRgb(97,  214, 214),
        Color.FromRgb(242, 242, 242),
    ];

    private static readonly Color DefaultFg = Color.FromRgb(226, 228, 235);
    private static readonly Color DefaultBg = Color.FromRgb(18, 17, 24);

    private const double BaseCellW = 8.7;
    private const double BaseCellH = 19.0;
    private const double BaseFontSize = 13.5;
    private const double MinTextScale = 0.75;
    private const double MaxTextScale = 1.75;

    private double _textScale = 1.0;

    public double TextScale
    {
        get => _textScale;
        set
        {
            var normalized = Math.Clamp(Math.Round(value * 20) / 20, MinTextScale, MaxTextScale);
            if (Math.Abs(normalized - _textScale) < 0.001) return;
            _textScale = normalized;
            if (HasLiveProcess)
            {
                var (cols, rows) = CalcSize();
                Resize(cols, rows);
            }
            InvalidateVisual();
            TextScaleChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public event EventHandler? TextScaleChanged;

    private double CellWidth => BaseCellW * _textScale;
    private double CellHeight => BaseCellH * _textScale;
    private double TextFontSize => BaseFontSize * _textScale;

    private const uint WaitObject0 = 0;

    private readonly object _lock = new();
    private TermCell[,] _cells = new TermCell[24, 80];
    private int _rows = 24, _cols = 80;
    private int _cursorRow, _cursorCol;
    private bool _cursorVisible = true;

    private int _maxScrollbackLines = 5000;

    public int MaxScrollbackLines
    {
        get => _maxScrollbackLines;
        set => _maxScrollbackLines = Math.Clamp(value, 200, 200000);
    }
    private readonly List<TermCell[]> _scrollback = new();
    private int _scrollOffset;

    private Color _fg = DefaultFg, _bg = DefaultBg;
    private bool _bold, _underline, _reverse;

    private TermCell[,]? _altCells;
    private int _altCursorRow, _altCursorCol;
    private bool _altActive;
    private int _scrollTop, _scrollBottom = int.MaxValue;
    private int _savedRow, _savedCol;
    private Color _savedFg = DefaultFg, _savedBg = DefaultBg;
    private bool _savedBold, _savedUnderline, _savedReverse;
    private const string WideContinuation = "\uFFFF";

    private Color _selectionBg = Color.FromArgb(120, 140, 0, 255);
    private Color _cursorColor = Color.FromRgb(190, 120, 255);
    private Color _cursorForeground = Color.FromRgb(255, 255, 255);
    private readonly ConcurrentDictionary<(Color Foreground, Color Background), Color> _contrastColorCache = new();
    private bool _selecting;
    private (int Row, int Col)? _selStart;
    private (int Row, int Col)? _selEnd;

    private bool _bracketedPasteMode;

    private Color _searchMatchBg = Color.FromArgb(90, 140, 0, 255);
    private Color _searchCurrentBg = Color.FromArgb(190, 140, 0, 255);
    private bool _searchActive;
    private readonly StringBuilder _searchQuery = new();
    private readonly List<(int AbsRow, int Col, int Len)> _searchMatches = new();
    private int _searchIndex = -1;
    private int _searchRowCount;
    private bool _searchMatchCase;
    private bool _searchWholeWord;
    private bool _searchUseRegex;

    private TerminalParseState _parseState = TerminalParseState.Ground;
    private readonly StringBuilder _csiParam = new();
    private readonly StringBuilder _oscBuf = new();

    private IntPtr _hPcon = IntPtr.Zero;
    private IntPtr _hProcess = IntPtr.Zero;
    private IntPtr _hThread = IntPtr.Zero;
    private System.Diagnostics.Process? _unixProcess;
    private System.Diagnostics.Process? _ptyProcess;
    private int _unixMasterFd = -1;
    private int _unixChildPid = -1;
    private Stream? _writeStream;
    private Stream? _readStream;
    private CancellationTokenSource? _cts;
    private TerminalProcessHandle? _attached;

    private long _suppressOutputUntilTick;

    private readonly DispatcherTimer _blinkTimer;
    private bool _cursorBlinkOn = true;

    public ConsoleTerminal()
    {
        Focusable = true;
        ClipToBounds = true;
        ContextMenu = CreateTerminalContextMenu();

        _blinkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(530) };
        _blinkTimer.Tick += (_, _) =>
        {
            if (!IsVisible || !HasLiveProcess || _scrollOffset != 0) return;
            _cursorBlinkOn = !_cursorBlinkOn;
            InvalidateVisual();
        };
        _blinkTimer.Start();

        AttachedToVisualTree += (_, _) =>
        {
            Focus();
            if (HasLiveProcess) _blinkTimer.Start();
        };
        DetachedFromVisualTree += (_, _) => _blinkTimer.Stop();
    }

    public event EventHandler<TerminalProcessHandle>? SessionExited;

    public event EventHandler<TerminalProcessHandle>? DetachedSessionExited;

    public event EventHandler<string>? TitleChanged;

    public event EventHandler<string>? WorkingDirectoryChanged;

    public event EventHandler<string>? LearningRequested;

    public IReadOnlyDictionary<string, KeyGesture>? Keybinds { get; set; }

    public IReadOnlySet<string>? DisabledKeybinds { get; set; }

    public void ApplyKodoTheme(Color background, Color foreground, Color accent, Color muted)
    {
        lock (_lock)
        {
            var oldBackground = _terminalBackground;
            var oldForeground = _terminalForeground;
            _terminalBackground = background;
            _terminalForeground = foreground;
            _selectionBg = Color.FromArgb(105, accent.R, accent.G, accent.B);
            _searchMatchBg = Color.FromArgb(90, accent.R, accent.G, accent.B);
            _searchCurrentBg = Color.FromArgb(190, accent.R, accent.G, accent.B);
            _cursorColor = accent;
            _cursorForeground = GetReadableTerminalForeground(accent);
            _mutedColor = muted;
            _contrastColorCache.Clear();
            if (_fg == oldForeground) _fg = foreground;
            if (_bg == oldBackground) _bg = background;
            if (_savedFg == oldForeground) _savedFg = foreground;
            if (_savedBg == oldBackground) _savedBg = background;
            for (var row = 0; row < _cells.GetLength(0); row++)
                for (var col = 0; col < _cells.GetLength(1); col++)
                {
                    var cell = _cells[row, col];
                    if (cell.Fg == oldForeground || cell.Bg == oldBackground)
                        _cells[row, col] = cell with
                        {
                            Fg = cell.Fg == oldForeground ? foreground : cell.Fg,
                            Bg = cell.Bg == oldBackground ? background : cell.Bg
                        };
                }
            foreach (var line in _scrollback)
                for (var col = 0; col < line.Length; col++)
                {
                    var cell = line[col];
                    if (cell.Fg == oldForeground || cell.Bg == oldBackground)
                        line[col] = cell with
                        {
                            Fg = cell.Fg == oldForeground ? foreground : cell.Fg,
                            Bg = cell.Bg == oldBackground ? background : cell.Bg
                        };
                }
        }
        InvalidateVisual();
    }

    private static Color GetReadableTerminalForeground(Color background)
    {
        return EnsureContrast(Color.FromRgb(255, 255, 255), background);
    }

    private Color EnsureTerminalContrast(Color foreground, Color background)
    {
        if (RelativeLuminance(_terminalBackground) < 0.45) return foreground;
        if (_contrastColorCache.TryGetValue((foreground, background), out var result)) return result;
        result = EnsureContrast(foreground, Composite(background, _terminalBackground));
        if (_contrastColorCache.Count > 4096) _contrastColorCache.Clear();
        return _contrastColorCache.GetOrAdd((foreground, background), result);
    }

    private static Color EnsureContrast(Color foreground, Color background)
    {
        var opaqueBackground = Composite(background, Color.FromRgb(0, 0, 0));
        if (ContrastRatio(foreground, opaqueBackground) >= 4.5) return foreground;
        var endpoint = ContrastRatio(Color.FromRgb(0, 0, 0), opaqueBackground) >=
                       ContrastRatio(Color.FromRgb(255, 255, 255), opaqueBackground)
            ? Color.FromRgb(0, 0, 0)
            : Color.FromRgb(255, 255, 255);
        var low = 0.0;
        var high = 1.0;
        for (var i = 0; i < 8; i++)
        {
            var amount = (low + high) / 2;
            var candidate = Mix(foreground, endpoint, amount);
            if (ContrastRatio(candidate, opaqueBackground) >= 4.5) high = amount;
            else low = amount;
        }
        return Mix(foreground, endpoint, high);
    }

    private static Color Composite(Color foreground, Color background)
    {
        if (foreground.A == 255) return foreground;
        var alpha = foreground.A / 255.0;
        return Color.FromRgb(
            (byte)Math.Round(foreground.R * alpha + background.R * (1 - alpha)),
            (byte)Math.Round(foreground.G * alpha + background.G * (1 - alpha)),
            (byte)Math.Round(foreground.B * alpha + background.B * (1 - alpha)));
    }

    private static Color Mix(Color from, Color to, double amount) => Color.FromRgb(
        (byte)Math.Round(from.R + (to.R - from.R) * amount),
        (byte)Math.Round(from.G + (to.G - from.G) * amount),
        (byte)Math.Round(from.B + (to.B - from.B) * amount));

    private static double ContrastRatio(Color first, Color second)
    {
        var firstLuminance = RelativeLuminance(first);
        var secondLuminance = RelativeLuminance(second);
        return (Math.Max(firstLuminance, secondLuminance) + 0.05) /
               (Math.Min(firstLuminance, secondLuminance) + 0.05);
    }

    private static double RelativeLuminance(Color color)
    {
        static double Channel(byte value)
        {
            var normalized = value / 255.0;
            return normalized <= 0.04045 ? normalized / 12.92 : Math.Pow((normalized + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    private Color _terminalBackground = DefaultBg;
    private Color _terminalForeground = DefaultFg;
    private Color _mutedColor = Color.FromRgb(150, 145, 165);

    private ContextMenu CreateTerminalContextMenu()
    {
        var menu = new ContextMenu();
        var copy = new MenuItem { Header = "Copy" };
        copy.Click += async (_, _) => { LearningRequested?.Invoke(this, "cmd.terminal-copy-selection"); await CopySelectionToClipboardAsync(); };
        var paste = new MenuItem { Header = "Paste" };
        paste.Click += async (_, _) => { LearningRequested?.Invoke(this, "cmd.terminal-paste-selection"); await PasteFromClipboardAsync(); };
        var find = new MenuItem { Header = "Find" };
        find.Click += (_, _) => SearchRequested?.Invoke(this, EventArgs.Empty);
        menu.Opening += (_, _) =>
        {
            copy.InputGesture = ResolveTerminalGesture("TerminalCopy", DefaultCopy);
            paste.InputGesture = ResolveTerminalGesture("TerminalPaste", DefaultPaste);
            find.InputGesture = ResolveTerminalGesture("TerminalSearch", DefaultSearch);
        };
        var selectAll = new MenuItem { Header = "Select All" };
        selectAll.Click += (_, _) => { LearningRequested?.Invoke(this, "cmd.terminal-select-all"); SelectAllOutput(); };
        var clearScrollback = new MenuItem { Header = "Clear Scrollback" };
        clearScrollback.Click += (_, _) => { LearningRequested?.Invoke(this, "cmd.terminal-clear-scrollback"); ClearScrollback(); };
        var live = new MenuItem { Header = "Scroll to Live Output" };
        live.Click += (_, _) => { LearningRequested?.Invoke(this, "cmd.terminal-scroll-to-live"); ScrollToLiveOutput(); };
        menu.ItemsSource = new object[] { copy, paste, new Separator(), find, selectAll, clearScrollback, live };
        return menu;
    }

    public Task CopySelectionAsync() => CopySelectionToClipboardAsync();

    public Task PasteSelectionAsync() => PasteFromClipboardAsync();

    public void SelectAllOutput()
    {
        _selStart = (0, 0);
        _selEnd = (Math.Max(0, TotalAbsRows - 1), _cols);
        _selecting = false;
        InvalidateVisual();
    }

    public void ScrollToLiveOutput()
    {
        _scrollOffset = 0;
        InvalidateVisual();
    }

    public void ClearScrollback()
    {
        lock (_lock)
        {
            _scrollback.Clear();
            _scrollOffset = 0;
            _selStart = null;
            _selEnd = null;
        }
        InvalidateVisual();
    }

    private static readonly KeyGesture DefaultCopy = new(Key.C, KeyModifiers.Control | KeyModifiers.Shift);
    private static readonly KeyGesture DefaultPaste = new(Key.V, KeyModifiers.Control);
    private static readonly KeyGesture DefaultSearch = new(Key.F, KeyModifiers.Control);

    public void Start(string shellPath, string arguments, string workingDirectory,
                      bool suppressOutputUntilRestored = false)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
        }
        else
        {
            Stop();
            _cts = new CancellationTokenSource();
            KodoDiagnostics.LogDebug($"Terminal Start requested: shell='{shellPath}' args='{arguments}' cwd='{workingDirectory}' size={Bounds.Width}x{Bounds.Height}.");
            if (StartUnixPty(shellPath, arguments, workingDirectory, suppressOutputUntilRestored))
                return;
            StartUnixShell(shellPath, arguments, workingDirectory, suppressOutputUntilRestored);
            WriteFallbackNotice();
            return;
        }
        Stop();
        _cts = new CancellationTokenSource();

        try
        {
            var (cols, rows) = CalcSize();
            _cols = cols; _rows = rows;
            if (!suppressOutputUntilRestored)
            {
                ResizeCells(rows, cols);
                _parseState = TerminalParseState.Ground;
                ResetTerminal();
                _scrollback.Clear();
                _scrollOffset = 0;
            }

            CreateConpty(cols, rows, out _hPcon, out var hReadPtyOutput, out var hWritePtyInput);

            _writeStream = new FileStream(
                new Microsoft.Win32.SafeHandles.SafeFileHandle(hWritePtyInput, true), FileAccess.Write);
            _readStream = new FileStream(
                new Microsoft.Win32.SafeHandles.SafeFileHandle(hReadPtyOutput, true), FileAccess.Read);

            try
            {
                var cmdLine = new StringBuilder($"\"{shellPath}\" {arguments}");
                NativeConPty.LaunchProcess(cmdLine, workingDirectory, _hPcon,
                    out _hProcess, out _hThread);
            }
            catch
            {
                _writeStream.Dispose();
                _readStream.Dispose();
                _writeStream = null;
                _readStream = null;
                if (_hPcon != IntPtr.Zero)
                {
                    NativeConPty.ClosePseudoConsole(_hPcon);
                    _hPcon = IntPtr.Zero;
                }
                throw;
            }

            _suppressOutputUntilTick = suppressOutputUntilRestored
                ? Environment.TickCount64 + 500
                : 0;

            var attached = BindAttached(isUnixPty: false);
            var winCts = _cts.Token;
            _ = Task.Run(() => ReadOutputLoop(winCts, _readStream), winCts);

            var watchedHandle = _hProcess;
            _ = Task.Run(() =>
            {
                NativeConPty.WaitForSingleObject(watchedHandle, 0xFFFFFFFF);
                if (!winCts.IsCancellationRequested)
                {
                    attached.Exited = true;
                    CaptureExitCode(attached);
                    Dispatcher.UIThread.Post(() =>
                    {
                        SessionExited?.Invoke(this, attached);
                    });
                }
            }, winCts);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogWarning("ConsoleTerminal.Start", ex, operation: "ConPTY terminal spawn");
        }
    }

    private static void CreateConpty(int cols, int rows, out IntPtr hPcon,
        out IntPtr hReadPtyOutput, out IntPtr hWritePtyInput)
    {
        hPcon = IntPtr.Zero;
        hReadPtyOutput = IntPtr.Zero;
        hWritePtyInput = IntPtr.Zero;
        var hWritePtyOutput = IntPtr.Zero;
        var hReadPtyInput = IntPtr.Zero;

        try
        {
            if (!NativeConPty.CreatePipe(out hReadPtyOutput, out hWritePtyOutput, IntPtr.Zero, 0))
                throw new InvalidOperationException($"CreatePipe failed: {Marshal.GetLastWin32Error()}");
            if (!NativeConPty.CreatePipe(out hReadPtyInput, out hWritePtyInput, IntPtr.Zero, 0))
                throw new InvalidOperationException($"CreatePipe failed: {Marshal.GetLastWin32Error()}");

            var result = NativeConPty.CreatePseudoConsole(
                new NativeConPty.COORD { X = (short)cols, Y = (short)rows },
                hReadPtyInput, hWritePtyOutput,
                0, out hPcon);

            if (result != 0)
                throw new InvalidOperationException($"CreatePseudoConsole failed: 0x{result:X}");
        }
        catch
        {
            if (hReadPtyOutput != IntPtr.Zero) NativeConPty.CloseHandle(hReadPtyOutput);
            if (hWritePtyOutput != IntPtr.Zero) NativeConPty.CloseHandle(hWritePtyOutput);
            if (hReadPtyInput != IntPtr.Zero) NativeConPty.CloseHandle(hReadPtyInput);
            if (hWritePtyInput != IntPtr.Zero) NativeConPty.CloseHandle(hWritePtyInput);
            if (hPcon != IntPtr.Zero)
            {
                NativeConPty.ClosePseudoConsole(hPcon);
                hPcon = IntPtr.Zero;
            }
            throw;
        }

        NativeConPty.CloseHandle(hReadPtyInput);
        NativeConPty.CloseHandle(hWritePtyOutput);
    }

    private bool StartUnixPty(string shellPath, string arguments, string workingDirectory, bool suppressOutputUntilRestored)
    {
        PosixPtyStream? masterStream = null;
        System.Diagnostics.Process? ptyProcess = null;
        try
        {
            var (cols, rows) = CalcSize();
            _cols = cols; _rows = rows;
            if (!suppressOutputUntilRestored)
            {
                ResizeCells(rows, cols);
                _parseState = TerminalParseState.Ground;
                ResetTerminal();
                _scrollback.Clear();
                _scrollOffset = 0;
            }

            if (!File.Exists(shellPath))
            {
                KodoDiagnostics.LogWarning("ConsoleTerminal.StartUnixPty",
                    new FileNotFoundException($"Shell not found: {shellPath}"),
                    operation: "Linux terminal spawn");
                return false;
            }
            if (!Directory.Exists(workingDirectory))
                workingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            if (!UnixPty.TrySpawn(shellPath, arguments, workingDirectory, cols, rows,
                    out var masterFd, out var launched, out var spawnError) || launched is null)
            {
                KodoDiagnostics.LogWarning("ConsoleTerminal.StartUnixPty",
                    new InvalidOperationException(spawnError ?? "Unknown PTY failure"),
                    operation: "Linux terminal spawn - falling back to pipes");
                return false;
            }

            _unixMasterFd = masterFd;
            _unixChildPid = launched.Id;
            _ptyProcess = launched;
            _unixProcess = null;

            masterStream = new PosixPtyStream(masterFd);
            _readStream = masterStream;
            _writeStream = masterStream;

            _suppressOutputUntilTick = suppressOutputUntilRestored
                ? Environment.TickCount64 + 500
                : 0;

            var attached = BindAttached(isUnixPty: true);
            var cts = _cts!;
            var readerCts = cts.Token;
            var readerStream = masterStream;
            var startedAtTicks = DateTime.UtcNow;
            var shell = launched;
            masterStream = null;
            ptyProcess = null;

            _ = Task.Run(() => ReadOutputLoop(readerCts, readerStream), readerCts);
            _ = Task.Run(async () =>
            {
                var exited = false;
                try
                {
                    while (!readerCts.IsCancellationRequested)
                    {
                        await Task.Delay(1000, readerCts).ConfigureAwait(false);
                        if (HasProcessExited(shell)) { exited = true; break; }
                    }
                }
                catch (OperationCanceledException) { }
                catch { }

                if (exited && !readerCts.IsCancellationRequested)
                {
                    var uptime = DateTime.UtcNow - startedAtTicks;
                    if (uptime < TimeSpan.FromSeconds(3))
                        KodoDiagnostics.LogWarning(
                            "ConsoleTerminal.SessionExited",
                            new InvalidOperationException(
                                $"Terminal session for '{shellPath} {arguments}' ended after only " +
                                $"{uptime.TotalMilliseconds:F0}ms (exit code {SafeExitCode(shell)}). " +
                                "The shell failed to start."),
                            operation: "Linux terminal session");
                    else
                        KodoDiagnostics.LogDebug(
                            $"Terminal session for '{shellPath}' exited after {uptime.TotalSeconds:F1}s " +
                            $"(exit code {SafeExitCode(shell)}).");

                    attached.Exited = true;
                    CaptureExitCode(attached);
                    Dispatcher.UIThread.Post(() => SessionExited?.Invoke(this, attached));
                }
            }, readerCts);
            return true;
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogWarning("ConsoleTerminal.StartUnixPty", ex, operation: "Linux terminal spawn");
            try { StopUnixPty(); } catch { }
            _readStream = null;
            _writeStream = null;
            try { ptyProcess?.Kill(entireProcessTree: true); } catch { }
            try { ptyProcess?.Dispose(); } catch { }
            try { masterStream?.Dispose(); } catch { }
            return false;
        }
    }

    private static bool HasProcessExited(System.Diagnostics.Process? process)
    {
        if (process is null) return true;
        try { return process.HasExited; }
        catch { return true; }
    }

    private static string SafeExitCode(System.Diagnostics.Process? process)
    {
        try { return process?.HasExited == true ? process.ExitCode.ToString() : "unknown"; }
        catch { return "unknown"; }
    }

    private const uint StillActiveExitCode = 259;

    private static void CaptureExitCode(TerminalProcessHandle handle)
    {
        if (handle.ExitCode is not null) return;
        handle.ExitCode = ReadExitCode(handle);
    }

    private static int? ReadExitCode(TerminalProcessHandle handle)
    {
        try
        {
            if (handle.PipeProcess is { } pipe && HasProcessExited(pipe) && pipe.HasExited)
                return pipe.ExitCode;
        }
        catch
        {
        }
        try
        {
            if (handle.PtyProcess is { } pty && HasProcessExited(pty) && pty.HasExited)
                return pty.ExitCode;
        }
        catch
        {
        }
        try
        {
            if (handle.HProcess != IntPtr.Zero &&
                NativeConPty.GetExitCodeProcess(handle.HProcess, out var nativeExit) &&
                nativeExit != StillActiveExitCode)
                return unchecked((int)nativeExit);
        }
        catch
        {
        }
        return null;
    }

    private void StopUnixPty()
    {
        var pid = _unixChildPid;
        var proc = _ptyProcess;
        _unixChildPid = -1;
        _unixMasterFd = -1;
        _ptyProcess = null;
        if (pid <= 0) return;
        try { UnixPty.KillGroup(pid, force: false); } catch { }
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1500).ConfigureAwait(false);
                if (!HasProcessExited(proc))
                    UnixPty.KillGroup(pid, force: true);
            }
            catch { }
        });
        try { proc?.Dispose(); } catch { }
    }

    private void WriteFallbackNotice()
    {
        const string notice = "[Kodo] PTY unavailable \u2013 limited pipe mode: vim/top/job control may not work.\r\n";
        try
        {
            lock (_lock)
            {
                foreach (var rune in notice.EnumerateRunes()) ProcessRune(rune);
            }
            Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Render);
        }
        catch { }
        KodoDiagnostics.LogDebug("Terminal running in limited pipe fallback mode (no PTY).");
    }

    public TerminalProcessHandle? ActiveHandle => _attached;

    private TerminalProcessHandle BindAttached(bool isUnixPty)
    {
        var handle = new TerminalProcessHandle
        {
            ReadStream = _readStream,
            WriteStream = _writeStream,
            UnixMasterFd = _unixMasterFd,
            UnixChildPid = _unixChildPid,
            PtyProcess = _ptyProcess,
            PipeProcess = _unixProcess,
            HPcon = _hPcon,
            HProcess = _hProcess,
            HThread = _hThread,
            IsUnixPty = isUnixPty,
        };
        _attached = handle;
        return handle;
    }

    public static bool IsHandleAlive(TerminalProcessHandle? handle)
    {
        if (handle is null || handle.Exited) return false;
        if (handle.PtyProcess is { } pty) return !HasProcessExited(pty);
        if (handle.UnixChildPid > 0) return UnixPty.IsAlive(handle.UnixChildPid);
        if (handle.PipeProcess is { } proc)
        {
            try { return !proc.HasExited; } catch { return false; }
        }
        return RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            && handle.HProcess != IntPtr.Zero
            && NativeConPty.WaitForSingleObject(handle.HProcess, 0) != WaitObject0;
    }

    public TerminalProcessHandle? Detach()
    {
        var handle = _attached;
        if (handle is null && _readStream is null && _writeStream is null &&
            _unixProcess is null && _hPcon == IntPtr.Zero && _unixChildPid <= 0)
            return null;

        handle ??= BindAttached(isUnixPty: _unixChildPid > 0);
        _cts?.Cancel();
        _cts = null;
        _readStream = null;
        _writeStream = null;
        _unixProcess = null;
        _ptyProcess = null;
        _unixMasterFd = -1;
        _unixChildPid = -1;
        _hPcon = IntPtr.Zero;
        _hProcess = IntPtr.Zero;
        _hThread = IntPtr.Zero;
        _attached = null;

        var watcherCts = new CancellationTokenSource();
        handle.WatcherCts = watcherCts;
        _ = Task.Run(async () =>
        {
            try
            {
                while (!watcherCts.Token.IsCancellationRequested)
                {
                    await Task.Delay(2000, watcherCts.Token).ConfigureAwait(false);
                    if (handle.PtyProcess is { } watched ? HasProcessExited(watched) : false)
                    {
                        handle.Exited = true;
                        break;
                    }
                    if (!IsHandleAlive(handle))
                    {
                        handle.Exited = true;
                        break;
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch { }
            if (handle.Exited && !watcherCts.Token.IsCancellationRequested)
            {
                var exited = handle;
                CaptureExitCode(exited);
                Dispatcher.UIThread.Post(() => DetachedSessionExited?.Invoke(this, exited));
            }
        }, watcherCts.Token);
        return handle;
    }

    public bool Attach(TerminalProcessHandle handle, bool suppressOutput = false)
    {
        if (handle is null || handle.Exited || !IsHandleAlive(handle))
            return false;
        try { handle.WatcherCts?.Cancel(); } catch { }
        handle.WatcherCts = null;

        if (_attached is not null)
            DestroyAttached();

        _readStream = handle.ReadStream;
        _writeStream = handle.WriteStream;
        _unixMasterFd = handle.UnixMasterFd;
        _unixChildPid = handle.UnixChildPid;
        _unixProcess = handle.PipeProcess;
        _ptyProcess = handle.PtyProcess;
        _hPcon = handle.HPcon;
        _hProcess = handle.HProcess;
        _hThread = handle.HThread;
        _attached = handle;
        _cts = new CancellationTokenSource();

        _suppressOutputUntilTick = suppressOutput ? Environment.TickCount64 + 500 : 0;

        if (_readStream is null) return true;
        var cts = _cts.Token;
        var stream = _readStream;
        _ = Task.Run(() => ReadOutputLoop(cts, stream), cts);
        if (handle.IsUnixPty)
        {
            var childPid = handle.UnixChildPid;
            _ = Task.Run(async () =>
            {
                var exited = false;
                try
                {
                    while (!cts.IsCancellationRequested)
                    {
                        await Task.Delay(1000, cts).ConfigureAwait(false);
                        if (HasProcessExited(handle.PtyProcess)) { exited = true; break; }
                    }
                }
                catch (OperationCanceledException) { }
                catch { }
                if (exited && !cts.IsCancellationRequested)
                {
                    handle.Exited = true;
                    CaptureExitCode(handle);
                    Dispatcher.UIThread.Post(() => SessionExited?.Invoke(this, handle));
                }
            }, cts);
        }
        else if (handle.PipeProcess is { } proc)
        {
            _ = Task.Run(() => DrainUnixStderrLoop(proc, cts), cts);
            proc.Exited += (_, _) =>
            {
                if (cts.IsCancellationRequested) return;
                handle.Exited = true;
                CaptureExitCode(handle);
                Dispatcher.UIThread.Post(() => SessionExited?.Invoke(this, handle));
            };
        }
        else if (handle.HProcess != IntPtr.Zero)
        {
            var hProcess = handle.HProcess;
            _ = Task.Run(() =>
            {
                var exited = false;
                try
                {
                    while (!cts.IsCancellationRequested)
                    {
                        if (NativeConPty.WaitForSingleObject(hProcess, 250) == WaitObject0) { exited = true; break; }
                    }
                }
                catch (OperationCanceledException) { }
                catch { }
                if (exited && !cts.IsCancellationRequested)
                {
                    handle.Exited = true;
                    CaptureExitCode(handle);
                    Dispatcher.UIThread.Post(() => SessionExited?.Invoke(this, handle));
                }
            }, cts);
        }
        return true;
    }

    public void DestroyHandle(TerminalProcessHandle? handle)
    {
        if (handle is null) return;
        try { handle.WatcherCts?.Cancel(); } catch { }
        handle.WatcherCts = null;
        handle.Exited = true;
        if (handle.UnixChildPid > 0)
        {
            try { UnixPty.KillGroup(handle.UnixChildPid, force: false); } catch { }
            var pid = handle.UnixChildPid;
            var watched = handle.PtyProcess;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(1500).ConfigureAwait(false);
                    if (!HasProcessExited(watched))
                        UnixPty.KillGroup(pid, force: true);
                }
                catch { }
            });
        }
        try { handle.PtyProcess?.Kill(entireProcessTree: true); } catch { }
        try { handle.PtyProcess?.Dispose(); } catch { }
        handle.PtyProcess = null;
        try { handle.PipeProcess?.Kill(entireProcessTree: true); } catch { }
        try { handle.PipeProcess?.Dispose(); } catch { }
        handle.PipeProcess = null;
        var read = handle.ReadStream;
        var write = handle.WriteStream;
        handle.ReadStream = null;
        handle.WriteStream = null;
        try { write?.Dispose(); } catch { }
        if (!ReferenceEquals(read, write))
        {
            try { read?.Dispose(); } catch { }
        }
        handle.UnixMasterFd = -1;
        handle.UnixChildPid = -1;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            if (handle.HProcess != IntPtr.Zero)
            {
                try { NativeConPty.TerminateProcess(handle.HProcess, 1); } catch { }
            }
            if (handle.HPcon != IntPtr.Zero)
            {
                try { NativeConPty.ClosePseudoConsole(handle.HPcon); } catch { }
                handle.HPcon = IntPtr.Zero;
            }
            if (handle.HProcess != IntPtr.Zero) { try { NativeConPty.CloseHandle(handle.HProcess); } catch { } handle.HProcess = IntPtr.Zero; }
            if (handle.HThread != IntPtr.Zero) { try { NativeConPty.CloseHandle(handle.HThread); } catch { } handle.HThread = IntPtr.Zero; }
        }
        else
        {
            handle.HPcon = IntPtr.Zero;
            handle.HProcess = IntPtr.Zero;
            handle.HThread = IntPtr.Zero;
        }
        if (ReferenceEquals(_attached, handle))
            _attached = null;
    }

    private void DestroyAttached()
    {
        var handle = _attached;
        _attached = null;
        if (handle is not null)
            DestroyHandle(handle);
    }

    private void StartUnixShell(string shellPath, string arguments, string workingDirectory, bool suppressOutputUntilRestored)
    {
        Stop();
        _cts = new CancellationTokenSource();

        try
        {
            var (cols, rows) = CalcSize();
            _cols = cols; _rows = rows;
            if (!suppressOutputUntilRestored)
            {
                ResizeCells(rows, cols);
                _parseState = TerminalParseState.Ground;
                ResetTerminal();
                _scrollback.Clear();
                _scrollOffset = 0;
            }

            if (!File.Exists(shellPath))
            {
                KodoDiagnostics.LogWarning("ConsoleTerminal.StartUnixShell", new FileNotFoundException($"Shell not found: {shellPath}"), operation: "Unix terminal spawn");
                return;
            }
            if (!Directory.Exists(workingDirectory))
                workingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = shellPath,
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = new System.Text.UTF8Encoding(false),
                StandardErrorEncoding = new System.Text.UTF8Encoding(false)
            };
            psi.Environment["TERM"] = psi.Environment.TryGetValue("TERM", out var term) && !string.IsNullOrWhiteSpace(term) ? term : "xterm-256color";

            var proc = new System.Diagnostics.Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.Start();
            _unixProcess = proc;
            _writeStream = proc.StandardInput.BaseStream;
            _readStream = proc.StandardOutput.BaseStream;

            _suppressOutputUntilTick = suppressOutputUntilRestored
                ? Environment.TickCount64 + 500
                : 0;

            var attached = BindAttached(isUnixPty: false);
            var pipeCts = _cts.Token;
            _ = Task.Run(() => ReadOutputLoop(pipeCts, _readStream), pipeCts);
            _ = Task.Run(() => DrainUnixStderrLoop(proc, pipeCts), pipeCts);

            proc.Exited += (_, _) =>
            {
                if (pipeCts.IsCancellationRequested) return;
                attached.Exited = true;
                CaptureExitCode(attached);
                Dispatcher.UIThread.Post(() => SessionExited?.Invoke(this, attached));
            };
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogWarning("ConsoleTerminal.StartUnixShell", ex, operation: "Unix pipe fallback spawn");
        }
    }

    private async Task DrainUnixStderrLoop(System.Diagnostics.Process proc, CancellationToken ct)
    {
        var buf = new char[4096];
        try
        {
            while (!ct.IsCancellationRequested && !proc.HasExited)
            {
                var n = await proc.StandardError.ReadAsync(buf, 0, buf.Length).WaitAsync(ct);
                if (n <= 0) break;
                if (ct.IsCancellationRequested) break;
                var text = new string(buf, 0, n);
                lock (_lock)
                {
                    if (Environment.TickCount64 >= _suppressOutputUntilTick)
                        foreach (var rune in text.EnumerateRunes()) ProcessRune(rune);
                }
                Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Render);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
        catch (Exception ex) { KodoDiagnostics.LogDebug($"Stderr drain stopped: {ex.Message}"); }
    }

    public void Stop()
    {
        _suppressOutputUntilTick = 0;
        _cts?.Cancel();
        _cts = null;
        DestroyAttached();
        _writeStream = null;
        _readStream = null;
        _unixProcess = null;
        _ptyProcess = null;
        _unixMasterFd = -1;
        _unixChildPid = -1;
        _hPcon = IntPtr.Zero;
        _hProcess = IntPtr.Zero;
        _hThread = IntPtr.Zero;
    }

    public void Resize(int cols, int rows)
    {
        if (cols <= 0 || rows <= 0 || (cols == _cols && rows == _rows))
            return;

        _cols = cols; _rows = rows;
        ResizeCells(rows, cols);
        _scrollOffset = 0;

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            if (_hPcon != IntPtr.Zero)
                NativeConPty.ResizePseudoConsole(_hPcon,
                    new NativeConPty.COORD { X = (short)cols, Y = (short)rows });
        }
        else if (_unixMasterFd >= 0 && _unixChildPid > 0)
        {
            try { UnixPty.Resize(_unixMasterFd, _unixChildPid, cols, rows); } catch { }
        }
    }

    public void SendInput(string text)
    {
        if (_writeStream is null || string.IsNullOrEmpty(text)) return;
        _scrollOffset = 0;
        var bytes = Encoding.UTF8.GetBytes(text);
        try { _writeStream.Write(bytes, 0, bytes.Length); _writeStream.Flush(); }
        catch (Exception ex) { KodoDiagnostics.LogDebug($"SendInput failed: {ex.Message}"); }
    }

    public bool HasSelection
    {
        get
        {
            lock (_lock) return HasSelectedContent();
        }
    }

    public bool HasOutput
    {
        get
        {
            lock (_lock)
            {
                for (var rowIndex = _scrollback.Count - 1; rowIndex >= 0; rowIndex--)
                {
                    var row = _scrollback[rowIndex];
                    for (var col = 0; col < row.Length; col++)
                        if (HasVisibleText(row[col].Text)) return true;
                }
                for (var row = 0; row < _cells.GetLength(0); row++)
                    for (var col = 0; col < _cells.GetLength(1); col++)
                        if (HasVisibleText(_cells[row, col].Text)) return true;
                return false;
            }
        }
    }

    private static bool HasVisibleText(string? text)
    {
        if (string.IsNullOrEmpty(text) || string.Equals(text, WideContinuation, StringComparison.Ordinal)) return false;
        foreach (var character in text)
            if (!char.IsWhiteSpace(character)) return true;
        return false;
    }

    private bool HasSelectedContent()
    {
        if (_selStart is null || _selEnd is null) return false;
        var (r0, c0) = _selStart.Value;
        var (r1, c1) = _selEnd.Value;
        if (r0 > r1 || (r0 == r1 && c0 > c1)) (r0, c0, r1, c1) = (r1, c1, r0, c0);
        if (r0 == r1 && c0 == c1) return false;
        for (var row = r0; row <= r1; row++)
        {
            var startCol = row == r0 ? c0 : 0;
            var endCol = row == r1 ? c1 : ColsForAbsRow(row);
            for (var col = startCol; col < endCol; col++)
                if (HasVisibleText(GetAbsCell(row, col).Text)) return true;
        }
        return false;
    }

    public bool HasLiveProcess
    {
        get
        {
            try
            {
                return _hPcon != IntPtr.Zero
                    || (_ptyProcess is not null && !HasProcessExited(_ptyProcess))
                    || (_unixChildPid > 0 && UnixPty.IsAlive(_unixChildPid))
                    || (_unixProcess is not null && !_unixProcess.HasExited);
            }
            catch { return false; }
        }
    }

    public IntPtr CurrentProcessHandle
    {
        get
        {
            if (_hProcess != IntPtr.Zero) return _hProcess;
            try { return _unixProcess?.Handle ?? IntPtr.Zero; } catch { return IntPtr.Zero; }
        }
    }

    public TerminalSnapshot SaveSnapshot()
    {
        lock (_lock)
        {
            var cells = (TermCell[,])_cells.Clone();
            var altCells = _altActive && _altCells is not null ? (TermCell[,])_altCells.Clone() : null;
            return new TerminalSnapshot(
                cells, _rows, _cols,
                _cursorRow, _cursorCol, _cursorVisible,
                _fg, _bg, _bold, _underline, _reverse,
                _parseState, _csiParam.ToString(),
                _altActive, altCells, _altCursorRow, _altCursorCol,
                _scrollTop, _scrollBottom, _savedRow, _savedCol);
        }
    }

    public void RestoreSnapshot(TerminalSnapshot snap)
    {
        lock (_lock)
        {
            var copyR = Math.Min(_rows, snap.Rows);
            var copyC = Math.Min(_cols, snap.Cols);
            var newCells = new TermCell[_rows, _cols];
            for (var r = 0; r < copyR; r++)
                for (var c = 0; c < copyC; c++)
                    newCells[r, c] = snap.Cells[r, c];
            _cells = newCells;

            _cursorRow = Math.Min(snap.CursorRow, _rows - 1);
            _cursorCol = Math.Min(snap.CursorCol, _cols - 1);
            _cursorVisible = snap.CursorVisible;
            _fg = snap.Fg;
            _bg = snap.Bg;
            _bold = snap.Bold;
            _underline = snap.Underline;
            _reverse = snap.Reverse;
            _parseState = snap.ParseState;
            _csiParam.Clear();
            _csiParam.Append(snap.CsiParam);
            _altActive = snap.AltActive;
            _altCells = snap.AltCells is not null ? (TermCell[,])snap.AltCells.Clone() : null;
            _altCursorRow = Math.Min(snap.AltCursorRow, _rows - 1);
            _altCursorCol = Math.Min(snap.AltCursorCol, _cols - 1);
            _scrollTop = Math.Clamp(snap.ScrollTop, 0, _rows - 1);
            _scrollBottom = snap.ScrollBottom;
            _savedRow = Math.Clamp(snap.SavedRow, 0, _rows - 1);
            _savedCol = Math.Clamp(snap.SavedCol, 0, _cols - 1);
            _scrollOffset = 0;
        }
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_searchActive)
        {
            HandleSearchKeyDown(e);
            e.Handled = true;
            base.OnKeyDown(e);
            return;
        }

        if (MatchesTerminalKeybind(e, "TerminalCopy", DefaultCopy))
        {
            LearningRequested?.Invoke(this, "cmd.terminal-copy-selection");
            _ = CopySelectionToClipboardAsync();
            e.Handled = true;
            base.OnKeyDown(e);
            return;
        }

        if (MatchesTerminalKeybind(e, "TerminalPaste", DefaultPaste))
        {
            LearningRequested?.Invoke(this, "cmd.terminal-paste-selection");
            _ = PasteFromClipboardAsync();
            e.Handled = true;
            base.OnKeyDown(e);
            return;
        }

        if (MatchesTerminalKeybind(e, "TerminalSearch", DefaultSearch))
        {
            SearchRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
            base.OnKeyDown(e);
            return;
        }

        var seq = KeyToVt(e.Key, e.KeyModifiers);
        if (seq is not null)
        {
            SendInput(seq);
            e.Handled = true;
            base.OnKeyDown(e);
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) &&
            !e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            var ch = ControlChar(e.Key);
            if (ch.HasValue)
            {
                SendInput(((char)ch.Value).ToString());
                e.Handled = true;
                base.OnKeyDown(e);
                return;
            }
        }

        if (e.KeyModifiers == KeyModifiers.Alt)
        {
            var altChar = AltKeyChar(e.Key);
            if (altChar is not null)
            {
                SendInput("\x1b" + altChar);
                e.Handled = true;
                base.OnKeyDown(e);
                return;
            }
        }

        base.OnKeyDown(e);
    }

    private KeyGesture? ResolveTerminalGesture(string id, KeyGesture fallback)
    {
        if (DisabledKeybinds?.Contains(id) == true)
            return null;
        var gesture = fallback;
        if (Keybinds is not null && Keybinds.TryGetValue(id, out var custom))
            gesture = custom;
        if (gesture.KeyModifiers == KeyModifiers.None &&
            (gesture.Key < Key.F1 || gesture.Key > Key.F24))
        {
            return null;
        }
        return gesture;
    }

    private bool MatchesTerminalKeybind(KeyEventArgs e, string id, KeyGesture fallback)
    {
        if (ResolveTerminalGesture(id, fallback) is not { } gesture)
            return false;
        return e.Key == gesture.Key && e.KeyModifiers == gesture.KeyModifiers;
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        if (_searchActive)
        {
            if (!string.IsNullOrEmpty(e.Text)) { _searchQuery.Append(e.Text); RunSearch(); }
            e.Handled = true;
            return;
        }

        base.OnTextInput(e);
        if (!string.IsNullOrEmpty(e.Text)) { SendInput(e.Text); e.Handled = true; }
    }

    protected override Size MeasureOverride(Size available) => available;

    protected override Size ArrangeOverride(Size final)
    {
        if (Environment.TickCount64 >= _suppressOutputUntilTick)
        {
            var (cols, rows) = CalcSize(final);
            Resize(cols, rows);
        }
        return final;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();

        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed) return;

        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            var pos = PointToCell(e.GetPosition(this));
            _selStart = _selEnd = pos;
            _selecting = true;
            InvalidateVisual();
        }

        if (_searchActive)
            SearchRequested?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_selecting) return;
        _selEnd = PointToCell(e.GetPosition(this));
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _selecting = false;
    }

    private (int Row, int Col) PointToCell(Point p)
    {
        var screenRow = Math.Clamp((int)(p.Y / CellHeight), 0, _rows - 1);
        var col = Math.Clamp((int)(p.X / CellWidth), 0, _cols - 1);
        return (ScreenRowToAbsRow(screenRow), col);
    }

    private const int WheelLinesPerNotch = 3;

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if ((e.KeyModifiers & KeyModifiers.Control) != 0)
        {
            TextScale = _textScale + (e.Delta.Y > 0 ? 0.05 : -0.05);
            e.Handled = true;
            return;
        }
        var delta = (int)Math.Round(e.Delta.Y * WheelLinesPerNotch);
        if (delta == 0) return;

        lock (_lock)
        {
            _scrollOffset = Math.Clamp(_scrollOffset + delta, 0, _scrollback.Count);
        }
        InvalidateVisual();
        e.Handled = true;
    }

    public override void Render(DrawingContext ctx)
    {
        lock (_lock)
        {
            ctx.FillRectangle(BrushCache.Get(_terminalBackground), new Rect(Bounds.Size));

            var isCursorVisible = _scrollOffset == 0 && _cursorVisible && _cursorBlinkOn;
            var scrollbackStart = _scrollback.Count - _scrollOffset;

            (int r0, int c0, int r1, int c1)? selRange = null;
            if (_selStart is not null && _selEnd is not null)
            {
                var (sr0, sc0) = _selStart.Value;
                var (sr1, sc1) = _selEnd.Value;
                if (sr0 > sr1 || (sr0 == sr1 && sc0 > sc1)) (sr0, sc0, sr1, sc1) = (sr1, sc1, sr0, sc0);
                if (sr0 != sr1 || sc0 != sc1) selRange = (sr0, sc0, sr1, sc1);
            }

            Dictionary<int, List<(int Col, int Len)>>? searchHighlights = null;
            if (_searchActive && _searchMatches.Count > 0)
            {
                searchHighlights = new();
                foreach (var (absRowM, colM, lenM) in _searchMatches)
                {
                    var screenRowM = absRowM - scrollbackStart;
                    if (screenRowM < 0 || screenRowM >= _rows) continue;
                    if (!searchHighlights.TryGetValue(absRowM, out var list))
                        searchHighlights[absRowM] = list = new();
                    list.Add((colM, lenM));
                }
            }

            for (var r = 0; r < _rows; r++)
                for (var c = 0; c < _cols; c++)
                {
                    var cell = GetDisplayCell(r, c, scrollbackStart);
                    var absRow = ScreenRowToAbsRow(r);

                    var x = (int)Math.Round(c * CellWidth);
                    var x1 = (int)Math.Round((c + 1) * CellWidth);
                    var y = r * CellHeight;
                    var w = x1 - x;
                    var rect = new Rect(x, y, w, CellHeight);

                    var atCursor = isCursorVisible && r == _cursorRow && c == _cursorCol;
                    var selected = selRange is not null && IsCellSelected(absRow, c, selRange.Value);

                    var isMatch = false;
                    var isCurrentMatch = false;
                    if (searchHighlights is not null && searchHighlights.TryGetValue(absRow, out var ranges))
                    {
                        foreach (var (mc, len) in ranges)
                        {
                            if (c < mc || c >= mc + len) continue;
                            isMatch = true;
                            if (_searchIndex >= 0 && _searchMatches[_searchIndex].AbsRow == absRow &&
                                c >= _searchMatches[_searchIndex].Col && c < _searchMatches[_searchIndex].Col + len)
                                isCurrentMatch = true;
                            break;
                        }
                    }

                    var bg = atCursor ? _cursorColor
                           : isCurrentMatch ? _searchCurrentBg
                           : isMatch ? _searchMatchBg
                           : selected ? _selectionBg
                           : (cell.Bg ?? _terminalBackground);
                    if (bg != _terminalBackground)
                        ctx.FillRectangle(BrushCache.Get(bg), rect);

                    if (!string.IsNullOrEmpty(cell.Text) && cell.Text != " " && cell.Text != WideContinuation)
                    {
                        var fg = atCursor ? _cursorForeground : (cell.Fg ?? _terminalForeground);
                        fg = EnsureTerminalContrast(fg, bg);
                        var bold = cell.Bold;

                        var ft = TerminalGlyphCache.Get(cell.Text, fg, bold, TextFontSize);

                        ctx.DrawText(ft, new Point(x, y));
                    }

                    if (cell.Underline)
                    {
                        var fg = EnsureTerminalContrast(cell.Fg ?? _terminalForeground, bg);
                        ctx.DrawLine(PenCache.Get(fg),
                            new Point(x, y + CellHeight - 2), new Point(x + w, y + CellHeight - 2));
                    }
                }

            if (_scrollOffset > 0)
                DrawScrollIndicator(ctx);
        }
    }

    private TermCell GetDisplayCell(int screenRow, int col, int scrollbackStart)
    {
        if (_scrollOffset == 0)
            return _cells[screenRow, col];

        if (screenRow < _scrollOffset)
        {
            var row = _scrollback[scrollbackStart + screenRow];
            return col < row.Length ? row[col] : default;
        }

        var liveRow = screenRow - _scrollOffset;
        return _cells[liveRow, col];
    }

    private void DrawScrollIndicator(DrawingContext ctx)
    {
        var totalLines = _scrollback.Count + _rows;
        var trackH = Bounds.Height;
        var thumbH = Math.Max(20, trackH * _rows / (double)totalLines);
        var thumbY = (trackH - thumbH) * (1 - _scrollOffset / (double)_scrollback.Count);

        var brush = BrushCache.Get(Color.FromArgb(175, _mutedColor.R, _mutedColor.G, _mutedColor.B));
        ctx.FillRectangle(brush, new Rect(Bounds.Width - 4, thumbY, 4, thumbH));
    }

    private int TotalAbsRows => _scrollback.Count + _rows;

    private int ScreenRowToAbsRow(int screenRow) => _scrollback.Count - _scrollOffset + screenRow;

    private int ColsForAbsRow(int absRow) => absRow < _scrollback.Count ? _scrollback[absRow].Length : _cols;

    private TermCell GetAbsCell(int absRow, int col)
    {
        if (absRow < _scrollback.Count)
        {
            var row = _scrollback[absRow];
            return col < row.Length ? row[col] : default;
        }
        var liveRow = absRow - _scrollback.Count;
        if (liveRow < 0 || liveRow >= _rows || col < 0 || col >= _cols) return default;
        return _cells[liveRow, col];
    }

    private static bool IsCellSelected(int absRow, int col, (int r0, int c0, int r1, int c1) sel)
    {
        if (absRow < sel.r0 || absRow > sel.r1) return false;
        if (sel.r0 == sel.r1) return col >= sel.c0 && col < sel.c1;
        if (absRow == sel.r0) return col >= sel.c0;
        if (absRow == sel.r1) return col < sel.c1;
        return true;
    }

    private string? GetSelectedText()
    {
        if (_selStart is null || _selEnd is null) return null;
        var (r0, c0) = _selStart.Value;
        var (r1, c1) = _selEnd.Value;
        if (r0 > r1 || (r0 == r1 && c0 > c1)) (r0, c0, r1, c1) = (r1, c1, r0, c0);
        if (r0 == r1 && c0 == c1) return null;

        var sb = new StringBuilder();
        for (var row = r0; row <= r1; row++)
        {
            var startCol = row == r0 ? c0 : 0;
            var endCol = row == r1 ? c1 : ColsForAbsRow(row);
            var lineSb = new StringBuilder();
            for (var col = startCol; col < endCol; col++)
            {
                var t = GetAbsCell(row, col).Text;
                if (t == WideContinuation) continue;
                lineSb.Append(string.IsNullOrEmpty(t) ? ' ' : t);
            }
            sb.Append(lineSb.ToString().TrimEnd());
            if (row < r1) sb.Append('\n');
        }
        return sb.ToString();
    }

    private async Task CopySelectionToClipboardAsync()
    {
        var text = GetSelectedText();
        if (string.IsNullOrEmpty(text)) return;

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        try { await clipboard.SetTextAsync(text); }
        catch (Exception ex) { KodoDiagnostics.LogDebug($"Terminal copy failed: {ex.Message}"); }
    }

    private async Task PasteFromClipboardAsync()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;

        string? text;
        try { text = await clipboard.TryGetTextAsync(); }
        catch (Exception ex) { KodoDiagnostics.LogDebug($"Terminal paste failed: {ex.Message}"); return; }
        if (string.IsNullOrEmpty(text)) return;

        text = OperatingSystem.IsWindows()
            ? text.Replace("\r\n", "\r").Replace("\n", "\r")
            : text.Replace("\r\n", "\n");
        SendInput(_bracketedPasteMode ? $"\x1b[200~{text}\x1b[201~" : text);
    }

    public event EventHandler? SearchRequested;

    public event EventHandler? SearchStateChanged;

    public int SearchMatchCount => _searchMatches.Count;

    public int SearchMatchIndex => _searchIndex;

    public bool SearchPatternInvalid { get; private set; }

    public bool SearchMatchCase
    {
        get => _searchMatchCase;
        set
        {
            if (_searchMatchCase == value) return;
            _searchMatchCase = value;
            RerunSearch();
        }
    }

    public bool SearchWholeWord
    {
        get => _searchWholeWord;
        set
        {
            if (_searchWholeWord == value) return;
            _searchWholeWord = value;
            RerunSearch();
        }
    }

    public bool SearchUseRegex
    {
        get => _searchUseRegex;
        set
        {
            if (_searchUseRegex == value) return;
            _searchUseRegex = value;
            RerunSearch();
        }
    }

    private void RerunSearch()
    {
        if (_searchActive && _searchQuery.Length > 0)
            RunSearch();
        else
            SearchStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void BeginSearch()
    {
        _searchActive = true;
        _searchQuery.Clear();
        _searchMatches.Clear();
        _searchIndex = -1;
        _searchRowCount = 0;
        Focus();
        InvalidateVisual();
        SearchStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void EndSearch()
    {
        _searchActive = false;
        _searchQuery.Clear();
        _searchMatches.Clear();
        _searchIndex = -1;
        SearchPatternInvalid = false;
        InvalidateVisual();
        SearchStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetSearchQuery(string? query)
    {
        _searchActive = true;
        _searchQuery.Clear();
        if (!string.IsNullOrEmpty(query))
            _searchQuery.Append(query);
        RunSearch();
    }

    public void SearchNext(bool backwards = false) => JumpToMatch(backwards ? -1 : 1);

    private void CloseSearch() => EndSearch();

    private void HandleSearchKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                CloseSearch();
                break;
            case Key.Enter:
            case Key.F3:
            case Key.Down:
                JumpToMatch(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
                break;
            case Key.Up:
                JumpToMatch(-1);
                break;
            case Key.Back:
                if (_searchQuery.Length > 0)
                {
                    _searchQuery.Length--;
                    RunSearch();
                }
                break;
            case Key.F when e.KeyModifiers.HasFlag(KeyModifiers.Control):
                _searchQuery.Clear();
                _searchMatches.Clear();
                _searchIndex = -1;
                InvalidateVisual();
                break;
        }
        e.Handled = true;
    }

    private void RunSearch(int? preferredIndex = null, bool scrollToMatch = true)
    {
        _searchMatches.Clear();
        _searchIndex = -1;
        SearchPatternInvalid = false;

        var query = _searchQuery.ToString();
        if (query.Length == 0)
        {
            _searchRowCount = TotalAbsRows;
            InvalidateVisual();
            SearchStateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        Regex? regex = null;
        if (_searchUseRegex)
        {
            try
            {
                regex = new Regex(query, RegexOptions.CultureInvariant | (_searchMatchCase ? RegexOptions.None : RegexOptions.IgnoreCase));
            }
            catch (ArgumentException)
            {
                SearchPatternInvalid = true;
            }
        }

        var comparison = _searchMatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        lock (_lock)
        {
            for (var absRow = 0; absRow < TotalAbsRows; absRow++)
            {
                var lineLen = ColsForAbsRow(absRow);
                var lineSb = new StringBuilder(lineLen);
                for (var col = 0; col < lineLen; col++)
                {
                    var t = GetAbsCell(absRow, col).Text;
                    if (t == WideContinuation) continue;
                    lineSb.Append(string.IsNullOrEmpty(t) ? ' ' : t);
                }

                var line = lineSb.ToString();
                if (_searchUseRegex)
                {
                    if (regex is null) continue;
                    foreach (Match match in regex.Matches(line))
                    {
                        if (match.Length == 0) continue;
                        if (!IsWholeWordMatch(line, match.Index, match.Length)) continue;
                        _searchMatches.Add((absRow, match.Index, match.Length));
                    }
                }
                else
                {
                    var idx = 0;
                    while ((idx = line.IndexOf(query, idx, comparison)) >= 0)
                    {
                        if (IsWholeWordMatch(line, idx, query.Length))
                            _searchMatches.Add((absRow, idx, query.Length));
                        idx += Math.Max(1, query.Length);
                    }
                }
            }
            _searchRowCount = TotalAbsRows;
        }

        if (_searchMatches.Count > 0)
        {
            _searchIndex = preferredIndex is { } preferred
                ? Math.Clamp(preferred, 0, _searchMatches.Count - 1)
                : 0;
            if (scrollToMatch)
                ScrollToMatch();
        }
        InvalidateVisual();
        SearchStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool IsWholeWordMatch(string line, int index, int length)
    {
        if (!_searchWholeWord) return true;
        var end = index + length;
        var before = index > 0 && IsSearchWordChar(line[index - 1]);
        var after = end < line.Length && IsSearchWordChar(line[end]);
        return !before && !after;
    }

    private static bool IsSearchWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private void RefreshSearchMatches()
    {
        if (!_searchActive || _searchQuery.Length == 0) return;
        if (TotalAbsRows == _searchRowCount) return;
        RunSearch(Math.Max(0, _searchIndex), scrollToMatch: false);
    }

    private void JumpToMatch(int direction)
    {
        if (_searchMatches.Count == 0) return;
        _searchIndex = ((_searchIndex + direction) % _searchMatches.Count + _searchMatches.Count) % _searchMatches.Count;
        ScrollToMatch();
        InvalidateVisual();
        SearchStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ScrollToMatch()
    {
        if (_searchIndex < 0 || _searchIndex >= _searchMatches.Count) return;
        var (absRow, _, _) = _searchMatches[_searchIndex];
        var targetScreenRow = _rows / 2;
        _scrollOffset = Math.Clamp(_scrollback.Count + targetScreenRow - absRow, 0, _scrollback.Count);
    }

    private (int cols, int rows) CalcSize(Size? size = null)
    {
        var s = size ?? Bounds.Size;
        var cols = Math.Max(10, (int)(s.Width / CellWidth));
        var rows = Math.Max(3, (int)(s.Height / CellHeight));
        return (cols, rows);
    }

    private void ResizeCells(int rows, int cols)
    {
        lock (_lock)
        {
            var next = new TermCell[rows, cols];
            var copyR = Math.Min(rows, _cells.GetLength(0));
            var copyC = Math.Min(cols, _cells.GetLength(1));
            for (var r = 0; r < copyR; r++)
                for (var c = 0; c < copyC; c++)
                    next[r, c] = _cells[r, c];
            _cells = next;
            _cursorRow = Math.Min(_cursorRow, rows - 1);
            _cursorCol = Math.Min(_cursorCol, cols - 1);
        }
    }

    private async Task ReadOutputLoop(CancellationToken ct, Stream? stream = null)
    {
        stream ??= _readStream;
        if (stream is null) return;
        var buf = new byte[4096];
        var chars = new char[Encoding.UTF8.GetMaxCharCount(buf.Length)];
        var decoder = Encoding.UTF8.GetDecoder();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int n;
                try
                {
                    n = await stream.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (IOException) when (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && !HasLiveProcess)
                {
                    break;
                }
                if (n <= 0) break;
                if (ct.IsCancellationRequested) break;
                var charCount = decoder.GetChars(buf, 0, n, chars, 0);
                if (charCount <= 0) continue;
                ProcessDecodedChars(chars, charCount);
                Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Render);
                if (_searchActive)
                    Dispatcher.UIThread.Post(RefreshSearchMatches, DispatcherPriority.Background);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { KodoDiagnostics.LogDebug($"ReadOutputLoop stopped: {ex.Message}"); }
    }

    private void ProcessDecodedChars(char[] chars, int count)
    {
        lock (_lock)
        {
            if (Environment.TickCount64 >= _suppressOutputUntilTick)
                foreach (var rune in chars.AsSpan(0, count).EnumerateRunes()) ProcessRune(rune);
        }
    }

    private void ProcessRune(System.Text.Rune rune)
    {
        if (rune.Value < 0x20 || rune.Value == 0x7F)
        {
            var ch = (char)rune.Value;
            if (_parseState == TerminalParseState.OscString)
            {
                if (ch == '\x07') { HandleOscComplete(); _parseState = TerminalParseState.Ground; }
                else if (ch == '\x1B') _parseState = TerminalParseState.OscStringEsc;
                return;
            }
            if (_parseState != TerminalParseState.Ground)
            {
                if (ch == '\x1B') _parseState = TerminalParseState.Escape;
                return;
            }
            switch (ch)
            {
                case '\x1B': _parseState = TerminalParseState.Escape; break;
                case '\r': _cursorCol = 0; break;
                case '\n': LineFeed(); break;
                case '\b': if (_cursorCol > 0) _cursorCol--; break;
                case '\t':
                    var nextTabStop = (_cursorCol / 8 + 1) * 8;
                    if (nextTabStop >= _cols) { _cursorCol = 0; LineFeed(); }
                    else _cursorCol = nextTabStop;
                    break;
                case '\a': break;
                case '\x0E': break;
                case '\x0F': break;
                default: break;
            }
            return;
        }

        switch (_parseState)
        {
            case TerminalParseState.Ground:
                PutRune(rune);
                break;

            case TerminalParseState.Escape:
                if (rune.Value > 0x7E)
                {
                    _parseState = TerminalParseState.Ground;
                    break;
                }
                switch ((char)rune.Value)
                {
                    case '[': _csiParam.Clear(); _parseState = TerminalParseState.CsiEntry; break;
                    case ']': _oscBuf.Clear(); _parseState = TerminalParseState.OscString; break;
                    case 'M': ReverseLineFeed(); _parseState = TerminalParseState.Ground; break;
                    case 'c': ResetTerminal(); _parseState = TerminalParseState.Ground; break;
                    case '7': SaveCursor(); _parseState = TerminalParseState.Ground; break;
                    case '8': RestoreCursor(); _parseState = TerminalParseState.Ground; break;
                    default: _parseState = TerminalParseState.Ground; break;
                }
                break;

            case TerminalParseState.CsiEntry:
            case TerminalParseState.CsiParam:
                if (rune.Value is '?' or '>' or '!')
                {
                    _csiParam.Append((char)rune.Value);
                    _parseState = TerminalParseState.CsiParam;
                }
                else if (rune.Value is >= '0' and <= '9' or ';')
                {
                    _csiParam.Append((char)rune.Value);
                    _parseState = TerminalParseState.CsiParam;
                }
                else if (rune.Value is >= 0x40 and <= 0x7E)
                {
                    DispatchCsi((char)rune.Value, _csiParam.ToString());
                    _parseState = TerminalParseState.Ground;
                }
                else
                {
                    _parseState = TerminalParseState.CsiIgnore;
                }
                break;

            case TerminalParseState.CsiIgnore:
                if (rune.Value is >= 0x40 and <= 0x7E) _parseState = TerminalParseState.Ground;
                break;

            case TerminalParseState.OscString:
                if (rune.Value is '\x07' or '\x9C') { HandleOscComplete(); _parseState = TerminalParseState.Ground; }
                else if (rune.Value == '\x1B') _parseState = TerminalParseState.OscStringEsc;
                else _oscBuf.Append(rune.ToString());
                break;

            case TerminalParseState.OscStringEsc:
                if (rune.Value == '\\') HandleOscComplete();
                _parseState = TerminalParseState.Ground;
                break;
        }
    }

    private void HandleOscComplete()
    {
        var s = _oscBuf.ToString();
        var sep = s.IndexOf(';');
        if (sep < 0 || !int.TryParse(s.AsSpan(0, sep), out var code)) return;

        var payload = s[(sep + 1)..];

        if (code == 0 || code == 2)
        {
            var handler = TitleChanged;
            if (handler is not null)
                Dispatcher.UIThread.Post(() => handler(this, payload));
            return;
        }

        if (code == 1337 && payload.StartsWith("CurrentDir=", StringComparison.Ordinal))
        {
            var path = payload["CurrentDir=".Length..].Trim();
            if (path.Length == 0) return;

            var handler = WorkingDirectoryChanged;
            if (handler is not null)
                Dispatcher.UIThread.Post(() => handler(this, path));
        }
    }

    private void DispatchCsi(char cmd, string param)
    {
        var priv = param.StartsWith('?');
        var raw = priv ? param[1..] : param;
        var nums = ParseNums(raw);
        int P(int i, int def = 1) => (i < nums.Count && nums[i] > 0) ? nums[i] : def;
        int P0(int i) => (i < nums.Count) ? nums[i] : 0;

        switch (cmd)
        {
            case 'A': _cursorRow = Math.Max(0, _cursorRow - P(0)); break;
            case 'B': _cursorRow = Math.Min(_rows - 1, _cursorRow + P(0)); break;
            case 'C': _cursorCol = Math.Min(_cols - 1, _cursorCol + P(0)); break;
            case 'D': _cursorCol = Math.Max(0, _cursorCol - P(0)); break;
            case 'E': _cursorRow = Math.Min(_rows - 1, _cursorRow + P(0)); _cursorCol = 0; break;
            case 'F': _cursorRow = Math.Max(0, _cursorRow - P(0)); _cursorCol = 0; break;
            case 'G': _cursorCol = Math.Min(_cols - 1, Math.Max(0, P(0) - 1)); break;
            case 'H':
            case 'f':
                _cursorRow = Math.Min(_rows - 1, Math.Max(0, P(0) - 1));
                _cursorCol = Math.Min(_cols - 1, Math.Max(0, P(1) - 1));
                break;
            case 'd': _cursorRow = Math.Min(_rows - 1, Math.Max(0, P(0) - 1)); break;

            case 'J': EraseDisplay(P0(0)); break;
            case 'K': EraseLine(P0(0)); break;

            case 'm': ApplySgr(nums); break;

            case 'h':
                if (!priv) break;
                foreach (var q in nums)
                {
                    switch (q)
                    {
                        case 25: _cursorVisible = true; break;
                        case 2004: _bracketedPasteMode = true; break;
                        case 1047: EnterAltScreen(saveCursor: false); break;
                        case 1048: SaveCursor(); break;
                        case 1049: EnterAltScreen(saveCursor: true); break;
                    }
                }
                break;
            case 'l':
                if (!priv) break;
                foreach (var q in nums)
                {
                    switch (q)
                    {
                        case 25: _cursorVisible = false; break;
                        case 2004: _bracketedPasteMode = false; break;
                        case 1047: ExitAltScreen(restoreCursor: false); break;
                        case 1048: RestoreCursor(); break;
                        case 1049: ExitAltScreen(restoreCursor: true); break;
                    }
                }
                break;
            case 'r':
                if (!priv) SetScrollRegion(P(0, 1), nums.Count > 1 ? P(1, _rows) : _rows);
                break;
            case 's': SaveCursor(); break;
            case 'u': RestoreCursor(); break;

            case 'L': InsertLines(P(0)); break;
            case 'M': DeleteLines(P(0)); break;

            case '@': InsertChars(P(0)); break;
            case 'P': DeleteChars(P(0)); break;
            case 'X': EraseChars(P(0)); break;

            case 'S': ScrollUp(P(0)); break;
            case 'T': ScrollDown(P(0)); break;
        }
    }

    private void ApplySgr(List<int> nums)
    {
        if (nums.Count == 0) { ResetAttrs(); return; }
        for (var i = 0; i < nums.Count; i++)
        {
            switch (nums[i])
            {
                case 0: ResetAttrs(); break;
                case 1: _bold = true; break;
                case 4: _underline = true; break;
                case 7: _reverse = true; break;
                case 22: _bold = false; break;
                case 24: _underline = false; break;
                case 27: _reverse = false; break;
                case >= 30 and <= 37: _fg = AnsiPalette[nums[i] - 30]; break;
                case 38:
                    if (i + 2 < nums.Count && nums[i + 1] == 5) { _fg = Palette256(nums[i + 2]); i += 2; }
                    else if (i + 4 < nums.Count && nums[i + 1] == 2) { _fg = Color.FromRgb((byte)nums[i + 2], (byte)nums[i + 3], (byte)nums[i + 4]); i += 4; }
                    break;
                case 39: _fg = _terminalForeground; break;
                case >= 40 and <= 47: _bg = AnsiPalette[nums[i] - 40]; break;
                case 48:
                    if (i + 2 < nums.Count && nums[i + 1] == 5) { _bg = Palette256(nums[i + 2]); i += 2; }
                    else if (i + 4 < nums.Count && nums[i + 1] == 2) { _bg = Color.FromRgb((byte)nums[i + 2], (byte)nums[i + 3], (byte)nums[i + 4]); i += 4; }
                    break;
                case 49: _bg = _terminalBackground; break;
                case >= 90 and <= 97: _fg = AnsiPalette[nums[i] - 90 + 8]; break;
                case >= 100 and <= 107: _bg = AnsiPalette[nums[i] - 100 + 8]; break;
            }
        }
    }

    private void ResetAttrs() { _fg = _terminalForeground; _bg = _terminalBackground; _bold = false; _underline = false; _reverse = false; }
    private void ResetTerminal()
    {
        ResetAttrs();
        if (_altActive) ExitAltScreen(restoreCursor: false);
        ResetScrollRegion();
        _cursorRow = 0; _cursorCol = 0;
        ClearAllCells();
    }

    private void SetCell(int r, int c, string text)
    {
        if (r < 0 || r >= _rows || c < 0 || c >= _cols) return;
        var fg = _reverse ? _bg : _fg;
        var bg = _reverse ? _fg : _bg;
        _cells[r, c] = new TermCell(text, fg, bg, _bold, _underline);
    }

    private void PutRune(System.Text.Rune rune)
    {
        var category = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(rune.Value);
        if (category == System.Globalization.UnicodeCategory.NonSpacingMark ||
            category == System.Globalization.UnicodeCategory.SpacingCombiningMark ||
            category == System.Globalization.UnicodeCategory.EnclosingMark)
        {
            if (_cursorCol > 0)
            {
                var prev = _cells[_cursorRow, _cursorCol - 1];
                if (!string.IsNullOrEmpty(prev.Text) && prev.Text != WideContinuation)
                    _cells[_cursorRow, _cursorCol - 1] = prev with { Text = prev.Text + rune.ToString() };
            }
            return;
        }
        var text = rune.ToString();
        if (IsWideRune(rune))
        {
            if (_cursorCol >= _cols - 1)
            {
                _cursorCol = 0;
                LineFeed();
            }
            SetCell(_cursorRow, _cursorCol, text);
            if (_cursorCol + 1 < _cols)
                SetCell(_cursorRow, _cursorCol + 1, WideContinuation);
            _cursorCol += 2;
            if (_cursorCol >= _cols) { _cursorCol = 0; LineFeed(); }
            return;
        }
        SetCell(_cursorRow, _cursorCol, text);
        _cursorCol++;
        if (_cursorCol >= _cols) { _cursorCol = 0; LineFeed(); }
    }

    private static bool IsWideRune(System.Text.Rune rune)
    {
        var v = rune.Value;
        return (v >= 0x1100 && v <= 0x115F)
            || (v >= 0x2E80 && v <= 0xA4CF)
            || (v >= 0xAC00 && v <= 0xD7A3)
            || (v >= 0xF900 && v <= 0xFAFF)
            || (v >= 0xFE30 && v <= 0xFE4F)
            || (v >= 0xFF00 && v <= 0xFF60)
            || (v >= 0xFFE0 && v <= 0xFFE6)
            || (v >= 0x1F000 && v <= 0x1FAFF)
            || (v >= 0x20000 && v <= 0x3FFFD);
    }

    private int RegionBottom => Math.Min(_scrollBottom, _rows - 1);
    private bool HasScrollRegion => _scrollTop > 0 || RegionBottom < _rows - 1;

    private void ResetScrollRegion() { _scrollTop = 0; _scrollBottom = int.MaxValue; }

    private void SetScrollRegion(int top1Based, int bottom1Based)
    {
        var top = Math.Clamp(top1Based - 1, 0, _rows - 1);
        var bottom = bottom1Based <= 0 ? _rows - 1 : Math.Clamp(bottom1Based - 1, 0, _rows - 1);
        if (top >= bottom) { ResetScrollRegion(); return; }
        _scrollTop = top;
        _scrollBottom = bottom;
        _cursorRow = top;
        _cursorCol = 0;
    }

    private void SaveCursor()
    {
        _savedRow = _cursorRow; _savedCol = _cursorCol;
        _savedFg = _fg; _savedBg = _bg;
        _savedBold = _bold; _savedUnderline = _underline; _savedReverse = _reverse;
    }

    private void RestoreCursor()
    {
        _cursorRow = Math.Clamp(_savedRow, 0, _rows - 1);
        _cursorCol = Math.Clamp(_savedCol, 0, _cols - 1);
        _fg = _savedFg; _bg = _savedBg;
        _bold = _savedBold; _underline = _savedUnderline; _reverse = _savedReverse;
    }

    private void EnterAltScreen(bool saveCursor)
    {
        if (saveCursor) SaveCursor();
        if (!_altActive)
        {
            _altCells = _cells;
            _altCursorRow = _cursorRow; _altCursorCol = _cursorCol;
            _cells = new TermCell[_rows, _cols];
            _cursorRow = 0; _cursorCol = 0;
            _scrollOffset = 0;
            _altActive = true;
        }
        ResetScrollRegion();
    }

    private void ExitAltScreen(bool restoreCursor)
    {
        if (_altActive)
        {
            if (_altCells is not null)
            {
                var restored = new TermCell[_rows, _cols];
                var copyR = Math.Min(_rows, _altCells.GetLength(0));
                var copyC = Math.Min(_cols, _altCells.GetLength(1));
                for (var r = 0; r < copyR; r++)
                    for (var c = 0; c < copyC; c++)
                        restored[r, c] = _altCells[r, c];
                _cells = restored;
                _cursorRow = Math.Clamp(_altCursorRow, 0, _rows - 1);
                _cursorCol = Math.Clamp(_altCursorCol, 0, _cols - 1);
            }
            _altCells = null;
            _altActive = false;
            _scrollOffset = 0;
        }
        if (restoreCursor) RestoreCursor();
        ResetScrollRegion();
    }

    private void LineFeed()
    {
        var bottom = RegionBottom;
        if (_cursorRow < bottom) { _cursorRow++; return; }
        if (_cursorRow == bottom)
        {
            if (!HasScrollRegion) ScrollUp(1);
            else ScrollRegionUp(1);
            return;
        }
        _cursorRow++;
        if (_cursorRow >= _rows) { ScrollUp(1); _cursorRow = _rows - 1; }
    }

    private void ReverseLineFeed()
    {
        if (_cursorRow > _scrollTop) { _cursorRow--; return; }
        if (_cursorRow == _scrollTop)
        {
            if (!HasScrollRegion) { ScrollDown(1); }
            else ScrollRegionDown(1);
            return;
        }
        _cursorRow--;
        if (_cursorRow < 0) { ScrollDown(1); _cursorRow = 0; }
    }

    private void ScrollRegionUp(int n)
    {
        var top = _scrollTop;
        var bottom = RegionBottom;
        n = Math.Clamp(n, 0, bottom - top + 1);
        for (var r = top; r <= bottom - n; r++)
            for (var c = 0; c < _cols; c++)
                _cells[r, c] = _cells[r + n, c];
        for (var r = Math.Max(top, bottom - n + 1); r <= bottom; r++)
            for (var c = 0; c < _cols; c++)
                _cells[r, c] = default;
    }

    private void ScrollRegionDown(int n)
    {
        var top = _scrollTop;
        var bottom = RegionBottom;
        n = Math.Clamp(n, 0, bottom - top + 1);
        for (var r = bottom; r >= top + n; r--)
            for (var c = 0; c < _cols; c++)
                _cells[r, c] = _cells[r - n, c];
        for (var r = top; r < top + n && r <= bottom; r++)
            for (var c = 0; c < _cols; c++)
                _cells[r, c] = default;
    }

    private void ScrollUp(int n)
    {
        var top = _scrollTop;
        var bottom = RegionBottom;
        if (top != 0 || bottom != _rows - 1)
        {
            ScrollRegionUp(n);
            return;
        }
        n = Math.Clamp(n, 0, _rows);
        if (!_altActive)
        {
            for (var r = 0; r < n; r++)
            {
                var row = new TermCell[_cols];
                for (var c = 0; c < _cols; c++) row[c] = _cells[r, c];
                _scrollback.Add(row);
            }
            if (_scrollOffset > 0)
                _scrollOffset += n;

            var trimmed = _scrollback.Count > MaxScrollbackLines ? _scrollback.Count - MaxScrollbackLines : 0;
            if (trimmed > 0)
                _scrollback.RemoveRange(0, trimmed);

            _scrollOffset = Math.Clamp(_scrollOffset - trimmed, 0, _scrollback.Count);
        }

        for (var r = 0; r < _rows - n; r++)
            for (var c = 0; c < _cols; c++)
                _cells[r, c] = _cells[r + n, c];
        for (var r = Math.Max(0, _rows - n); r < _rows; r++)
            for (var c = 0; c < _cols; c++)
                _cells[r, c] = default;
    }

    private void ScrollDown(int n)
    {
        var top = _scrollTop;
        var bottom = RegionBottom;
        if (top != 0 || bottom != _rows - 1)
        {
            ScrollRegionDown(n);
            return;
        }
        n = Math.Clamp(n, 0, _rows);
        for (var r = _rows - 1; r >= n; r--)
            for (var c = 0; c < _cols; c++)
                _cells[r, c] = _cells[r - n, c];
        for (var r = 0; r < n; r++)
            for (var c = 0; c < _cols; c++)
                _cells[r, c] = default;
    }

    private void EraseDisplay(int mode)
    {
        switch (mode)
        {
            case 0:
                EraseLine(0);
                for (var r = _cursorRow + 1; r < _rows; r++) ClearRow(r);
                break;
            case 1:
                for (var r = 0; r < _cursorRow; r++) ClearRow(r);
                EraseLine(1);
                break;
            case 2: ClearAllCells(); break;
            case 3: ClearAllCells(); _scrollback.Clear(); _scrollOffset = 0; break;
        }
    }

    private void EraseLine(int mode)
    {
        switch (mode)
        {
            case 0: for (var c = _cursorCol; c < _cols; c++) _cells[_cursorRow, c] = default; break;
            case 1: for (var c = 0; c <= _cursorCol; c++) _cells[_cursorRow, c] = default; break;
            case 2: ClearRow(_cursorRow); break;
        }
    }

    private void EraseChars(int n)
    {
        var end = Math.Min(_cursorCol + n, _cols);
        for (var c = _cursorCol; c < end; c++)
            _cells[_cursorRow, c] = default;
    }

    private void ClearRow(int r) { for (var c = 0; c < _cols; c++) _cells[r, c] = default; }

    private void ClearAllCells()
    {
        for (var r = 0; r < _rows; r++)
            for (var c = 0; c < _cols; c++)
                _cells[r, c] = default;
    }

    private void InsertLines(int n)
    {
        var bottom = RegionBottom;
        if (_cursorRow > bottom) return;
        n = Math.Clamp(n, 0, bottom - _cursorRow + 1);
        for (var r = bottom; r >= _cursorRow + n; r--)
            for (var c = 0; c < _cols; c++)
                _cells[r, c] = _cells[r - n, c];
        for (var r = _cursorRow; r < _cursorRow + n; r++) ClearRow(r);
    }

    private void DeleteLines(int n)
    {
        var bottom = RegionBottom;
        if (_cursorRow > bottom) return;
        n = Math.Clamp(n, 0, bottom - _cursorRow + 1);
        for (var r = _cursorRow; r <= bottom - n; r++)
            for (var c = 0; c < _cols; c++)
                _cells[r, c] = _cells[r + n, c];
        for (var r = bottom - n + 1; r <= bottom; r++) ClearRow(r);
    }

    private void InsertChars(int n)
    {
        for (var c = _cols - 1; c >= _cursorCol + n; c--)
            _cells[_cursorRow, c] = _cells[_cursorRow, c - n];
        for (var c = _cursorCol; c < _cursorCol + n && c < _cols; c++)
            _cells[_cursorRow, c] = default;
    }

    private void DeleteChars(int n)
    {
        n = Math.Clamp(n, 0, _cols - _cursorCol);
        for (var c = _cursorCol; c < _cols - n; c++)
            _cells[_cursorRow, c] = _cells[_cursorRow, c + n];
        for (var c = Math.Max(0, _cols - n); c < _cols; c++)
            _cells[_cursorRow, c] = default;
    }

    private static string? KeyToVt(Key key, KeyModifiers mods)
    {
        var ctrl = mods.HasFlag(KeyModifiers.Control);
        var shift = mods.HasFlag(KeyModifiers.Shift);
        var alt = mods.HasFlag(KeyModifiers.Alt);
        var mod = (shift ? 1 : 0) | (alt ? 2 : 0) | (ctrl ? 4 : 0);
        var modSuffix = mod > 0 ? $";{mod + 1}" : "";

        return key switch
        {
            Key.Up => mod > 0 ? $"\x1b[1{modSuffix}A" : "\x1b[A",
            Key.Down => mod > 0 ? $"\x1b[1{modSuffix}B" : "\x1b[B",
            Key.Right => mod > 0 ? $"\x1b[1{modSuffix}C" : "\x1b[C",
            Key.Left => mod > 0 ? $"\x1b[1{modSuffix}D" : "\x1b[D",

            Key.Home => mod > 0 ? $"\x1b[1{modSuffix}H" : "\x1bOH",
            Key.End => mod > 0 ? $"\x1b[1{modSuffix}F" : "\x1bOF",

            Key.Insert => $"\x1b[2{modSuffix}~",
            Key.Delete => $"\x1b[3{modSuffix}~",
            Key.PageUp => $"\x1b[5{modSuffix}~",
            Key.PageDown => $"\x1b[6{modSuffix}~",
            Key.F1 => "\x1bOP",
            Key.F2 => "\x1bOQ",
            Key.F3 => "\x1bOR",
            Key.F4 => "\x1bOS",
            Key.F5 => "\x1b[15~",
            Key.F6 => "\x1b[17~",
            Key.F7 => "\x1b[18~",
            Key.F8 => "\x1b[19~",
            Key.F9 => "\x1b[20~",
            Key.F10 => "\x1b[21~",
            Key.F11 => "\x1b[23~",
            Key.F12 => "\x1b[24~",
            Key.Tab => shift ? "\x1b[Z" : "\t",
            Key.Return => "\r",
            Key.Escape => "\x1b",
            Key.Back => ctrl ? "\x08" : "\x7f",
            _ => null
        };
    }

    private static int? ControlChar(Key key) => key switch
    {
        Key.A => 1,
        Key.B => 2,
        Key.C => 3,
        Key.D => 4,
        Key.E => 5,
        Key.F => 6,
        Key.G => 7,
        Key.H => 8,
        Key.I => 9,
        Key.J => 10,
        Key.K => 11,
        Key.L => 12,
        Key.M => 13,
        Key.N => 14,
        Key.O => 15,
        Key.P => 16,
        Key.Q => 17,
        Key.R => 18,
        Key.S => 19,
        Key.T => 20,
        Key.U => 21,
        Key.V => 22,
        Key.W => 23,
        Key.X => 24,
        Key.Y => 25,
        Key.Z => 26,
        _ => null
    };

    private static string? AltKeyChar(Key key) => key switch
    {
        Key.B => "b",
        Key.F => "f",
        Key.D => "d",
        Key.Back => "\x7f",
        Key.OemPeriod => ".",
        _ => null
    };

    private static List<int> ParseNums(string s)
    {
        var result = new List<int>();
        foreach (var part in s.Split(';'))
            if (int.TryParse(part, out var n)) result.Add(n);
            else result.Add(0);
        return result;
    }

    private static Color Palette256(int n)
    {
        if (n < 0) n = 0;
        else if (n > 255) n = 255;
        if (n < 16) return AnsiPalette[n];
        if (n < 232)
        {
            n -= 16;
            var b = n % 6; var g = (n / 6) % 6; var r = n / 36;
            return Color.FromRgb((byte)(r > 0 ? 55 + r * 40 : 0),
                                  (byte)(g > 0 ? 55 + g * 40 : 0),
                                  (byte)(b > 0 ? 55 + b * 40 : 0));
        }
        var v = (byte)(8 + (n - 232) * 10);
        return Color.FromRgb(v, v, v);
    }
}
