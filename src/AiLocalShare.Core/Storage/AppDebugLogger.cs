using System.Runtime.InteropServices;
using System.Text;

namespace AiLocalShare.Core.Storage;

/// <summary>
/// Thread-safe, auto-flushing file logger writing diagnostic and crash traces (managed + native SEH) to daily .txt files.
/// </summary>
public sealed class AppDebugLogger : IDisposable
{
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

    private readonly object _lock = new();
    private StreamWriter? _writer;
    private string _currentDateStamp = string.Empty;
    private UnhandledFilterDelegate? _uefDelegate;
    private int _crashLoggedOnce;
    private bool _disposed;

    public string LogDirectory { get; }
    public bool IsEnabled { get; set; }

    public string CurrentLogFilePath =>
        Path.Combine(LogDirectory, $"ailocalshare_debug_{DateTime.Now:yyyyMMdd}.txt");

    public AppDebugLogger(string logDirectory, bool enabled = true)
    {
        LogDirectory = logDirectory;
        IsEnabled = enabled;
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

            lock (_lock)
            {
                if (_disposed || !IsEnabled) return;
                EnsureWriter(dateStamp);
                _writer?.WriteLine(line);
            }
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
            AutoFlush = true
        };
        _currentDateStamp = dateStamp;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _uefDelegate = null;
            _writer?.Dispose();
            _writer = null;
        }
    }
}
