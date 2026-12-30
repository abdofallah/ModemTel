using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Serialib_Port
{
    [SupportedOSPlatform("windows")]
    internal sealed class WindowsSerialPort : IDisposable
    {
        private const uint GENERIC_READ_WRITE = 0xC0000000;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
        private const uint PURGE_RXCLEAR = 0x0008;
        private const uint SETDTR = 5;
        private const uint SETRTS = 3;
        private const int ERROR_FILE_NOT_FOUND = 2;
        private const int ERROR_ACCESS_DENIED = 5;
        private const int ERROR_INVALID_HANDLE = 6;
        private const int ERROR_BAD_COMMAND = 22;
        private const int ERROR_GEN_FAILURE = 31;
        private const int ERROR_NO_SUCH_DEVICE = 433;
        private const int ERROR_OPERATION_ABORTED = 995;
        private const int ERROR_IO_PENDING = 997;
        private const int ERROR_DEVICE_NOT_CONNECTED = 1167;
        private const int ERROR_DEVICE_REMOVED = 1617;
        private const int SetupAttempts = 10;
        private const int RetryDelayMs = 10;
        private const int DeadPortAfterMs = 3000;

        private readonly object _stateLock = new object();
        private SafeFileHandle? _handle;
        private long _failingSince;

        public int LastError { get; private set; }

        public bool IsOpen
        {
            get
            {
                var handle = _handle;
                return handle != null && !handle.IsClosed && !handle.IsInvalid;
            }
        }

        public bool Open(string device, uint baudRate)
        {
            lock (_stateLock)
            {
                CloseHandleLocked();

                var handle = CreateFileW(device, GENERIC_READ_WRITE, 0, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    LastError = Marshal.GetLastWin32Error();
                    handle.Dispose();
                    return false;
                }

                if (!RetrySetup(() => Configure(handle, baudRate)))
                {
                    handle.Dispose();
                    return false;
                }

                _handle = handle;
                Interlocked.Exchange(ref _failingSince, 0);
                return true;
            }
        }

        public void Close()
        {
            lock (_stateLock)
            {
                CloseHandleLocked();
            }
        }

        public int Read(byte[] buffer, int offset, int count, uint timeoutMs)
        {
            return Transfer(buffer, offset, count, timeoutMs, false);
        }

        public int Write(byte[] buffer, int offset, int count, uint timeoutMs)
        {
            return Transfer(buffer, offset, count, timeoutMs, true);
        }

        public bool FlushReceiver()
        {
            var handle = _handle;
            return handle != null && !handle.IsClosed && PurgeComm(handle, PURGE_RXCLEAR);
        }

        public void Dispose()
        {
            Close();
        }

        private bool RetrySetup(Func<bool> step)
        {
            for (int attempt = 1; attempt <= SetupAttempts; attempt++)
            {
                if (step()) return true;
                LastError = Marshal.GetLastWin32Error();
                if (LastError != ERROR_GEN_FAILURE) return false;
                Thread.Sleep(RetryDelayMs);
            }
            return false;
        }

        private static bool Configure(SafeFileHandle handle, uint baudRate)
        {
            var dcb = new DCB { DCBlength = (uint)Marshal.SizeOf<DCB>() };
            if (!GetCommState(handle, ref dcb)) return false;

            dcb.BaudRate = baudRate;
            dcb.ByteSize = 8;
            dcb.Parity = 0;
            dcb.StopBits = 0;
            if (!SetCommState(handle, ref dcb)) return false;

            var timeouts = new COMMTIMEOUTS
            {
                ReadIntervalTimeout = uint.MaxValue,
                ReadTotalTimeoutMultiplier = uint.MaxValue,
                ReadTotalTimeoutConstant = uint.MaxValue - 1,
                WriteTotalTimeoutMultiplier = 0,
                WriteTotalTimeoutConstant = 0
            };
            if (!SetCommTimeouts(handle, ref timeouts)) return false;

            EscapeCommFunction(handle, SETDTR);
            EscapeCommFunction(handle, SETRTS);
            return true;
        }

        private unsafe int Transfer(byte[] buffer, int offset, int count, uint timeoutMs, bool isWrite)
        {
            var handle = _handle;
            if (handle == null || handle.IsClosed) return -1;
            if (count == 0) return 0;

            bool addedRef = false;
            try
            {
                handle.DangerousAddRef(ref addedRef);
                using var completed = new ManualResetEvent(false);
                NativeOverlapped overlapped = default;
                overlapped.EventHandle = completed.SafeWaitHandle.DangerousGetHandle();

                fixed (byte* start = &buffer[offset])
                {
                    bool finished = isWrite
                        ? WriteFile(handle, start, (uint)count, IntPtr.Zero, &overlapped)
                        : ReadFile(handle, start, (uint)count, IntPtr.Zero, &overlapped);

                    if (!finished)
                    {
                        int startError = Marshal.GetLastWin32Error();
                        if (startError != ERROR_IO_PENDING) return Fail(handle, startError);

                        if (!completed.WaitOne((int)Math.Min(timeoutMs, int.MaxValue)))
                        {
                            CancelIoEx(handle, &overlapped);
                        }
                    }

                    if (!GetOverlappedResult(handle, &overlapped, out uint transferred, true))
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error == ERROR_OPERATION_ABORTED && !handle.IsClosed) return (int)transferred;
                        return Fail(handle, error);
                    }

                    Interlocked.Exchange(ref _failingSince, 0);
                    return (int)transferred;
                }
            }
            catch (ObjectDisposedException)
            {
                return -1;
            }
            finally
            {
                if (addedRef) handle.DangerousRelease();
            }
        }

        private int Fail(SafeFileHandle handle, int error)
        {
            LastError = error;
            long now = Environment.TickCount64;
            long since = Interlocked.CompareExchange(ref _failingSince, now, 0);
            bool failingTooLong = since != 0 && now - since > DeadPortAfterMs;

            bool deviceGone = error is ERROR_FILE_NOT_FOUND or ERROR_ACCESS_DENIED or ERROR_INVALID_HANDLE
                or ERROR_BAD_COMMAND or ERROR_NO_SUCH_DEVICE or ERROR_DEVICE_NOT_CONNECTED or ERROR_DEVICE_REMOVED;

            if (deviceGone || failingTooLong)
            {
                lock (_stateLock)
                {
                    if (ReferenceEquals(_handle, handle)) CloseHandleLocked();
                }
            }
            return -1;
        }

        private unsafe void CloseHandleLocked()
        {
            var handle = _handle;
            _handle = null;
            if (handle == null || handle.IsClosed) return;
            CancelIoEx(handle, null);
            handle.Dispose();
        }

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
            public byte XonChar;
            public byte XoffChar;
            public byte ErrorChar;
            public byte EofChar;
            public byte EvtChar;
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

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern SafeFileHandle CreateFileW(string fileName, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetCommState(SafeFileHandle handle, ref DCB dcb);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetCommState(SafeFileHandle handle, ref DCB dcb);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetCommTimeouts(SafeFileHandle handle, ref COMMTIMEOUTS timeouts);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool EscapeCommFunction(SafeFileHandle handle, uint function);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool PurgeComm(SafeFileHandle handle, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern unsafe bool ReadFile(SafeFileHandle handle, byte* buffer, uint count, IntPtr read, NativeOverlapped* overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern unsafe bool WriteFile(SafeFileHandle handle, byte* buffer, uint count, IntPtr written, NativeOverlapped* overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern unsafe bool GetOverlappedResult(SafeFileHandle handle, NativeOverlapped* overlapped, out uint transferred, bool wait);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern unsafe bool CancelIoEx(SafeFileHandle handle, NativeOverlapped* overlapped);
    }
}
