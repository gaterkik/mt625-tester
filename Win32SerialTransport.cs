using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Mt625Tester;

/// <summary>
/// Прямой транспорт COM-порта через Win32 API (Overlapped I/O + CancelIoEx).
/// Обходит баг .NET Framework 4.x SerialStream.Write() -> EndWrite() -> WaitHandle.WaitOne() без таймаута.
/// </summary>
public sealed class Win32SerialTransport : ISerialTransport
{
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000;

    private const uint PURGE_TXABORT = 0x0001;
    private const uint PURGE_RXABORT = 0x0002;
    private const uint PURGE_TXCLEAR = 0x0004;
    private const uint PURGE_RXCLEAR = 0x0008;

    private const int ERROR_IO_PENDING = 997;
    private const int ERROR_OPERATION_ABORTED = 995;

    [StructLayout(LayoutKind.Sequential)]
    private struct DCB
    {
        public uint DCBlength;
        public uint BaudRate;
        public uint Flags;
        public ushort wReserved;
        public ushort XonLim;
        public ushort XoffLim;
        public byte ByteSize;
        public byte Parity;
        public byte StopBits;
        public sbyte XonChar;
        public sbyte XoffChar;
        public sbyte ErrorChar;
        public sbyte EofChar;
        public sbyte EvtChar;
        public ushort wReserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct COMMTIMEOUTS
    {
        public uint ReadIntervalTimeout;
        public uint ReadTotalTimeoutMultiplier;
        public uint ReadTotalTimeoutConstant;
        public uint WriteTotalTimeoutMultiplier;
        public uint WriteTotalTimeoutConstant;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetCommState(SafeFileHandle hFile, ref DCB lpDCB);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommState(SafeFileHandle hFile, ref DCB lpDCB);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommTimeouts(SafeFileHandle hFile, ref COMMTIMEOUTS lpCommTimeouts);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetupComm(SafeFileHandle hFile, uint dwInQueue, uint dwOutQueue);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PurgeComm(SafeFileHandle hFile, uint dwFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ClearCommError(SafeFileHandle hFile, out uint lpErrors, IntPtr lpStat);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(
        SafeFileHandle hFile,
        IntPtr lpBuffer,
        uint nNumberOfBytesToWrite,
        IntPtr lpNumberOfBytesWritten,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(
        SafeFileHandle hFile,
        IntPtr lpBuffer,
        uint nNumberOfBytesToRead,
        IntPtr lpNumberOfBytesRead,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetOverlappedResult(
        SafeFileHandle hFile,
        IntPtr lpOverlapped,
        out uint lpNumberOfBytesTransferred,
        bool bWait);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(SafeFileHandle hFile, IntPtr lpOverlapped);

    private SafeFileHandle? _handle;
    private int _readTimeoutMs = 300;
    private int _writeTimeoutMs = 300;

    public string PortName { get; private set; } = string.Empty;
    public int BaudRate { get; private set; } = 115200;
    public bool IsOpen => _handle != null && !_handle.IsInvalid && !_handle.IsClosed;

    public static string NormalizeDisplayPort(string portName)
    {
        if (string.IsNullOrWhiteSpace(portName))
            return string.Empty;

        string p = portName.Trim();
        if (p.StartsWith(@"\\.\", StringComparison.Ordinal))
            p = p.Substring(4);

        bool allDigits = p.Length > 0;
        for (int i = 0; i < p.Length; i++)
        {
            if (!char.IsDigit(p[i]))
            {
                allDigits = false;
                break;
            }
        }
        if (allDigits)
            return "COM" + p;

        if (p.StartsWith("COM", StringComparison.OrdinalIgnoreCase))
            return p.ToUpperInvariant();

        return p;
    }

    private static string ToDevicePath(string portName)
    {
        string normalized = NormalizeDisplayPort(portName);
        if (normalized.StartsWith("COM", StringComparison.OrdinalIgnoreCase) &&
            !normalized.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return @"\\.\" + normalized;
        }
        return portName.Trim();
    }

    public void Open(string portName, int baudRate, int readTimeoutMs, int writeTimeoutMs)
    {
        Close();

        string display = NormalizeDisplayPort(portName);
        if (string.IsNullOrEmpty(display))
            throw new ArgumentException("Не указан COM-порт.", nameof(portName));

        string devicePath = ToDevicePath(display);
        SafeFileHandle h = CreateFile(
            devicePath,
            GENERIC_READ | GENERIC_WRITE,
            0,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_FLAG_OVERLAPPED,
            IntPtr.Zero);

        if (h.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            h.Dispose();
            throw new Win32Exception(err, "Не удалось открыть " + display + ": " + new Win32Exception(err).Message);
        }

        try
        {
            SetupComm(h, 4096, 4096);

            DCB dcb = new DCB();
            dcb.DCBlength = (uint)Marshal.SizeOf(typeof(DCB));
            if (!GetCommState(h, ref dcb))
            {
                int err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err, "GetCommState failed: " + new Win32Exception(err).Message);
            }

            dcb.BaudRate = (uint)baudRate;
            dcb.ByteSize = 8;
            dcb.Parity = 0;     // NOPARITY
            dcb.StopBits = 0;   // ONESTOPBIT
            // fBinary = 1, fDtrControl = DTR_CONTROL_ENABLE (0x0010), fRtsControl = RTS_CONTROL_ENABLE (0x1000), flow control off
            dcb.Flags = 0x0001 | 0x0010 | 0x1000;

            if (!SetCommState(h, ref dcb))
            {
                int err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err, "SetCommState failed: " + new Win32Exception(err).Message);
            }

            ClearCommError(h, out _, IntPtr.Zero);

            COMMTIMEOUTS timeouts = new COMMTIMEOUTS
            {
                ReadIntervalTimeout = 20,
                ReadTotalTimeoutMultiplier = 0,
                ReadTotalTimeoutConstant = 40,
                WriteTotalTimeoutMultiplier = 0,
                WriteTotalTimeoutConstant = (uint)Math.Max(100, writeTimeoutMs)
            };

            if (!SetCommTimeouts(h, ref timeouts))
            {
                int err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err, "SetCommTimeouts failed: " + new Win32Exception(err).Message);
            }

            PurgeComm(h, PURGE_RXCLEAR | PURGE_TXCLEAR);

            _handle = h;
            PortName = display;
            BaudRate = baudRate;
            _readTimeoutMs = Math.Max(50, readTimeoutMs);
            _writeTimeoutMs = Math.Max(100, writeTimeoutMs);
        }
        catch
        {
            h.Dispose();
            throw;
        }
    }

    public void Close()
    {
        SafeFileHandle? h = _handle;
        _handle = null;
        if (h == null)
            return;

        // Без PurgeComm перед CloseHandle — на FTDI FTSER2K.SYS он способен зависнуть в ядре.
        Thread closer = new Thread(() =>
        {
            try
            {
                h.Dispose();
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Win32Serial", "Dispose handle: " + ex.Message);
            }
        })
        {
            IsBackground = true,
            Name = "Win32SerialClose"
        };
        closer.Start();
        if (!closer.Join(1500))
            AppLogger.Warn("Win32Serial", "CloseHandle завис дольше 1500 мс на " + PortName + " (возможен зависший USB-COM драйвер).");
    }

    public void Reopen()
    {
        string port = PortName;
        int baud = BaudRate;
        int rto = _readTimeoutMs;
        int wto = _writeTimeoutMs;
        if (string.IsNullOrEmpty(port))
            throw new InvalidOperationException("Порт не был открыт ранее.");

        Close();
        Thread.Sleep(100);
        Open(port, baud, rto, wto);
        Purge();
    }

    public void Purge()
    {
        SafeFileHandle? h = _handle;
        if (h == null || h.IsInvalid || h.IsClosed)
            return;

        if (!PurgeComm(h, PURGE_RXCLEAR | PURGE_TXCLEAR))
        {
            int err = Marshal.GetLastWin32Error();
            AppLogger.Warn("Win32Serial", "PurgeComm failed (" + err + "): " + new Win32Exception(err).Message);
        }
    }

    public TransportIoResult Write(byte[] data, int offset, int count, int timeoutMs)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        if (offset < 0 || count < 0 || offset + count > data.Length)
            throw new ArgumentOutOfRangeException(nameof(count));
        if (count == 0)
            return TransportIoResult.Ok(0);

        int safetyWaitMs = Math.Max(timeoutMs + 400, 600);
        TransportIoResult res = ExecuteOverlapped(isWrite: true, data, offset, count, safetyWaitMs);
        if (res.Status == TransportIoStatus.Ok && res.BytesTransferred == 0)
        {
            TryClearCommError();
            return TransportIoResult.Timeout(0, "Таймаут записи TX (0 байт)");
        }
        if (res.Status != TransportIoStatus.Ok)
            TryClearCommError();
        return res;
    }

    public TransportIoResult Read(byte[] buffer, int offset, int count, int timeoutMs)
    {
        if (buffer == null) throw new ArgumentNullException(nameof(buffer));
        if (offset < 0 || count < 0 || offset + count > buffer.Length)
            throw new ArgumentOutOfRangeException(nameof(count));
        if (count == 0)
            return TransportIoResult.Ok(0);

        int budgetMs = Math.Max(10, timeoutMs);
        System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            int remaining = budgetMs - (int)sw.ElapsedMilliseconds;
            if (remaining <= 0)
                return TransportIoResult.Timeout(0, "Таймаут чтения RX (" + budgetMs + " мс)");

            // Страховочный waitMs намного больше ReadTotalTimeoutConstant (40 мс):
            // штатное отсутствие байт возвращается чисто драйвером без CancelIoEx.
            int safetyWaitMs = Math.Max(500, remaining + 300);
            TransportIoResult res = ExecuteOverlapped(isWrite: false, buffer, offset, count, safetyWaitMs);
            if (res.Status == TransportIoStatus.Ok)
            {
                if (res.BytesTransferred > 0)
                    return res;
                continue;
            }

            TryClearCommError();
            return res;
        }
    }

    private void TryClearCommError()
    {
        SafeFileHandle? h = _handle;
        if (h != null && !h.IsInvalid && !h.IsClosed)
        {
            try { ClearCommError(h, out _, IntPtr.Zero); }
            catch { }
        }
    }

    private TransportIoResult ExecuteOverlapped(bool isWrite, byte[] buffer, int offset, int count, int waitTimeoutMs)
    {
        SafeFileHandle? h = _handle;
        if (h == null || h.IsInvalid || h.IsClosed)
            return TransportIoResult.Error(0, "Порт закрыт.");

        GCHandle pinned = default;
        IntPtr ovPtr = IntPtr.Zero;
        ManualResetEvent? mre = null;
        bool eventRefAdded = false;

        try
        {
            mre = new ManualResetEvent(false);
            mre.SafeWaitHandle.DangerousAddRef(ref eventRefAdded);

            int ovSize = Marshal.SizeOf(typeof(NativeOverlapped));
            ovPtr = Marshal.AllocHGlobal(ovSize);
            NativeOverlapped ov = new NativeOverlapped
            {
                EventHandle = mre.SafeWaitHandle.DangerousGetHandle()
            };
            Marshal.StructureToPtr(ov, ovPtr, false);

            pinned = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            IntPtr bufPtr = IntPtr.Add(pinned.AddrOfPinnedObject(), offset);

            bool ok = isWrite
                ? WriteFile(h, bufPtr, (uint)count, IntPtr.Zero, ovPtr)
                : ReadFile(h, bufPtr, (uint)count, IntPtr.Zero, ovPtr);

            if (ok)
            {
                uint syncBytes;
                if (!GetOverlappedResult(h, ovPtr, out syncBytes, false))
                {
                    int syncErr = Marshal.GetLastWin32Error();
                    return TransportIoResult.Error(syncErr, new Win32Exception(syncErr).Message);
                }
                return TransportIoResult.Ok((int)syncBytes);
            }

            int err = Marshal.GetLastWin32Error();
            if (err != ERROR_IO_PENDING)
                return TransportIoResult.Error(err, new Win32Exception(err).Message);

            bool signaled = mre.WaitOne(waitTimeoutMs);
            if (!signaled)
            {
                // КРИТИЧНО: отменяем I/O и дожидаемся завершения через GetOverlappedResult(bWait: true)
                // ДО освобождения pinned buffer и NativeOverlapped!
                CancelIoEx(h, ovPtr);
                uint canceledBytes;
                bool cancelRes = GetOverlappedResult(h, ovPtr, out canceledBytes, true);
                if (cancelRes && canceledBytes > 0)
                    return TransportIoResult.Ok((int)canceledBytes);

                return TransportIoResult.Timeout(
                    (int)canceledBytes,
                    isWrite ? "Таймаут записи TX (CancelIoEx после " + waitTimeoutMs + " мс)" : "Таймаут чтения RX (CancelIoEx после " + waitTimeoutMs + " мс)");
            }

            uint completed;
            if (!GetOverlappedResult(h, ovPtr, out completed, false))
            {
                int resErr = Marshal.GetLastWin32Error();
                if (resErr == ERROR_OPERATION_ABORTED)
                    return TransportIoResult.Timeout((int)completed, "Операция прервана по таймауту");
                return TransportIoResult.Error(resErr, new Win32Exception(resErr).Message);
            }

            return TransportIoResult.Ok((int)completed);
        }
        catch (Exception ex)
        {
            return TransportIoResult.Error(0, ex.Message);
        }
        finally
        {
            if (pinned.IsAllocated)
                pinned.Free();
            if (ovPtr != IntPtr.Zero)
                Marshal.FreeHGlobal(ovPtr);
            if (mre != null)
            {
                if (eventRefAdded)
                    mre.SafeWaitHandle.DangerousRelease();
                mre.Dispose();
            }
        }
    }

    public void Dispose()
    {
        Close();
    }
}
