using Microsoft.Extensions.Logging;
using MTCore.Entities.Helpers;
using MTCore.Entities.Proxy;
using MTCore.Interfaces.Proxy;

namespace MTInfrastructure.Managers.Proxy
{
    public class ProxyDataLease
    {
        internal ProxyDataMeter.Period Period { get; }
        public int Bytes { get; }

        internal ProxyDataLease(ProxyDataMeter.Period period, int bytes)
        {
            Period = period;
            Bytes = bytes;
        }
    }

    public class ProxyDataMeter
    {
        private const long LargeStep = 4 * 1024 * 1024;
        private const long SmallStep = 64 * 1024;

        private readonly IDataUsagePlan _plan;
        private readonly IProxyStore _store;
        private readonly string _imei;
        private readonly string? _phoneNumberId;
        private readonly TimeSpan _periodLength;
        private readonly ILogger _logger;

        private readonly object _sync = new object();
        private readonly SemaphoreSlim _reserveLock = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _flushLock = new SemaphoreSlim(1, 1);
        private readonly List<Period> _closing = new List<Period>();
        private Period? _period = null;
        private long _pendingSent = 0;
        private long _pendingReceived = 0;
        private long _totalSent = 0;
        private long _totalReceived = 0;

        public ProxyDataMeter(IDataUsagePlan plan, IProxyStore store, string imei, string? phoneNumberId, TimeSpan periodLength, ILogger logger)
        {
            _plan = plan;
            _store = store;
            _imei = imei;
            _phoneNumberId = string.IsNullOrEmpty(phoneNumberId) ? null : phoneNumberId;
            _periodLength = periodLength;
            _logger = logger;
        }

        public long TotalSent => Interlocked.Read(ref _totalSent);
        public long TotalReceived => Interlocked.Read(ref _totalReceived);

        public async Task<FunctionReturnResult> Check()
        {
            if (_phoneNumberId == null) return new FunctionReturnResult { Success = true };
            try
            {
                return await _plan.CheckData(_phoneNumberId);
            }
            catch (Exception ex)
            {
                return PlanFailed(ex);
            }
        }

        public async Task<FunctionReturnResult> Prepare()
        {
            var lease = await Take(1, CancellationToken.None);
            if (lease.Success) Settle(lease.Data!, 0, 0);
            return new FunctionReturnResult { Success = lease.Success, Code = lease.Code, Message = lease.Message };
        }

        public async Task<FunctionReturnResult<ProxyDataLease>> Take(int wanted, CancellationToken cancellationToken)
        {
            var lease = TryTake(wanted);
            if (lease != null) return new FunctionReturnResult<ProxyDataLease> { Success = true, Data = lease };

            await _reserveLock.WaitAsync(cancellationToken);
            try
            {
                while (true)
                {
                    lease = TryTake(wanted);
                    if (lease != null) return new FunctionReturnResult<ProxyDataLease> { Success = true, Data = lease };

                    var reserved = await ReserveMore();
                    if (!reserved.Success) return new FunctionReturnResult<ProxyDataLease> { Code = reserved.Code, Message = reserved.Message };
                }
            }
            finally
            {
                _reserveLock.Release();
            }
        }

        public void Settle(ProxyDataLease lease, long sent, long received)
        {
            lock (_sync)
            {
                lease.Period.Held -= lease.Bytes;
                lease.Period.Used += sent + received;
                _pendingSent += sent;
                _pendingReceived += received;
            }
            Interlocked.Add(ref _totalSent, sent);
            Interlocked.Add(ref _totalReceived, received);
        }

        public void CountDevice(long sent, long received)
        {
            lock (_sync)
            {
                long extraSent = Math.Max(0, sent - TotalSent);
                long extraReceived = Math.Max(0, received - TotalReceived);
                if (extraSent == 0 && extraReceived == 0) return;

                _period ??= new Period();
                _period.Used += extraSent + extraReceived;
                _pendingSent += extraSent;
                _pendingReceived += extraReceived;
                Interlocked.Add(ref _totalSent, extraSent);
                Interlocked.Add(ref _totalReceived, extraReceived);
            }
        }

        public async Task<bool> Flush(bool closePeriod)
        {
            await _flushLock.WaitAsync();
            try
            {
                bool usageSaved = await SaveUsage();
                bool periodsSaved = _phoneNumberId == null || await SavePeriods(closePeriod);
                return usageSaved && periodsSaved;
            }
            finally
            {
                _flushLock.Release();
            }
        }

        private ProxyDataLease? TryTake(int wanted)
        {
            lock (_sync)
            {
                if (_period == null) return null;

                long bytes = _phoneNumberId == null ? wanted : Math.Min(wanted, _period.Reserved - _period.Used - _period.Held);
                if (bytes <= 0) return null;

                _period.Held += bytes;
                return new ProxyDataLease(_period, (int)bytes);
            }
        }

        private async Task<FunctionReturnResult> ReserveMore()
        {
            Period? period;
            lock (_sync)
            {
                period = _period;
                if (period == null && _phoneNumberId == null)
                {
                    _period = new Period();
                    return new FunctionReturnResult { Success = true };
                }
            }

            try
            {
                bool isNew = period == null;
                period ??= new Period();
                if (isNew) await _store.SaveOpenUse(ToOpenUse(period, 0));

                long taken;
                lock (_sync) taken = period.Used + period.Held;

                long total = taken + LargeStep;
                var result = await _plan.ReserveData(_phoneNumberId!, period.Id, total);
                if (!result.Success)
                {
                    total = taken + SmallStep;
                    result = await _plan.ReserveData(_phoneNumberId!, period.Id, total);
                }

                if (!result.Success)
                {
                    if (isNew) await _store.DeleteOpenUse(period.Id);
                    return result;
                }

                lock (_sync)
                {
                    period.Reserved = Math.Max(period.Reserved, total);
                    if (isNew)
                    {
                        period.Used += _period?.Used ?? 0;
                        _period = period;
                    }
                }
                return result;
            }
            catch (Exception ex)
            {
                return PlanFailed(ex);
            }
        }

        private async Task<bool> SaveUsage()
        {
            long sent;
            long received;
            lock (_sync)
            {
                (sent, received) = (_pendingSent, _pendingReceived);
                _pendingSent = _pendingReceived = 0;
            }
            if (sent == 0 && received == 0) return true;

            try
            {
                await _store.AddUsage(_imei, _phoneNumberId, DateTime.UtcNow, sent, received);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not save the data use of the proxy");
                lock (_sync)
                {
                    _pendingSent += sent;
                    _pendingReceived += received;
                }
                return false;
            }
        }

        private async Task<bool> SavePeriods(bool closePeriod)
        {
            await _reserveLock.WaitAsync();
            try
            {
                lock (_sync)
                {
                    if (_period != null && (closePeriod || (_period.Used > 0 && DateTime.UtcNow - _period.StartedAt >= _periodLength)))
                    {
                        _closing.Add(_period);
                        _period = null;
                    }
                }
            }
            finally
            {
                _reserveLock.Release();
            }

            bool isSaved = true;
            foreach (var period in _closing.ToList())
            {
                long used;
                lock (_sync)
                {
                    if (period.Held > 0)
                    {
                        isSaved = false;
                        continue;
                    }
                    used = period.Used;
                }

                try
                {
                    await _store.SaveOpenUse(ToOpenUse(period, used));
                    var result = await _plan.CommitData(_phoneNumberId!, period.Id, used);
                    if (!result.Success)
                    {
                        _logger.LogWarning("The plan did not accept the data use of the proxy: {Code}", result.Code);
                        isSaved = false;
                        continue;
                    }
                    await _store.DeleteOpenUse(period.Id);
                    _closing.Remove(period);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Could not add the data use of the proxy to the plan");
                    isSaved = false;
                }
            }

            Period? open;
            long openBytes = 0;
            lock (_sync)
            {
                open = _period;
                if (open != null) openBytes = open.Used;
            }
            if (open == null || openBytes == open.Saved) return isSaved;

            try
            {
                await _store.SaveOpenUse(ToOpenUse(open, openBytes));
                open.Saved = openBytes;
                return isSaved;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not save the open data use of the proxy");
                return false;
            }
        }

        private FunctionReturnResult PlanFailed(Exception ex)
        {
            _logger.LogError(ex, "Could not check the plan for the proxy");
            return new FunctionReturnResult { Code = ProxyCodes.PlanCheckFailed, Message = "The plan could not be checked, so no data is used" };
        }

        private ProxyOpenUseData ToOpenUse(Period period, long bytes)
        {
            return new ProxyOpenUseData { Id = period.Id, PhoneNumberId = _phoneNumberId!, Bytes = bytes, StartedAt = period.StartedAt };
        }

        internal class Period
        {
            public string Id { get; } = Guid.NewGuid().ToString("N");
            public DateTime StartedAt { get; } = DateTime.UtcNow;
            public long Reserved { get; set; } = 0;
            public long Used { get; set; } = 0;
            public long Held { get; set; } = 0;
            public long Saved { get; set; } = 0;
        }
    }
}
