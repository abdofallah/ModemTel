using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MTInfrastructure.PlatformInterop.Linux
{
    [SupportedOSPlatform("linux")]
    internal static class AlsaAudioInterop
    {
        // --- PCM Functions ---
        [DllImport(Libraries.LibAsound, EntryPoint = "snd_pcm_open", SetLastError = true)]
        private static extern int SndPcmOpen(ref IntPtr pcm, string name, SndPcmStream stream, SndPcmOpenMode mode);

        [DllImport(Libraries.LibAsound, EntryPoint = "snd_pcm_close", SetLastError = true)]
        private static extern int SndPcmClose(IntPtr pcm);

        [DllImport(Libraries.LibAsound, EntryPoint = "snd_pcm_readi", SetLastError = true)]
        private static extern long SndPcmReadi(IntPtr pcm, IntPtr buffer, ulong size); // size is number of frames

        [DllImport(Libraries.LibAsound, EntryPoint = "snd_pcm_writei", SetLastError = true)]
        private static extern long SndPcmWritei(IntPtr pcm, IntPtr buffer, ulong size); // size is number of frames

        [DllImport(Libraries.LibAsound, EntryPoint = "snd_pcm_prepare", SetLastError = true)]
        private static extern int SndPcmPrepare(IntPtr pcm);

        [DllImport(Libraries.LibAsound, EntryPoint = "snd_pcm_recover", SetLastError = true)]
        private static extern int SndPcmRecover(IntPtr pcm, int err, int silent); // Recovers from underrun/overrun

        [DllImport(Libraries.LibAsound, EntryPoint = "snd_strerror", SetLastError = true)]
        private static extern IntPtr SndStrerror(int errnum); // Gets error string

        // --- Hardware Parameter Functions ---
        [DllImport(Libraries.LibAsound, EntryPoint = "snd_pcm_hw_params_malloc", SetLastError = true)]
        private static extern int SndPcmHwParamsMalloc(ref IntPtr ptr);

        [DllImport(Libraries.LibAsound, EntryPoint = "snd_pcm_hw_params_free", SetLastError = true)]
        private static extern void SndPcmHwParamsFree(IntPtr obj);

        [DllImport(Libraries.LibAsound, EntryPoint = "snd_pcm_hw_params_any", SetLastError = true)]
        private static extern int SndPcmHwParamsAny(IntPtr pcm, IntPtr paramsPtr);

        [DllImport(Libraries.LibAsound, EntryPoint = "snd_pcm_hw_params", SetLastError = true)]
        private static extern int SndPcmHwParams(IntPtr pcm, IntPtr paramsPtr);

        [DllImport(Libraries.LibAsound, EntryPoint = "snd_pcm_hw_params_set_access", SetLastError = true)]
        private static extern int SndPcmHwParamsSetAccess(IntPtr pcm, IntPtr paramsPtr, SndPcmAccess access);

        [DllImport(Libraries.LibAsound, EntryPoint = "snd_pcm_hw_params_set_format", SetLastError = true)]
        private static extern int SndPcmHwParamsSetFormat(IntPtr pcm, IntPtr paramsPtr, SndPcmFormat format);

        [DllImport(Libraries.LibAsound, EntryPoint = "snd_pcm_hw_params_set_rate_near", SetLastError = true)]
        private static extern int SndPcmHwParamsSetRateNear(IntPtr pcm, IntPtr paramsPtr, ref uint rate, IntPtr dir); // dir can be NULL

        [DllImport(Libraries.LibAsound, EntryPoint = "snd_pcm_hw_params_set_channels", SetLastError = true)]
        private static extern int SndPcmHwParamsSetChannels(IntPtr pcm, IntPtr paramsPtr, uint channels);

        [DllImport(Libraries.LibAsound, EntryPoint = "snd_pcm_hw_params_set_period_size_near", SetLastError = true)]
        private static extern int SndPcmHwParamsSetPeriodSizeNear(IntPtr pcm, IntPtr paramsPtr, ref ulong frames, IntPtr dir); // dir can be NULL

        [DllImport(Libraries.LibAsound, EntryPoint = "snd_pcm_hw_params_set_buffer_size_near", SetLastError = true)]
        private static extern int SndPcmHwParamsSetBufferSizeNear(IntPtr pcm, IntPtr paramsPtr, ref ulong frames);

        // --- Card/Device Listing (Simplified) ---
        [DllImport(Libraries.LibAsound, EntryPoint = "snd_card_next", SetLastError = true)]
        private static extern int SndCardNext(ref int card);

        [DllImport(Libraries.LibAsound, EntryPoint = "snd_card_get_name", SetLastError = true)]
        private static extern int SndCardGetName(int card, out IntPtr namePtr);


        // --- Helper Methods ---

        private static string GetAlsaError(int errCode)
        {
            IntPtr errPtr = SndStrerror(errCode);
            return Marshal.PtrToStringAnsi(errPtr) ?? $"Unknown ALSA Error ({errCode})";
        }

        public static IntPtr OpenDevice(string deviceName, SndPcmStream stream, SndPcmOpenMode mode)
        {
            IntPtr handle = IntPtr.Zero;
            int err = SndPcmOpen(ref handle, deviceName, stream, mode);
            if (err < 0)
            {
                Console.WriteLine($"ALSA Error opening {stream} device '{deviceName}': {GetAlsaError(err)} ({err})");
                return IntPtr.Zero;
            }
            Console.WriteLine($"ALSA {stream} device '{deviceName}' opened successfully.");
            return handle;
        }

        public static void CloseDevice(ref IntPtr handle)
        {
            if (handle != IntPtr.Zero)
            {
                int err = SndPcmClose(handle);
                if (err < 0)
                {
                    Console.WriteLine($"ALSA Error closing device: {GetAlsaError(err)} ({err})");
                }
                handle = IntPtr.Zero;
            }
        }

        public static bool SetHardwareParams(IntPtr handle, uint sampleRate, uint channels, SndPcmFormat format)
        {
            IntPtr hwParams = IntPtr.Zero;
            int err;

            try
            {
                err = SndPcmHwParamsMalloc(ref hwParams);
                if (err < 0) { Console.WriteLine($"ALSA Error allocating hw_params: {GetAlsaError(err)}"); return false; }

                err = SndPcmHwParamsAny(handle, hwParams);
                if (err < 0) { Console.WriteLine($"ALSA Error initializing hw_params: {GetAlsaError(err)}"); return false; }

                err = SndPcmHwParamsSetAccess(handle, hwParams, SndPcmAccess.RwInterleaved);
                if (err < 0) { Console.WriteLine($"ALSA Error setting access: {GetAlsaError(err)}"); return false; }

                err = SndPcmHwParamsSetFormat(handle, hwParams, format);
                if (err < 0) { Console.WriteLine($"ALSA Error setting format {format}: {GetAlsaError(err)}"); return false; }

                uint actualRate = sampleRate;
                err = SndPcmHwParamsSetRateNear(handle, hwParams, ref actualRate, IntPtr.Zero);
                if (err < 0) { Console.WriteLine($"ALSA Error setting rate {sampleRate}: {GetAlsaError(err)}"); return false; }
                if (actualRate != sampleRate) { Console.WriteLine($"ALSA Warning: Rate {sampleRate} not available, using {actualRate}"); }

                err = SndPcmHwParamsSetChannels(handle, hwParams, channels);
                if (err < 0) { Console.WriteLine($"ALSA Error setting channels {channels}: {GetAlsaError(err)}"); return false; }

                // Optional: Set period and buffer size (can use defaults or tune for latency)
                ulong periodSize = (ulong)sampleRate / 25; // Target ~40ms period
                err = SndPcmHwParamsSetPeriodSizeNear(handle, hwParams, ref periodSize, IntPtr.Zero);
                if (err < 0) { Console.WriteLine($"ALSA Error setting period size: {GetAlsaError(err)}"); return false; }

                ulong bufferSize = periodSize * 4; // Buffer holds ~4 periods
                err = SndPcmHwParamsSetBufferSizeNear(handle, hwParams, ref bufferSize);
                if (err < 0) { Console.WriteLine($"ALSA Error setting buffer size: {GetAlsaError(err)}"); return false; }


                // Apply hardware parameters
                err = SndPcmHwParams(handle, hwParams);
                if (err < 0) { Console.WriteLine($"ALSA Error applying hw_params: {GetAlsaError(err)}"); return false; }

                Console.WriteLine($"ALSA hw_params set: Rate={actualRate}, Channels={channels}, Format={format}, Period={periodSize}, Buffer={bufferSize}");
                return true;
            }
            finally
            {
                if (hwParams != IntPtr.Zero)
                {
                    SndPcmHwParamsFree(hwParams);
                }
            }
        }

        public static long ReadFromDevice(IntPtr handle, IntPtr buffer, long frames)
        {
            long result = SndPcmReadi(handle, buffer, (ulong)frames);
            if (result < 0)
            {
                if (result == AlsaError.EPIPE) // Overrun/underrun
                {
                    // Attempt recovery
                    int recoverResult = SndPcmRecover(handle, AlsaError.EPIPE, 0); // 0 = don't be silent
                    if (recoverResult < 0)
                    {
                        Console.WriteLine($"ALSA Error recovering from EPIPE: {GetAlsaError(recoverResult)}");
                        return recoverResult; // Return recovery error
                    }
                    //Console.WriteLine("ALSA EPIPE recovered during read.");
                    return 0; // Indicate recovery happened, no frames read this time
                }
                if (result != AlsaError.EAGAIN) // Don't log EAGAIN constantly in non-blocking mode
                {
                    Console.WriteLine($"ALSA Read error: {GetAlsaError((int)result)} ({(int)result})");
                }
            }
            return result; // Return frames read or negative error code
        }

        public static long WriteToDevice(IntPtr handle, IntPtr buffer, long frames)
        {
            long result = SndPcmWritei(handle, buffer, (ulong)frames);
            if (result < 0)
            {
                if (result == AlsaError.EPIPE) // Underrun
                {
                    int recoverResult = SndPcmRecover(handle, AlsaError.EPIPE, 0);
                    if (recoverResult < 0) { Console.WriteLine($"ALSA Error recovering from EPIPE: {GetAlsaError(recoverResult)}"); return recoverResult; }
                    //Console.WriteLine("ALSA EPIPE recovered during write.");
                    return 0; // Indicate recovery happened, no frames written this time
                }
                Console.WriteLine($"ALSA Write error: {GetAlsaError((int)result)} ({(int)result})");
            }
            // Prepare device again if write was short (optional, may help after recovery)
            // else if (result > 0 && result < frames) {
            //    SndPcmPrepare(handle);
            // }
            return result; // Return frames written or negative error code
        }


        /// <summary>
        /// Finds the ALSA card/device name (e.g., "hw:CARD=X,DEV=Y") associated with a given USB device sysfs path.
        /// </summary>
        public static string? FindAlsaCardDeviceByUsbPath(string targetUsbSysfsPath)
        {
            int card = -1;
            while (SndCardNext(ref card) == 0 && card >= 0)
            {
                string cardSysfsPath = $"/sys/class/sound/card{card}";
                if (Directory.Exists(cardSysfsPath))
                {
                    try
                    {
                        // Read the 'device' link to find the underlying device path
                        string? deviceLinkPath = Path.GetFullPath(Path.Combine(cardSysfsPath, "device"));
                        // The target path might be a parent of the actual sound card's device path
                        if (deviceLinkPath.StartsWith(targetUsbSysfsPath, StringComparison.OrdinalIgnoreCase))
                        {
                            // Found the card associated with the USB device.
                            // Assume device 0 for UAC audio (usually correct, but could be refined)
                            Console.WriteLine($"Found ALSA Card {card} linked to USB path {targetUsbSysfsPath}. Using device 0.");
                            // Use plughw for automatic conversions
                            return $"plughw:{card},0";
                        }
                    }
                    catch (IOException ex)
                    {
                        Console.WriteLine($"IO Error checking ALSA card {card}: {ex.Message}");
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        Console.WriteLine($"Access Error checking ALSA card {card}: {ex.Message}");
                    }
                }
            }
            return null; // Not found
        }
    }
}