using Microsoft.Extensions.Logging;
using MTCore.Interfaces.Audio;
using MTCore.Models.Audio;
using MTInfrastructure.Helpers;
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
            await LoadVoicesAsync(downloadMissingVoices);
            if (GetDefaultProblem(_voiceModels.Keys, _defaultVoice, _defaultLanguage) is string problem) _logger.LogWarning(problem);
        }

        private async Task LoadVoicesAsync(bool downloadMissingVoices)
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

        public const string DefaultVoice = "ljspeech";
        public const string FormerDefaultVoice = "lessac";
        private static readonly string[] freeVoices = { "ljspeech", "kristin", "norman", "john" };
        private static readonly string[] substituteQualities = { "medium", "high", "low", "x_low" };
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
            if (requestedVoice == null && requestedLanguage == null) return SelectSubstitute(installed, defaultVoice, defaultLanguage);

            var sorted = installed.OrderBy(key => key, StringComparer.Ordinal);
            if (requestedVoice == null && requestedLanguage != null) return sorted.FirstOrDefault(key => key.StartsWith($"{requestedLanguage}-"));
            if (requestedVoice != null && requestedLanguage == null) return sorted.FirstOrDefault(key => key.Contains($"-{requestedVoice}-"));
            return null;
        }

        private static string? SelectSubstitute(ICollection<string> installed, string? defaultVoice, string? language)
        {
            if (string.IsNullOrWhiteSpace(language)) return null;
            var candidates = substituteQualities
                .SelectMany(quality => installed.Where(key => key.StartsWith($"{language}-") && key.EndsWith($"-{quality}")).OrderBy(key => key, StringComparer.Ordinal))
                .ToList();
            return (defaultVoice == DefaultVoice ? candidates.FirstOrDefault(key => key.StartsWith($"{language}-{FormerDefaultVoice}-")) : null)
                ?? candidates.FirstOrDefault(key => freeVoices.Any(name => key.StartsWith($"{language}-{name}-")))
                ?? candidates.FirstOrDefault();
        }

        public static string? GetDefaultProblem(ICollection<string> installed, string? defaultVoice, string? defaultLanguage)
        {
            string? selected = SelectVoice(installed, null, null, defaultVoice, defaultLanguage);
            if (selected == null) return $"The default voice {defaultLanguage}-{defaultVoice} is not installed, and there is no other voice of its language. Speech without a named voice is silent.";
            return selected.StartsWith($"{defaultLanguage}-{defaultVoice}-") ? null : $"The default voice {defaultLanguage}-{defaultVoice} is not installed. {selected} is used instead.";
        }

        public List<SpeechVoiceModel> GetVoices()
        {
            return DescribeVoices(_voiceModels.Keys, _defaultVoice, _defaultLanguage);
        }

        public static List<SpeechVoiceModel> DescribeVoices(ICollection<string> installed, string? defaultVoice, string? defaultLanguage)
        {
            string? defaultKey = SelectVoice(installed, null, null, defaultVoice, defaultLanguage);
            return installed.OrderBy(key => key, StringComparer.Ordinal).Select(key =>
            {
                int first = key.IndexOf('-');
                int last = key.LastIndexOf('-');
                bool hasParts = first > 0 && last > first;
                return new SpeechVoiceModel
                {
                    Id = key,
                    Name = hasParts ? key.Substring(first + 1, last - first - 1) : key,
                    Language = hasParts ? key.Substring(0, first) : string.Empty,
                    Quality = hasParts ? key.Substring(last + 1) : string.Empty,
                    IsDefault = key == defaultKey
                };
            }).ToList();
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
            var sound = SampleRateConverter.Convert(SampleRateConverter.FromPcm16(data), sourceSampleRate, targetSampleRate);
            if (targetBitrate == 16) return SampleRateConverter.ToPcm16(sound);

            var output = new byte[sound.Length * sizeof(float)];
            Buffer.BlockCopy(sound, 0, output, 0, output.Length);
            return output;
        }
    }
}
