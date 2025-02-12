using IqraCore.Entities.App;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace IqraInfrastructure.Repositories.App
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

        // Document Keys
        private const string AppInformationDataKey = "AppInformationData";
    }
}
