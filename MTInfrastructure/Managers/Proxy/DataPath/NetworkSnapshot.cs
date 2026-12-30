using System.Net;
using System.Net.NetworkInformation;

namespace MTInfrastructure.Managers.Proxy.DataPath
{
    public class NetworkSnapshot
    {
        private static readonly TimeSpan FreshTime = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(5);
        private static readonly object RefreshLock = new object();
        private static NetworkSnapshot? _current = null;

        private readonly long _takenAt = Environment.TickCount64;

        public NetworkInterface[] Interfaces { get; }
        public HashSet<IPAddress> Addresses { get; }

        private NetworkSnapshot()
        {
            Interfaces = NetworkInterface.GetAllNetworkInterfaces();
            Addresses = Interfaces.SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => ProxyAddress.Normalize(a.Address)).ToHashSet();
        }

        public static NetworkSnapshot Get()
        {
            var snapshot = Volatile.Read(ref _current);
            if (snapshot != null && snapshot.IsYoungerThan(FreshTime)) return snapshot;

            bool hasLock = false;
            try
            {
                if (snapshot != null && snapshot.IsYoungerThan(MaxAge)) Monitor.TryEnter(RefreshLock, ref hasLock);
                else Monitor.Enter(RefreshLock, ref hasLock);
                if (!hasLock) return snapshot!;

                var latest = Volatile.Read(ref _current);
                if (latest != null && latest.IsYoungerThan(FreshTime)) return latest;

                latest = new NetworkSnapshot();
                Volatile.Write(ref _current, latest);
                return latest;
            }
            finally
            {
                if (hasLock) Monitor.Exit(RefreshLock);
            }
        }

        private bool IsYoungerThan(TimeSpan age)
        {
            return Environment.TickCount64 - _takenAt < age.TotalMilliseconds;
        }
    }
}
