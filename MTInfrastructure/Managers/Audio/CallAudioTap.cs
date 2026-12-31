using Microsoft.Extensions.Logging;
using MTCore.Entities.Enums;
using MTCore.Entities.Modem.Events;
using MTCore.Interfaces.Modem;
using System.Collections.Concurrent;
using System.Globalization;

namespace MTInfrastructure.Managers.Audio
{
    public interface ICallAudioSink
    {
        void Write(CallAudioFrame frame);
        void Complete();
    }

    public class CallAudioTap
    {
        private enum ChunkType { Remote, App, Clear }

        private const int DelayMs = 300;
        private const int MinMeasuredSeconds = 120;
        private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(40);
        private static readonly TimeSpan QuectelMaxAppAhead = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan MaxAppAhead = TimeSpan.FromMinutes(10);

        private readonly IModemManager _modemManager;
        private readonly TimeProvider _timeProvider;
        private readonly ILogger _logger;
        private readonly CallAudioTracks _tracks;
        private readonly ConcurrentQueue<(ChunkType Type, byte[] Data, long At)> _chunks = new ConcurrentQueue<(ChunkType, byte[], long)>();
        private readonly CancellationTokenSource _stopCts = new CancellationTokenSource();
        private readonly object _sinksLock = new object();
        private readonly long _startedAt;
        private volatile ICallAudioSink[] _sinks = Array.Empty<ICallAudioSink>();
        private volatile string? _callId;
        private bool _isCompleted;

        public CallAudioTap(IModemManager modemManager, ILogger logger, TimeProvider? timeProvider = null)
        {
            _modemManager = modemManager;
            _logger = logger;
            _timeProvider = timeProvider ?? TimeProvider.System;
            _startedAt = _timeProvider.GetTimestamp();
            SampleRate = modemManager.AudioSampleRate;
            _tracks = new CallAudioTracks(SampleRate, modemManager.ModemType == ModemTypeEnum.QuectelEG25 ? QuectelMaxAppAhead : MaxAppAhead);

            _modemManager.OnAudioDataReceived += HandleRemoteAudio;
            _modemManager.OnAppAudioSent += HandleAppAudio;
            _modemManager.OnAppAudioCleared += HandleAppAudioCleared;
            Completion = Task.Run(RunAsync);
        }

        public int SampleRate { get; }
        public Task Completion { get; }
        public int SinkCount => _sinks.Length;
        public string? CallId { get => _callId; set => _callId = value; }

        public bool TryAddSink(ICallAudioSink sink)
        {
            lock (_sinksLock)
            {
                if (_isCompleted) return false;
                _sinks = _sinks.Append(sink).ToArray();
                return true;
            }
        }

        public void RemoveSink(ICallAudioSink sink)
        {
            lock (_sinksLock) _sinks = _sinks.Where(s => s != sink).ToArray();
        }

        public void Stop()
        {
            _stopCts.Cancel();
        }

        public long Now => (long)(_timeProvider.GetElapsedTime(_startedAt).TotalMilliseconds * SampleRate / 1000);

        private void HandleRemoteAudio(object? sender, AudioDataEventArgs args) => _chunks.Enqueue((ChunkType.Remote, args.Data, Now));

        private void HandleAppAudio(object? sender, AudioDataEventArgs args) => _chunks.Enqueue((ChunkType.App, args.Data, Now));

        private void HandleAppAudioCleared(object? sender, EventArgs args) => _chunks.Enqueue((ChunkType.Clear, Array.Empty<byte>(), Now));

        private async Task RunAsync()
        {
            try
            {
                using var timer = new PeriodicTimer(TickInterval);
                while (_modemManager.IsInCall)
                {
                    Deliver(Now - DelayMs * SampleRate / 1000);
                    await timer.WaitForNextTickAsync(_stopCts.Token);
                }
                Deliver(Now);
            }
            catch (OperationCanceledException)
            {
                Deliver(Now);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Call {CallId}: reading the call sound for listeners failed.");
            }
            finally
            {
                _modemManager.OnAudioDataReceived -= HandleRemoteAudio;
                _modemManager.OnAppAudioSent -= HandleAppAudio;
                _modemManager.OnAppAudioCleared -= HandleAppAudioCleared;
                Complete();
            }
        }

        private void Deliver(long until)
        {
            while (_chunks.TryDequeue(out var chunk))
            {
                if (chunk.Type == ChunkType.Remote) _tracks.AddRemote(chunk.Data, chunk.At);
                else if (chunk.Type == ChunkType.App) _tracks.AddApp(chunk.Data, chunk.At);
                else _tracks.ClearApp(chunk.At);
            }

            while (_tracks.TryRead(until, out var frame))
            {
                foreach (var sink in _sinks) sink.Write(frame!);
            }
        }

        private void Complete()
        {
            ICallAudioSink[] sinks;
            lock (_sinksLock)
            {
                _isCompleted = true;
                sinks = _sinks;
                _sinks = Array.Empty<ICallAudioSink>();
            }
            foreach (var sink in sinks) sink.Complete();

            LogSoundQuality();
        }

        private void LogSoundQuality()
        {
            bool isMeasured = _tracks.Position > (long)MinMeasuredSeconds * SampleRate;
            if (!isMeasured && _tracks.MissingRemoteSamples == 0 && _tracks.DroppedRemoteSamples == 0) return;

            string clock = isMeasured
                ? string.Create(CultureInfo.InvariantCulture, $" The modem's sound clock was {Math.Abs(_tracks.ClockDifferencePercent):0.0000} percent {(_tracks.ClockDifferencePercent < 0 ? "slower" : "faster")} than this PC's clock.")
                : string.Empty;
            _logger.LogInformation($"Call {CallId}: gaps of {_tracks.MissingRemoteSamples * 1000 / SampleRate} ms in the sound from the modem, {_tracks.DroppedRemoteSamples * 1000 / SampleRate} ms arrived too fast.{clock}{_tracks.DescribeGaps()}");
        }
    }
}
