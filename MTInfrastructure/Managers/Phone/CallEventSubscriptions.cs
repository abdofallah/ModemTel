using MTCore.Entities.Modem.Events;
using MTCore.Interfaces.Modem;
using System.Reactive.Subjects;

namespace MTInfrastructure.Managers.Phone
{
    public class CallEventSubscriptions
    {
        private readonly object _lock = new object();
        private readonly Dictionary<string, List<Action>> _removeActions = new Dictionary<string, List<Action>>();

        public IObservable<byte[]> SubscribeAudio(string callId, IModemManager modemManager)
        {
            var stream = new Subject<byte[]>();
            EventHandler<AudioDataEventArgs> handler = (sender, args) => stream.OnNext(args.Data);
            Add(callId, () =>
            {
                modemManager.OnAudioDataReceived -= handler;
                stream.OnCompleted();
            });
            modemManager.OnAudioDataReceived += handler;
            return stream;
        }

        public IObservable<string> SubscribeDtmf(string callId, IModemManager modemManager)
        {
            var stream = new Subject<string>();
            EventHandler<DtmfEventArgs> handler = (sender, args) => stream.OnNext(args.Digit);
            Add(callId, () =>
            {
                modemManager.OnDtmfReceived -= handler;
                stream.OnCompleted();
            });
            modemManager.OnDtmfReceived += handler;
            return stream;
        }

        public void Remove(string callId)
        {
            List<Action>? actions;
            lock (_lock)
            {
                if (!_removeActions.Remove(callId, out actions)) return;
            }

            foreach (var action in actions) action();
        }

        private void Add(string callId, Action removeAction)
        {
            lock (_lock)
            {
                if (!_removeActions.TryGetValue(callId, out var actions))
                {
                    actions = new List<Action>();
                    _removeActions[callId] = actions;
                }
                actions.Add(removeAction);
            }
        }
    }
}
