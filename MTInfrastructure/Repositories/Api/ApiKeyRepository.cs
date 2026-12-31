using MTCore.Entities.Api;
using MongoDB.Bson;
using MongoDB.Driver;

namespace MTInfrastructure.Repositories.Api
{
    public class ApiKeyRepository
    {
        private readonly string CollectionName = "ApiKeys";
        private readonly IMongoCollection<ApiKeyData> _apiKeysCollection;

        public ApiKeyRepository(string connectionString, string databaseName)
        {
            IMongoClient client = new MongoClient(connectionString);
            IMongoDatabase database = client.GetDatabase(databaseName);
            _apiKeysCollection = database.GetCollection<ApiKeyData>(CollectionName);

            // Create unique index on key value
            var indexKeysDefinition = Builders<ApiKeyData>.IndexKeys.Ascending(x => x.KeyValue);
            var indexOptions = new CreateIndexOptions { Unique = true };
            var indexModel = new CreateIndexModel<ApiKeyData>(indexKeysDefinition, indexOptions);
            _apiKeysCollection.Indexes.CreateOne(indexModel);
        }

        public async Task<List<ApiKeyData>> GetApiKeys(string? userId = null)
        {
            if (string.IsNullOrEmpty(userId))
            {
                return await _apiKeysCollection.Find(_ => true).ToListAsync();
            }
            else
            {
                return await _apiKeysCollection.Find(k => k.UserId == userId).ToListAsync();
            }
        }

        public async Task<ApiKeyData> GetApiKeyById(string id)
        {
            if (!ObjectId.TryParse(id, out _)) return null!;
            return await _apiKeysCollection.Find(k => k.Id == id).FirstOrDefaultAsync();
        }

        public async Task<ApiKeyData> GetApiKeyByValue(string keyValue)
        {
            return await _apiKeysCollection.Find(k => k.KeyValue == keyValue).FirstOrDefaultAsync();
        }

        public async Task<bool> InsertApiKey(ApiKeyData apiKey)
        {
            try
            {
                await _apiKeysCollection.InsertOneAsync(apiKey);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public async Task<bool> UpdateApiKey(string id, UpdateDefinition<ApiKeyData> update)
        {
            var result = await _apiKeysCollection.UpdateOneAsync(k => k.Id == id, update);
            return result.IsAcknowledged && result.MatchedCount > 0;
        }

        public async Task<bool> DeleteApiKey(string id)
        {
            var result = await _apiKeysCollection.DeleteOneAsync(k => k.Id == id);
            return result.IsAcknowledged && result.DeletedCount > 0;
        }

        public async Task<bool> UpdateApiKeyLastUsed(string id)
        {
            var update = Builders<ApiKeyData>.Update.Set(k => k.LastUsed, DateTime.UtcNow);
            var result = await _apiKeysCollection.UpdateOneAsync(k => k.Id == id, update);
            return result.IsAcknowledged;
        }
    }

}
