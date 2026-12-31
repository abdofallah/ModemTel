using MTCore.Entities.App;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace MTInfrastructure.Repositories.App
{
    public class AppRepository
    {
        private readonly string CollectionName = "App";

        private readonly IMongoCollection<BsonDocument> _appCollection;

        public AppRepository(string connectionString, string databaseName)
        {
            IMongoClient client = new MongoClient(connectionString);
            IMongoDatabase database = client.GetDatabase(databaseName);
            _appCollection = database.GetCollection<BsonDocument>(CollectionName);
        }

        public async Task<AppInformationData?> GetAppInformationData()
        {
            var filter = Builders<BsonDocument>.Filter.Eq("_id", AppInformationDataKey);
            var result = await _appCollection.Find(filter).FirstOrDefaultAsync();

            if (result == null) return null;

            return BsonSerializer.Deserialize<AppInformationData>(result);
        }

        public async Task<bool> AddOrUpdateAppInformationData(AppInformationData appInformationData)
        {
            var document = appInformationData.ToBsonDocument();
            document.Add("_id", AppInformationDataKey);

            var filter = Builders<BsonDocument>.Filter.Eq("_id", AppInformationDataKey);
            var replaceResult = await _appCollection.ReplaceOneAsync(
                filter,
                document,
                new ReplaceOptions { IsUpsert = true }
            );

            return replaceResult.IsAcknowledged;
        }

        public async Task<AppSettingsData> GetAppSettingsData()
        {
            var filter = Builders<BsonDocument>.Filter.Eq("_id", AppSettingsDataKey);
            var result = await _appCollection.Find(filter).FirstOrDefaultAsync();
            if (result == null) return new AppSettingsData();

            return BsonSerializer.Deserialize<AppSettingsData>(result);
        }

        public async Task<bool> SaveAppSettingsData(AppSettingsData appSettingsData)
        {
            var document = appSettingsData.ToBsonDocument();
            document.Add("_id", AppSettingsDataKey);

            var replaceResult = await _appCollection.ReplaceOneAsync(
                Builders<BsonDocument>.Filter.Eq("_id", AppSettingsDataKey),
                document,
                new ReplaceOptions { IsUpsert = true }
            );
            return replaceResult.IsAcknowledged;
        }

        public async Task<byte[]> GetOrCreateSecret(string name)
        {
            var document = await _appCollection.FindOneAndUpdateAsync(
                Builders<BsonDocument>.Filter.Eq("_id", name),
                Builders<BsonDocument>.Update.SetOnInsert("Value", new BsonBinaryData(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))),
                new FindOneAndUpdateOptions<BsonDocument> { IsUpsert = true, ReturnDocument = ReturnDocument.After });
            return document["Value"].AsByteArray;
        }

        public Task<bool> IsStepDone(string step)
        {
            return _appCollection.Find(Builders<BsonDocument>.Filter.Eq("_id", step)).AnyAsync();
        }

        public Task SaveStepDone(string step)
        {
            var document = new BsonDocument { { "_id", step }, { "DoneAt", DateTime.UtcNow } };
            return _appCollection.ReplaceOneAsync(Builders<BsonDocument>.Filter.Eq("_id", step), document, new ReplaceOptions { IsUpsert = true });
        }

        // Document Keys
        private const string AppSettingsDataKey = "AppSettingsData";
        private const string AppInformationDataKey = "AppInformationData";
    }
}
