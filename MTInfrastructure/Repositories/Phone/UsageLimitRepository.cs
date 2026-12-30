using MongoDB.Driver;
using MTCore.Entities.Phone.Usage;

namespace MTInfrastructure.Repositories.Phone
{
    public class UsageLimitRepository
    {
        private readonly string CollectionName = "UsageLimits";
        private readonly IMongoCollection<UsageLimitData> _usageLimitsCollection;

        public UsageLimitRepository(string connectionString, string databaseName)
        {
            IMongoClient client = new MongoClient(connectionString);
            IMongoDatabase database = client.GetDatabase(databaseName);
            _usageLimitsCollection = database.GetCollection<UsageLimitData>(CollectionName);
        }

        public async Task<List<UsageLimitData>> GetUsageLimits(bool enabledOnly = false)
        {
            var filter = enabledOnly
                ? Builders<UsageLimitData>.Filter.Eq(l => l.IsEnabled, true)
                : Builders<UsageLimitData>.Filter.Empty;
            return await _usageLimitsCollection.Find(filter).ToListAsync();
        }

        public async Task<UsageLimitData?> GetUsageLimit(string phoneNumberId)
        {
            return await _usageLimitsCollection.Find(l => l.PhoneNumberId == phoneNumberId).FirstOrDefaultAsync();
        }

        public async Task<bool> SaveUsageLimit(UsageLimitData limit)
        {
            var result = await _usageLimitsCollection.ReplaceOneAsync(
                l => l.PhoneNumberId == limit.PhoneNumberId,
                limit,
                new ReplaceOptions { IsUpsert = true }
            );
            return result.IsAcknowledged;
        }

        public async Task<bool> UpdateUsageLimit(string phoneNumberId, UpdateDefinition<UsageLimitData> update)
        {
            var result = await _usageLimitsCollection.UpdateOneAsync(l => l.PhoneNumberId == phoneNumberId, update);
            return result.IsAcknowledged && result.MatchedCount > 0;
        }

        public async Task DeleteUsageLimit(string phoneNumberId)
        {
            await _usageLimitsCollection.DeleteOneAsync(l => l.PhoneNumberId == phoneNumberId);
        }
    }
}
