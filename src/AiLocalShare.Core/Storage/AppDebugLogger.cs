using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;

namespace AiLocalShare.Core.Storage;

/// <summary>
/// Thread-safe asynchronous batched file logger writing diagnostic logs off the calling thread
/// to avoid stalling UDP/TCP hot paths, while crash traces still write synchronously.
/// </summary>
public sealed class AppDebugLogger : IDisposable
{
    private const int MaxQueuedLines = 2048;

    private delegate int UnhandledFilterDelegate(IntPtr exceptionPointers);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr SetUnhandledExceptionFilter(UnhandledFilterDelegate? handler);

    [StructLayout(LayoutKind.Sequential)]
    private struct EXCEPTION_POINTERS
    {
        public IntPtr ExceptionRecord;
        public IntPtr ContextRecord;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EXCEPTION_RECORD
    {
        public uint ExceptionCode;
        public uint ExceptionFlags;
        public IntPtr ExceptionRecord;
        public IntPtr ExceptionAddress;
        public uint NumberParameters;
    }

    private readonly record struct LogEntry(string DateStamp, string Line);

    private readonly object _fileLock = new();
    private readonly Channel<LogEntry> _queue;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _writerTask;
    private StreamWriter? _writer;
    private string _currentDateStamp = string.Empty;
    private UnhandledFilterDelegate? _uefDelegate;
    private int _crashLoggedOnce;
    private long _droppedLines;
    private volatile bool _disposed;

    public string LogDirectory { get; }
    public bool IsEnabled { get; set; }
    public long DroppedLines => Interlocked.Read(ref _droppedLines);

    public string CurrentLogFilePath =>
        Path.Combine(LogDirectory, $"ailocalshare_debug_{DateTime.Now:yyyyMMdd}.txt");

    public AppDebugLogger(string logDirectory, bool enabled = true)
    {
        LogDirectory = logDirectory;
        IsEnabled = enabled;
        _queue = Channel.CreateBounded<LogEntry>(new BoundedChannelOptions(MaxQueuedLines)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        }, _ => Interlocked.Increment(ref _droppedLines));

        _writerTask = Task.Run(WriterLoopAsync);
        if (enabled)
            Write("SYS", $"=== Debug Logger Initialized (PID={Environment.ProcessId}, LogDir={LogDirectory}) ===");
    }

    public void InstallNativeCrashHandler()
    {
        if (_uefDelegate is not null) return;
        _uefDelegate = OnUnhandledNativeException;
        SetUnhandledExceptionFilter(_uefDelegate);

        AppDomain.CurrentDomain.FirstChanceException += (_, args) =>
        {
            if (_disposed || !IsEnabled) return;
            var ex = args.Exception;
            if (ex is OperationCanceledException or TaskCanceledException) return;
            if (ex is System.Net.Sockets.SocketException se && se.SocketErrorCode is System.Net.Sockets.SocketError.OperationAborted or System.Net.Sockets.SocketError.Interrupted)
                return;

            string src = ex.Source ?? string.Empty;
            if (ex is COMException or AccessViolationException or InvalidOperationException or NullReferenceException or DllNotFoundException or EntryPointNotFoundException ||
                src.Contains("AiLocalShare", StringComparison.OrdinalIgnoreCase))
            {
                Write("WARN-EX", $"[FirstChance] {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
            }
        };
    }

    private int OnUnhandledNativeException(IntPtr exceptionPointers)
    {
        const int EXCEPTION_CONTINUE_SEARCH = 0;
        if (exceptionPointers == IntPtr.Zero || _disposed || !IsEnabled)
            return EXCEPTION_CONTINUE_SEARCH;

        try
        {
            var ptrs = Marshal.PtrToStructure<EXCEPTION_POINTERS>(exceptionPointers);
            if (ptrs.ExceptionRecord == IntPtr.Zero)
                return EXCEPTION_CONTINUE_SEARCH;

            var rec = Marshal.PtrToStructure<EXCEPTION_RECORD>(ptrs.ExceptionRecord);
            if (Interlocked.Exchange(ref _crashLoggedOnce, 1) == 0)
            {
                string msg = $"[FATAL-NATIVE] ExceptionCode=0x{rec.ExceptionCode:X8} Address=0x{rec.ExceptionAddress.ToInt64():X} TID={Environment.CurrentManagedThreadId}";
                try { msg += Environment.NewLine + Environment.StackTrace; } catch { }
                WriteDirectEmergency(msg);
            }
        }
        catch { }
        return EXCEPTION_CONTINUE_SEARCH;
    }

    private void WriteDirectEmergency(string message)
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            string path = CurrentLogFilePath;
            string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [T{Environment.CurrentManagedThreadId:D2}] [CRASH] {message}{Environment.NewLine}";
            File.AppendAllText(path, line, Encoding.UTF8);
        }
        catch { }
    }

    public void Write(string category, string message)
    {
        if (_disposed || !IsEnabled) return;

        try
        {
            var now = DateTime.Now;
            string dateStamp = now.ToString("yyyyMMdd");
            string line = $"[{now:yyyy-MM-dd HH:mm:ss.fff}] [T{Environment.CurrentManagedThreadId:D2}] [{category}] {message}";

            // Crash traces bypass the async queue and flush synchronously so failure context is never lost
            if (string.Equals(category, "CRASH", StringComparison.Ordinal))
            {
                WriteSynchronously(dateStamp, line, flushNow: true);
                return;
            }

            _queue.Writer.TryWrite(new LogEntry(dateStamp, line));
        }
        catch
        {
            // Never throw from logging
        }
    }

    public void WriteException(string source, Exception? ex)
    {
        if (ex is null) return;
        Write("CRASH", $"[{source}] {ex.GetType().FullName}: {ex.Message}{Environment.NewLine}{ex.StackTrace}");
        if (ex.InnerException is not null)
            Write("CRASH", $"  Inner: {ex.InnerException.GetType().FullName}: {ex.InnerException.Message}{Environment.NewLine}{ex.InnerException.StackTrace}");
    }

    private void WriteSynchronously(string dateStamp, string line, bool flushNow)
    {
        lock (_fileLock)
        {
            if (_disposed) return;
            EnsureWriter(dateStamp);
            _writer?.WriteLine(line);
            if (flushNow)
                _writer?.Flush();
        }
    }

    private async Task WriterLoopAsync()
    {
        var reader = _queue.Reader;
        long lastFlushTicks = Environment.TickCount64;
        bool dirty = false;

        try
        {
            while (true)
            {
                // Drain available batch immediately without blocking per line
                int written = 0;
                while (written < 64 && reader.TryRead(out var entry))
                {
                    WriteSynchronously(entry.DateStamp, entry.Line, flushNow: false);
                    dirty = true;
                    written++;
                }

                long now = Environment.TickCount64;
                if (dirty && (now - lastFlushTicks >= 250 || written == 0))
                {
                    FlushLocked();
                    dirty = false;
                    lastFlushTicks = now;
                }

                if (written >= 64)
                    continue;

                if (reader.Completion.IsCompleted && !reader.TryPeek(out _))
                    break;

                if (dirty)
                {
                    using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                    var waitRead = reader.WaitToReadAsync(delayCts.Token).AsTask();
                    var delayTask = Task.Delay(250, delayCts.Token);
                    var completed = await Task.WhenAny(waitRead, delayTask).ConfigureAwait(false);
                    delayCts.Cancel();
                    if (completed == waitRead && !await waitRead.ConfigureAwait(false))
                        break;
                }
                else
                {
                    if (!await reader.WaitToReadAsync().ConfigureAwait(false))
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            // Never crash background logger
        }
        finally
        {
            // Final drain on shutdown
            try
            {
                while (reader.TryRead(out var entry))
                    WriteSynchronously(entry.DateStamp, entry.Line, flushNow: false);
                FlushLocked();
            }
            catch { }
        }
    }

    private void FlushLocked()
    {
        lock (_fileLock)
        {
            try { _writer?.Flush(); } catch { }
        }
    }

    public void Flush(int timeoutMs = 1000)
    {
        if (_disposed) return;
        long deadline = Environment.TickCount64 + timeoutMs;
        while (_queue.Reader.Count > 0 && Environment.TickCount64 < deadline)
            Thread.Sleep(5);

        // Give the background writer a moment to finish writing the last popped entry
        Thread.Sleep(15);
        FlushLocked();
    }

    private void EnsureWriter(string dateStamp)
    {
        if (_writer is not null && _currentDateStamp == dateStamp)
            return;

        _writer?.Dispose();
        _writer = null;

        Directory.CreateDirectory(LogDirectory);
        string path = Path.Combine(LogDirectory, $"ailocalshare_debug_{dateStamp}.txt");
        var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _writer = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = false
        };
        _currentDateStamp = dateStamp;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _uefDelegate = null;

        try { _queue.Writer.TryComplete(); } catch { }
        try { _cts.Cancel(); } catch { }
        try { _writerTask.Wait(1500); } catch { }

        lock (_fileLock)
        {
            try { _writer?.Flush(); } catch { }
            try { _writer?.Dispose(); } catch { }
            _writer = null;
        }
        _cts.Dispose();
    }
}
