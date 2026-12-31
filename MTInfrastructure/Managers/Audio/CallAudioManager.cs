using Microsoft.Extensions.Logging;
using MTCore.Interfaces.Modem;
using System.Collections.Concurrent;

namespace MTInfrastructure.Managers.Audio
{
    public class CallAudioManager
    {
        private readonly ILogger<CallAudioManager> _logger;
        private readonly TimeProvider? _timeProvider;
        private readonly ConcurrentDictionary<string, CallAudioTap> _taps = new ConcurrentDictionary<string, CallAudioTap>();

        public CallAudioManager(ILogger<CallAudioManager> logger, TimeProvider? timeProvider = null)
        {
            _logger = logger;
            _timeProvider = timeProvider;
        }

        public void StartCall(IModemManager modemManager)
        {
            string imei = modemManager.IMEI;
            StopCall(imei);

            var tap = new CallAudioTap(modemManager, _logger, _timeProvider);
            _taps[imei] = tap;
            tap.Completion.ContinueWith(_ => _taps.TryRemove(new KeyValuePair<string, CallAudioTap>(imei, tap)), TaskScheduler.Default);
        }

        public void SetCallId(string imei, string callId)
        {
            if (_taps.TryGetValue(imei, out var tap)) tap.CallId = callId;
        }

        public CallAudioTap? GetTap(string callId)
        {
            return _taps.Values.FirstOrDefault(t => t.CallId == callId);
        }

        public void StopCall(string imei)
        {
            if (_taps.TryRemove(imei, out var tap)) tap.Stop();
        }
    }
}
