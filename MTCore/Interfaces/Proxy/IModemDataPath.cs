using MTCore.Entities.Helpers;
using MTCore.Entities.Proxy;
using System.Net;

namespace MTCore.Interfaces.Proxy
{
    public interface IModemDataPath
    {
        Task<FunctionReturnResult> CheckAvailable(CancellationToken cancellationToken);
        Task<FunctionReturnResult<ModemNameLookup>> LookupName(string host, CancellationToken cancellationToken);
        Task<FunctionReturnResult<IModemDataConnection>> OpenConnection(IPAddress address, int port, CancellationToken cancellationToken);
        bool OwnsAddress(IPAddress address);
    }

    public interface IModemDataConnection : IDisposable
    {
        ValueTask WaitForData(CancellationToken cancellationToken);
        ValueTask<int> Read(Memory<byte> buffer, CancellationToken cancellationToken);
        ValueTask Write(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);
        void CompleteSending();
        void Abort();
    }

    public interface IAdapterIsolation
    {
        FunctionReturnResult Check();
    }
}
