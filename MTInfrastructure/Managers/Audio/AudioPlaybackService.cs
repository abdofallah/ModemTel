using Microsoft.Extensions.Logging;
using MTInfrastructure.Helpers;
using NAudio.Codecs;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace MTInfrastructure.Managers.Audio
{
    public class AudioPlaybackService
    {
        private const int MaxDownloadBytes = 20 * 1024 * 1024;
        private const int MaxAudioSeconds = 600;
        private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(15);

        private readonly ILogger<AudioPlaybackService> _logger;
        private readonly IHttpClientFactory _httpClientFactory;

        public AudioPlaybackService(ILogger<AudioPlaybackService> logger, IHttpClientFactory httpClientFactory)
        {
            _logger = logger;
            _httpClientFactory = httpClientFactory;
        }

        public async Task<byte[]> PlayUrlAsync(string? baseUrl, string url, int sampleRate)
        {
            if (!HttpUrl.TryResolve(baseUrl, url, out var uri))
            {
                _logger.LogWarning("Play: only http and https URLs are supported.");
                return Array.Empty<byte>();
            }

            try
            {
                byte[] file = await DownloadAsync(uri);
                return ConvertWavToPcm16Mono(file, sampleRate);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Play: could not play the audio file from {uri.Host}: {ex.Message}");
                return Array.Empty<byte>();
            }
        }

        private async Task<byte[]> DownloadAsync(Uri uri)
        {
            using var cts = new CancellationTokenSource(DownloadTimeout);
            using var httpClient = _httpClientFactory.CreateClient("ModemTelMLClient");
            using var response = await httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            response.EnsureSuccessStatusCode();

            if (response.Content.Headers.ContentLength > MaxDownloadBytes)
            {
                throw new InvalidDataException("The audio file is larger than 20 MB.");
            }

            using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
            using var file = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, cts.Token)) > 0)
            {
                if (file.Length + read > MaxDownloadBytes)
                {
                    throw new InvalidDataException("The audio file is larger than 20 MB.");
                }
                file.Write(buffer, 0, read);
            }
            return file.ToArray();
        }

        public static byte[] ConvertWavToPcm16Mono(byte[] file, int sampleRate)
        {
            using var reader = new WaveFileReader(new MemoryStream(file));
            var format = reader.WaveFormat;
            if (format.Channels < 1 || format.Channels > 2 || format.SampleRate < 4000 || format.SampleRate > 192000)
            {
                throw new InvalidDataException("The audio must be mono or stereo, from 4 kHz to 192 kHz.");
            }

            ISampleProvider samples;
            if (format.Encoding == WaveFormatEncoding.MuLaw || format.Encoding == WaveFormatEncoding.ALaw)
            {
                var encoded = new byte[reader.Length];
                int length = reader.Read(encoded, 0, encoded.Length);
                var decoded = new byte[length * 2];
                for (int i = 0; i < length; i++)
                {
                    short sample = format.Encoding == WaveFormatEncoding.MuLaw
                        ? MuLawDecoder.MuLawToLinearSample(encoded[i])
                        : ALawDecoder.ALawToLinearSample(encoded[i]);
                    decoded[i * 2] = (byte)sample;
                    decoded[i * 2 + 1] = (byte)(sample >> 8);
                }
                samples = new RawSourceWaveStream(decoded, 0, decoded.Length, new WaveFormat(format.SampleRate, 16, format.Channels)).ToSampleProvider();
            }
            else
            {
                samples = reader.ToSampleProvider();
            }

            if (format.Channels == 2) samples = new StereoToMonoSampleProvider(samples);
            if (format.SampleRate != sampleRate) samples = new WdlResamplingSampleProvider(samples, sampleRate);

            var pcm = new SampleToWaveProvider16(samples);
            int maxBytes = MaxAudioSeconds * sampleRate * 2;
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while (output.Length < maxBytes && (read = pcm.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, read);
            }
            return output.ToArray();
        }
    }
}
