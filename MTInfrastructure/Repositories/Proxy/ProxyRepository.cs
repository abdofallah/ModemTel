using MongoDB.Driver;
using MTCore.Entities.Proxy;
using MTCore.Interfaces.Proxy;

namespace MTInfrastructure.Repositories.Proxy
{
    public class ProxyRepository : IProxyStore
    {
        private const int UsageMinutes = 15;

        private readonly string ConfigCollectionName = "ProxyConfigs";
        private readonly string UsageCollectionName = "ProxyUsage";
        private readonly string OpenUseCollectionName = "ProxyOpenUses";
        private readonly IMongoCollection<ProxyConfigData> _configsCollection;
        private readonly IMongoCollection<ProxyUsageData> _usageCollection;
        private readonly IMongoCollection<ProxyOpenUseData> _openUsesCollection;

        public ProxyRepository(string connectionString, string databaseName)
        {
            IMongoClient client = new MongoClient(connectionString);
            IMongoDatabase database = client.GetDatabase(databaseName);
            _configsCollection = database.GetCollection<ProxyConfigData>(ConfigCollectionName);
            _usageCollection = database.GetCollection<ProxyUsageData>(UsageCollectionName);
            _openUsesCollection = database.GetCollection<ProxyOpenUseData>(OpenUseCollectionName);
        }

        public Task<List<ProxyConfigData>> GetConfigs()
        {
            return _configsCollection.Find(Builders<ProxyConfigData>.Filter.Empty).ToListAsync();
        }

        public async Task<bool> SaveConfig(ProxyConfigData config)
        {
            var result = await _configsCollection.ReplaceOneAsync(c => c.IMEI == config.IMEI, config, new ReplaceOptions { IsUpsert = true });
            return result.IsAcknowledged;
        }

        public async Task AddUsage(string imei, string? phoneNumberId, DateTime at, long sent, long received)
        {
            var start = new DateTime(at.Ticks - at.Ticks % TimeSpan.FromMinutes(UsageMinutes).Ticks, DateTimeKind.Utc);
            string id = $"{imei}:{phoneNumberId}:{start:yyyyMMddHHmm}";
            var update = Builders<ProxyUsageData>.Update
                .SetOnInsert(u => u.IMEI, imei)
                .SetOnInsert(u => u.PhoneNumberId, phoneNumberId)
                .SetOnInsert(u => u.Start, start)
                .Inc(u => u.Sent, sent)
                .Inc(u => u.Received, received);
            await _usageCollection.UpdateOneAsync(u => u.Id == id, update, new UpdateOptions { IsUpsert = true });
        }

        public async Task<ProxyDataAmount> GetUsage(string imei, string? phoneNumberId, DateTime from)
        {
            var filter = Builders<ProxyUsageData>.Filter.And(
                Builders<ProxyUsageData>.Filter.Eq(u => u.IMEI, imei),
                Builders<ProxyUsageData>.Filter.Eq(u => u.PhoneNumberId, phoneNumberId),
                Builders<ProxyUsageData>.Filter.Gte(u => u.Start, from)
            );
            var amount = await _usageCollection.Aggregate()
                .Match(filter)
                .Group(u => u.IMEI, g => new ProxyDataAmount { Sent = g.Sum(u => u.Sent), Received = g.Sum(u => u.Received) })
                .FirstOrDefaultAsync();
            return amount ?? new ProxyDataAmount();
        }

        public Task<List<ProxyOpenUseData>> GetOpenUses()
        {
            return _openUsesCollection.Find(Builders<ProxyOpenUseData>.Filter.Empty).ToListAsync();
        }

        public async Task SaveOpenUse(ProxyOpenUseData use)
        {
            await _openUsesCollection.ReplaceOneAsync(u => u.Id == use.Id, use, new ReplaceOptions { IsUpsert = true });
        }

        public async Task DeleteOpenUse(string id)
        {
            await _openUsesCollection.DeleteOneAsync(u => u.Id == id);
        }
    }
}
