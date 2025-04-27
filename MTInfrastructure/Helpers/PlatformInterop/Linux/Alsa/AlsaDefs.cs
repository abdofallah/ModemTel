namespace MTInfrastructure.PlatformInterop.Linux
{
    internal enum SndPcmStream : int
    {
        Playback = 0,
        Capture = 1
    }

    internal enum SndPcmAccess : int
    {
        MmapInterleaved = 0,    /* interleaved mmap */
        MmapNoninterleaved = 1, /* noninterleaved mmap */
        MmapComplex = 2,        /* complex mmap */
        RwInterleaved = 3,      /* interleaved RW */
        RwNoninterleaved = 4,   /* noninterleaved RW */
        Max = RwNoninterleaved // Corrected: Should be the last valid value
    }


    internal enum SndPcmFormat : int
    {
        Unknown = -1,
        S8 = 0,         /* Signed 8 bit */
        U8 = 1,         /* Unsigned 8 bit */
        S16_LE = 2,     /* Signed 16 bit Little Endian */
        S16_BE = 3,     /* Signed 16 bit Big Endian */
        U16_LE = 4,     /* Unsigned 16 bit Little Endian */
        U16_BE = 5,     /* Unsigned 16 bit Big Endian */
        S24_LE = 6,     /* Signed 24 bit Little Endian */
        S24_BE = 7,     /* Signed 24 bit Big Endian */
        U24_LE = 8,     /* Unsigned 24 bit Little Endian */
        U24_BE = 9,     /* Unsigned 24 bit Big Endian */
        S32_LE = 10,    /* Signed 32 bit Little Endian */
        S32_BE = 11,    /* Signed 32 bit Big Endian */
        U32_LE = 12,    /* Unsigned 32 bit Little Endian */
        U32_BE = 13,    /* Unsigned 32 bit Big Endian */
        Float_LE = 14,  /* Float 32 bit Little Endian, Range -1.0 to 1.0 */
        Float_BE = 15,  /* Float 32 bit Big Endian, Range -1.0 to 1.0 */
        Float64_LE = 16,/* Float 64 bit Little Endian, Range -1.0 to 1.0 */
        Float64_BE = 17,/* Float 64 bit Big Endian, Range -1.0 to 1.0 */
        // ... other formats omitted for brevity
        S16 = S16_LE, // Alias for convenience
    }

    // Flags for snd_pcm_open
    [Flags]
    internal enum SndPcmOpenMode : int
    {
        None = 0,
        NonBlock = 0x00000001, // O_NONBLOCK
        Async = 0x00000002    // O_ASYNC
    }

    internal static class AlsaError
    {
        // Common ALSA error codes (negative values)
        public const int EPIPE = -32;      /* Pipe error (underrun/overrun) */
        public const int EBADFD = -77;     /* File descriptor in bad state */
        public const int ESTRPIPE = -86;   /* Stream pipe error */
        public const int EAGAIN = -11;     /* Try again (for non-blocking mode) */
    }
}