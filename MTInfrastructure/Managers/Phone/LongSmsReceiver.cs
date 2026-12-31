using Microsoft.Extensions.Logging;
using MTCore.Entities.Modem.Events;
using MTCore.Entities.Phone.Message;
using MTInfrastructure.Helpers;
using MTInfrastructure.Repositories.Phone;

namespace MTInfrastructure.Managers.Phone
{
    public class LongSmsReceiver
    {
        private readonly ILongSmsStore _store;
        private readonly Func<string, MessageEventArgs, Task<bool>> _storeMessage;
        private readonly Action<string, MessageEventArgs> _report;
        private readonly ILogger _logger;
        private readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);

        public LongSmsReceiver(ILongSmsStore store, Func<string, MessageEventArgs, Task<bool>> storeMessage, Action<string, MessageEventArgs> report, ILogger logger)
        {
            _store = store;
            _storeMessage = storeMessage;
            _report = report;
            _logger = logger;
        }

        public Func<DateTime> Clock { get; init; } = () => DateTime.UtcNow;

        public async Task<bool> Add(string modemImei, SmsPart part)
        {
            await _lock.WaitAsync();
            try
            {
                DateTime now = Clock();
                var known = await _store.GetSince(modemImei, now - LongSms.MatchLimit);
                var (message, isAdded) = LongSms.Add(known, modemImei, part, now);
                if (!isAdded) return true;

                message.IsStored = false;
                await _store.Save(message);
                if (message.IsComplete) await Deliver(message);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError($"A part of a long SMS could not be stored ({ex.GetType().Name}).");
                return false;
            }
            finally
            {
                _lock.Release();
            }
        }

        public async Task DeliverDue()
        {
            await _lock.WaitAsync();
            try
            {
                DateTime now = Clock();
                foreach (var message in (await _store.GetNotStored()).Where(m => LongSms.IsDue(m, now))) await Deliver(message);
                await _store.DeleteStoredBefore(now - LongSms.MatchLimit);
            }
            finally
            {
                _lock.Release();
            }
        }

        private async Task Deliver(LongSmsData message)
        {
            var joined = LongSms.Join(message);
            var args = new MessageEventArgs(message.Sender, joined.Text)
            {
                MessageId = message.MessageId,
                IsIncomplete = joined.IsIncomplete,
                PartsReceived = joined.PartsReceived,
                PartsExpected = joined.PartsExpected,
                HasUnreadableText = joined.HasUnreadableText
            };
            if (!await _storeMessage(message.ModemIMEI, args)) return;

            message.IsStored = true;
            if (message.IsComplete) LongSms.RemoveTexts(message);
            await _store.Save(message);
            _report(message.ModemIMEI, args);
        }
    }
}