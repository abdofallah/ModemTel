using Microsoft.Extensions.Logging;
using MTCore.Interfaces.Audio;
using NAudio.Wave;
using PiperSharp;
using PiperSharp.Models;

namespace MTInfrastructure.Managers.Audio
{
    public class PiperTTSService : ITTSService
    {
        private readonly ILogger<PiperTTSService> _logger;
        private Dictionary<string, VoiceModel> _voiceModels = new Dictionary<string, VoiceModel>();
        private bool _useCuda = false;

        public PiperTTSService(ILogger<PiperTTSService> logger)
        {
            _logger = logger;
        }

        public async Task Init()
        {
            if (!File.Exists(PiperDownloader.DefaultPiperExecutableLocation))
            {
                _logger.LogInformation("Downloading Piper...");
                await PiperDownloader.DownloadPiper().ExtractPiper(PiperDownloader.DefaultLocation);
            }

            var modelsList = await PiperDownloader.GetHuggingFaceModelList();
            foreach (var model in modelsList)
            {
                var modelpath = Path.Join(PiperDownloader.DefaultModelLocation, model.Key);
                if (Directory.Exists(modelpath))
                {
                    try
                    {
                        _voiceModels.Add(model.Key, await VoiceModel.LoadModelByKey(model.Key));
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, $"Error loading model: {ex.Message}");
                    }
                    continue;
                }

                _logger.LogInformation($"Downloading missing piper model: {model.Key}...");
                VoiceModel voiceModel;
                try
                {
                    voiceModel = await PiperDownloader.DownloadModelByKey(model.Key);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, $"Error downloading model: {ex.Message}");
                    continue;
                }

                _voiceModels.Add(model.Key, voiceModel);
            }

            _logger.LogInformation("Initialized PiperTTS");
        }

        public async Task<byte[]> SpeakAsync(string text, string? voice, string? language)
        {
            if (string.IsNullOrEmpty(voice) || !_voiceModels.TryGetValue(voice, out var voiceModel))
            {
                _logger.LogWarning($"Voice '{voice}' not found in available models");
                return Array.Empty<byte>();
            }

            try
            {
                var provider = new PiperWaveProvider(new PiperConfiguration()
                {
                    Model = voiceModel,
                    UseCuda = _useCuda
                });

                provider.Start();

                // Generate audio data using Piper
                await provider.InferPlayback(text);
                await provider.WaitForExit();

                using (var memoryStream = new MemoryStream())
                {
                    var waveFormat = provider.WaveFormat;
                    using (var reader = new WaveProviderToWaveStream(provider))
                    {
                        using (var writer = new WaveFileWriter(memoryStream, waveFormat))
                        {
                            byte[] buffer = new byte[4096];
                            int bytesRead;

                            while ((bytesRead = reader.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                writer.Write(buffer, 0, bytesRead);
                            }

                            writer.Flush();
                        }
                    }

                    return memoryStream.ToArray();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error generating speech: {ex.Message}");
                return Array.Empty<byte>();
            }
        }
    }

    public class WaveProviderToWaveStream : WaveStream
    {
        private readonly IWaveProvider _source;
        private long _position;

        public WaveProviderToWaveStream(IWaveProvider source)
        {
            _source = source;
            _position = 0;
        }

        public override WaveFormat WaveFormat => _source.WaveFormat;

        public override long Length => long.MaxValue;

        public override long Position
        {
            get => _position;
            set => _position = value;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int bytesRead = _source.Read(buffer, offset, count);
            _position += bytesRead;
            return bytesRead;
        }
    }
}