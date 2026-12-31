using MongoDB.Driver;
using MTCore.Entities.Phone.Message;
using MTInfrastructure.Managers.Phone;

namespace MTInfrastructure.Repositories.Phone
{
    public class SmsInboxRepository : ISmsInboxStore
    {
        private readonly IMongoCollection<SmsInboxData> _collection;

        public SmsInboxRepository(string connectionString, string databaseName)
        {
            _collection = new MongoClient(connectionString).GetDatabase(databaseName).GetCollection<SmsInboxData>("SmsInboxes");
        }

        public async Task<SmsInboxData?> Get(string storageId) => await _collection.Find(i => i.StorageId == storageId).FirstOrDefaultAsync();

        public Task Save(SmsInboxData inbox)
        {
            return _collection.ReplaceOneAsync(i => i.StorageId == inbox.StorageId, inbox, new ReplaceOptions { IsUpsert = true });
        }
    }
}