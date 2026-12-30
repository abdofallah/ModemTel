using MTCore.Entities.Helpers;

namespace MTCore.Interfaces.Proxy
{
    public interface IDataUsagePlan
    {
        Task<FunctionReturnResult> CheckData(string phoneNumberId);
        Task<FunctionReturnResult> ReserveData(string phoneNumberId, string useId, long totalBytes);
        Task<FunctionReturnResult> CommitData(string phoneNumberId, string useId, long actualBytes);
        Task<DateTime?> GetDataCycleStart(string phoneNumberId);
    }
}
