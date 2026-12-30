using MTCore.Entities.Proxy;

namespace MTCore.Interfaces.Proxy
{
    public interface IProxyStore
    {
        Task<List<ProxyConfigData>> GetConfigs();
        Task<bool> SaveConfig(ProxyConfigData config);
        Task AddUsage(string imei, string? phoneNumberId, DateTime at, long sent, long received);
        Task<ProxyDataAmount> GetUsage(string imei, string? phoneNumberId, DateTime from);
        Task<List<ProxyOpenUseData>> GetOpenUses();
        Task SaveOpenUse(ProxyOpenUseData use);
        Task DeleteOpenUse(string id);
    }

    public interface IProxyModemSource
    {
        Task<List<ProxyModemInfo>> GetModems();
        IModemDataPath CreateDataPath(string imei);
    }
}
