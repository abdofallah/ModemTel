using System.Runtime.InteropServices;

namespace MTInfrastructure.PlatformInterop
{
    internal class LinuxUdev : IDisposable
    {
        protected LinuxUdevSafeHandle _udevObject;
        private bool _isDisposed;

        public LinuxUdev()
        {
            _udevObject = (LinuxUdevSafeHandle)ThrowIfFailedNull(NativeMethods.udev_new());
        }

        protected static SafeHandle ThrowIfFailedNull(SafeHandle value)
        {
            if (!value.IsInvalid)
            {
                return value;
            }

            throw new Exception("LinuxUdevError");
        }

        protected static int ThrowIfFailedNegative(int value)
        {
            if (value >= 0)
            {
                return value;
            }

            throw new Exception("LinuxUdevError");
        }

        public void Dispose()
        {
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (_isDisposed)
            {
                return;
            }

            _udevObject.Dispose();
            _isDisposed = true;
        }
    }
}
