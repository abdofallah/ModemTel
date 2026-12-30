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

        private readonly string? _defaultVoice;
        private readonly string? _defaultLanguage;

        public PiperTTSService(ILogger<PiperTTSService> logger, string? defaultVoice = null, string? defaultLanguage = null)
        {
            _logger = logger;
            _defaultVoice = defaultVoice;
            _defaultLanguage = defaultLanguage;
        }

        public async Task Init(bool downloadMissingVoices = true)
        {
            if (!downloadMissingVoices)
            {
                await LoadInstalledVoicesAsync();
                return;
            }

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

                foreach (var modelPath in directoryInnerDirectories)
                {
                    var model = Path.GetFileName(modelPath);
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

        private async Task LoadInstalledVoicesAsync()
        {
            if (!File.Exists(PiperDownloader.DefaultPiperExecutableLocation))
            {
                _logger.LogWarning("Piper is not installed and voice downloads are disabled, so text to speech is unavailable. Set PiperTTS:DownloadMissingVoices to true to download it.");
                return;
            }

            if (Directory.Exists(PiperDownloader.DefaultModelLocation))
            {
                foreach (var modelPath in Directory.EnumerateDirectories(PiperDownloader.DefaultModelLocation))
                {
                    var model = Path.GetFileName(modelPath);
                    try
                    {
                        _voiceModels[model] = await VoiceModel.LoadModelByKey(model);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning($"Skipping voice {model}: {ex.Message}");
                    }
                }
            }

            _logger.LogInformation($"Loaded {_voiceModels.Count} installed voices. Voice downloads are disabled.");
        }

        private static readonly string[] voiceQualites = new string[4] { "x_low", "low", "medium", "high" };

        public static string? SelectVoice(ICollection<string> installed, string? voice, string? language, string? defaultVoice, string? defaultLanguage)
        {
            string? requestedVoice = string.IsNullOrWhiteSpace(voice) ? null : voice.Trim();
            string? requestedLanguage = string.IsNullOrWhiteSpace(language) ? null : language.Trim().Replace('-', '_');
            if (requestedVoice != null && installed.Contains(requestedVoice)) return requestedVoice;

            string? exact = voiceQualites
                .Select(quality => $"{requestedLanguage ?? defaultLanguage}-{requestedVoice ?? defaultVoice}-{quality}")
                .FirstOrDefault(installed.Contains);
            if (exact != null) return exact;

            var sorted = installed.OrderBy(key => key, StringComparer.Ordinal);
            if (requestedVoice == null && requestedLanguage != null) return sorted.FirstOrDefault(key => key.StartsWith($"{requestedLanguage}-"));
            if (requestedVoice != null && requestedLanguage == null) return sorted.FirstOrDefault(key => key.Contains($"-{requestedVoice}-"));
            return null;
        }

        public async Task<byte[]> SpeakAsync(string text, int audioSampleRate, int audioBitrate, string? voice, string? language)
        {
            string? selectedModelKey = SelectVoice(_voiceModels.Keys, voice, language, _defaultVoice, _defaultLanguage);
            if (selectedModelKey == null || !_voiceModels.TryGetValue(selectedModelKey, out var voiceModel))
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

                return ResamplePcm(data, (int)voiceModelSampleRate, audioSampleRate, audioBitrate);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error generating speech: {ex.Message}");
                return Array.Empty<byte>();
            }
        }

        public static byte[] ResamplePcm(byte[] data, int sourceSampleRate, int targetSampleRate, int targetBitrate)
        {
            using var output = new MemoryStream();
            using var resampler = CreateResampledStream(new RawSourceWaveStream(data, 0, data.Length, new WaveFormat(sourceSampleRate, 16, 1)), targetSampleRate, targetBitrate);

            byte[] buffer = new byte[4096];
            int bytesRead;
            while ((bytesRead = resampler.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, bytesRead);
            }

            return output.ToArray();
        }

        private static WaveStream CreateResampledStream(IWaveProvider sourceProvider, int targetSampleRate, int targetBitrate = 16)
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