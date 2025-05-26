using Microsoft.Extensions.Logging;
using MTCore.Interfaces.Audio;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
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

            Dictionary<string, VoiceModel>? modelsList = null;
            try
            {
                modelsList = await PiperDownloader.GetHuggingFaceModelList();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error getting model list: {ex.Message}\n\nWill check if models already exist and load them...");
            }
            if (modelsList != null)
            {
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
                            _logger.LogError(ex, $"Error loading model {model.Key}: {ex.Message}");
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
            }
            else
            {
                if (!Directory.Exists(PiperDownloader.DefaultModelLocation))
                {
                    throw new Exception($"Model directory not found: {PiperDownloader.DefaultModelLocation}");
                }

                var directoryInnerDirectories = Directory.EnumerateDirectories(PiperDownloader.DefaultModelLocation);
                if (directoryInnerDirectories.Count() == 0)
                {
                    throw new Exception($"Model directory is empty: {PiperDownloader.DefaultModelLocation}");
                }

                foreach (var model in directoryInnerDirectories)
                {
                    var modelpath = Path.Join(PiperDownloader.DefaultModelLocation, model);
                    try
                    {
                        _voiceModels.Add(model, await VoiceModel.LoadModelByKey(model));
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, $"Error loading model {model}: {ex.Message}");
                    }
                }
            }

                _logger.LogInformation("Initialized PiperTTS");
        }

        public readonly string[] voiceQualites = new string[4] { "x_low", "low", "medium", "high" };

        public async Task<byte[]> SpeakAsync(string text, int audioSampleRate, int audioBitrate, string? voice, string? language)
        {
            if (string.IsNullOrEmpty(voice) || string.IsNullOrEmpty(language))
            {
                _logger.LogWarning("Voice or language parameter is null or empty");
                return Array.Empty<byte>();
            }

            VoiceModel? voiceModel = null;
            string selectedModelKey = string.Empty;

            // Try to find a voice model with the specified quality
            foreach (var quality in voiceQualites)
            {
                string modelKey = $"{language}-{voice}-{quality}";
                if (_voiceModels.TryGetValue(modelKey, out voiceModel))
                {
                    selectedModelKey = modelKey;
                    break;
                }
            }

            if (voiceModel == null)
            {
                _logger.LogWarning($"No suitable voice model found for {language}-{voice}");
                return Array.Empty<byte>();
            }

            try
            {
                uint voiceModelSampleRate = voiceModel.Audio.SampleRate;
                uint voiceModelBitrate = 16;// piper tts uses 16bit mono
                bool needsResampling = voiceModelSampleRate != audioSampleRate || voiceModelBitrate != audioBitrate;

                var process = new PiperProvider(new PiperConfiguration()
                {
                    Model = voiceModel,
                    UseCuda = _useCuda
                });

                // Generate audio data using Piper
                var data = await process.InferAsync(text, AudioOutputType.Raw);
                if (!needsResampling)
                {
                    return data;
                }

                // Resample audio data
                using (var memoryStream = new MemoryStream())
                {
                    using (var resampler = CreateResampledStream(new RawSourceWaveStream(data, 0, data.Length, new WaveFormat((int)voiceModelSampleRate, 16, 1)), audioSampleRate, audioBitrate))
                    {
                        // Write the resampled audio to the output
                        using (var writer = new WaveFileWriter(memoryStream, resampler.WaveFormat))
                        {
                            byte[] buffer = new byte[4096];
                            int bytesRead;

                            while ((bytesRead = resampler.Read(buffer, 0, buffer.Length)) > 0)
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

        private WaveStream CreateResampledStream(IWaveProvider sourceProvider, int targetSampleRate, int targetBitrate = 16)
        {
            var sourceSampleProvider = sourceProvider.ToSampleProvider();
            var resampler = new WdlResamplingSampleProvider(sourceSampleProvider, targetSampleRate);
            IWaveProvider resampledProvider;
            if (targetBitrate == 16)
            {
                resampledProvider = new SampleToWaveProvider16(resampler);
            }
            else
            {
                resampledProvider = new SampleToWaveProvider(resampler);
            }
            
            return new WaveProviderToWaveStream(resampledProvider);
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